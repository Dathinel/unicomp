// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Numerics;
using System.Runtime.CompilerServices;

namespace Unicomp.Core.Rp2040;

/// <summary>El bus que ve un núcleo: memoria y periféricos (el PPB de 0xE0000000 lo atiende el propio núcleo).</summary>
public interface IArmBus
{
    uint Read32(CortexM0 core, uint a);

    ushort Read16(CortexM0 core, uint a);

    byte Read8(CortexM0 core, uint a);

    void Write32(CortexM0 core, uint a, uint v);

    void Write16(CortexM0 core, uint a, ushort v);

    void Write8(CortexM0 core, uint a, byte v);

    /// <summary>La dirección no es de nada (el chip da un fallo de bus).</summary>
    bool Faults(uint a);

    /// <summary>Escribir ahí da un fallo de bus (lo de <see cref="Faults"/> y lo que no se puede escribir).</summary>
    bool WriteFaults(uint a) => Faults(a);

    /// <summary>Una media palabra de instrucción de la flash (por la caché de XIP) y sus ciclos de espera.</summary>
    ushort FetchFlash(CortexM0 core, uint pc, out int stall)
    {
        stall = 0;
        return Read16(core, pc);
    }

    /// <summary>Una llamada a la ROM sin código (la bootrom mínima): el bus la atiende y devuelve los ciclos que costó.</summary>
    int RomCall(CortexM0 core, uint pc);
}

/// <summary>
/// Un Cortex-M0+ (ARMv6-M, Thumb) del RP2040 según el manual de la arquitectura ARMv6-M (DDI 0419) y el del procesador (DDI 0484,
/// tabla 3-1 de ciclos): los 16 registros, las banderas NZCV, PRIMASK, MSP/PSP y CONTROL, las excepciones con su apilado de 8 palabras
/// (NMI, HardFault, SVCall, PendSV, SysTick y las 32 IRQ del NVIC con sus cuatro prioridades), WFI, WFE y SEV, y el SysTick, el NVIC
/// y el SCB del PPB. Un acceso desalineado, una instrucción indefinida o un salto sin el bit Thumb dan HardFault; un HardFault dentro
/// de otro, el bloqueo (<see cref="Locked"/>). Las IRQ del chip llegan por nivel (<see cref="IrqLevels"/>): el NVIC las deja
/// pendientes mientras la línea esté alta. Simplificaciones declaradas: sin encadenado de colas (tail-chaining) ni llegada tardía
/// (late-arrival), sin MPU y los accesos a E/S cuestan lo mismo que a la SRAM.
/// </summary>
public sealed partial class CortexM0
{
    public const int ExcNmi = 2, ExcHardFault = 3, ExcSvc = 11, ExcPendSv = 14, ExcSysTick = 15, ExcIrq0 = 16;

    private readonly IArmBus _bus;
    private readonly uint[] _r = new uint[16];
    private bool _n, _z, _c, _v;
    private uint _msp, _psp;
    private bool _primask, _spsel, _npriv;
    private int _ipsr;
    private ulong _active;   // bits por número de excepción
    private ulong _pending;
    private uint _irqLevels;
    private readonly byte[] _irqPriority = new byte[32];
    private byte _priSvc, _priPendSv, _priSysTick;
    private uint _enabled;
    private bool _event, _sleeping, _wfi, _sevOnPend, _sleepDeep;
    private bool _attention = true;

    public CortexM0(IArmBus bus, int number)
    {
        _bus = bus;
        Number = number;
    }

    /// <summary>El núcleo 0 o el 1 (lo que lee SIO.CPUID).</summary>
    public int Number { get; }

    /// <summary>Ciclos de clk_sys de este núcleo desde el arranque.</summary>
    public ulong Cycle { get; set; }

    public ulong Instructions { get; private set; }

    /// <summary>VTOR del SCB.</summary>
    public uint Vtor { get; set; }

    /// <summary>R0–R15 (R13 es el SP activo; R15, el PC de la instrucción siguiente a la de ahora).</summary>
    public uint this[int index]
    {
        get => _r[index];
        set => _r[index] = value;
    }

    public uint Pc
    {
        get => _r[15];
        set => _r[15] = value & ~1u;
    }

    public uint Sp
    {
        get => _r[13];
        set => _r[13] = value & ~3u;
    }

    public uint Xpsr
    {
        get => (_n ? 1u << 31 : 0) | (_z ? 1u << 30 : 0) | (_c ? 1u << 29 : 0) | (_v ? 1u << 28 : 0) | 1u << 24 | (uint)_ipsr;
        set
        {
            (_n, _z, _c, _v) = ((value & 1u << 31) != 0, (value & 1u << 30) != 0, (value & 1u << 29) != 0, (value & 1u << 28) != 0);
            _ipsr = (int)(value & 0x3F);
        }
    }

    public bool Primask
    {
        get => _primask;
        set
        {
            _primask = value;
            _attention = true;
        }
    }

    public uint Msp => _spsel && _ipsr == 0 ? _msp : _r[13];

    public uint Psp => _spsel && _ipsr == 0 ? _r[13] : _psp;

    public uint Control => (_spsel ? 2u : 0) | (_npriv ? 1u : 0);

    /// <summary>El número de la excepción en curso (0 en modo hilo).</summary>
    public int Ipsr => _ipsr;

    /// <summary>Dormido en WFI o WFE: no ejecuta hasta una interrupción o un evento.</summary>
    public bool Sleeping => _sleeping;

    /// <summary>Apagado o en reinicio (el núcleo 1 hasta que la bootrom lo lance): <see cref="Run"/> no ejecuta.</summary>
    public bool Off { get; set; }

    /// <summary>Un HardFault dentro de otro: la CPU se queda bloqueada (LOCKUP) hasta un reinicio.</summary>
    public bool Locked { get; private set; }

    /// <summary>Qué bloqueó la CPU (el último fallo), para el aviso.</summary>
    public string? FaultReason { get; private set; }

    /// <summary>Los primeros fallos (HardFault) con la instrucción que los dio, para el aviso y las pruebas.</summary>
    public List<string> FaultLog { get; } = [];

    /// <summary>La instrucción en el PC es un BKPT o un punto de parada: <see cref="Run"/> volvió sin ejecutarla.</summary>
    public bool AtBreak { get; private set; }

    /// <summary>Hay un depurador: BKPT para en lugar de dar HardFault.</summary>
    public bool DebuggerAttached { get; set; }

    private volatile bool _stop;

    /// <summary>Lo pidió el depurador (Ctrl+C de gdb): <see cref="Run"/> vuelve antes de la próxima instrucción.</summary>
    public bool StopRequested
    {
        get => _stop;
        set
        {
            _stop = value;
            _attention = true;
        }
    }

    private HashSet<uint>? _breaks;

    public void SetBreakpoint(uint address, bool on)
    {
        _breaks ??= [];
        if (on) _breaks.Add(address & ~1u);
        else _breaks.Remove(address & ~1u);
        _attention = true;
    }

    public void ClearBreakpoints() => _breaks = null;

    /// <summary>Ciclos que se llevó la última llamada a la ROM (para medir).</summary>
    public long RomCycles { get; private set; }

    /// <summary>El SysTick de este núcleo (lo atiende el chip, que da el reloj).</summary>
    public SysTick SysTick { get; } = new();

    /// <summary>Quien sabe cuántos ciclos lleva el SysTick y cuándo vence (el chip).</summary>
    public Action<CortexM0>? SysTickChanged { get; set; }

    // ── Reinicio y excepciones ───────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>El reinicio: SP y PC del vector de <paramref name="vtor"/>, modo hilo privilegiado con el MSP.</summary>
    public void Reset(uint vtor)
    {
        ClearState();
        Vtor = vtor;
        _r[13] = _bus.Read32(this, vtor) & ~3u;
        _r[14] = 0xFFFFFFFF;
        uint pc = _bus.Read32(this, vtor + 4);
        _r[15] = pc & ~1u;
        Off = false;
        _attention = true;
    }

    /// <summary>Todo el estado del procesador a su reinicio, sin leer la tabla de vectores (la PSM reiniciando el núcleo 1, §2.13).</summary>
    public void ClearState()
    {
        Array.Clear(_r);
        (_n, _z, _c, _v, _primask, _spsel, _npriv, _ipsr) = (false, false, false, false, false, false, false, 0);
        (_active, _pending, _enabled, _event, _sleeping, _wfi, _sevOnPend, _sleepDeep) = (0, 0, 0, false, false, false, false, false);
        Array.Clear(_irqPriority);
        (_priSvc, _priPendSv, _priSysTick) = (0, 0, 0);
        Locked = false;
        FaultReason = null;
        _faulting = false;
        _irqLevels = 0;
        Vtor = 0;
        SysTick.Reset();
        _msp = _psp = 0;
    }

    /// <summary>Arranca en <paramref name="pc"/> con <paramref name="sp"/> (la bootrom lanzando el núcleo 1 o el boot2).</summary>
    public void Start(uint pc, uint sp, uint lr = 0xFFFFFFFF)
    {
        _r[13] = sp & ~3u;
        _r[14] = lr;
        _r[15] = pc & ~1u;
        _sleeping = false;
        Off = false;
        _attention = true;
    }

    /// <summary>Las líneas de IRQ del chip hacia este núcleo (un bit por IRQ); por nivel.</summary>
    public uint IrqLevels
    {
        get => _irqLevels;
        set
        {
            uint rising = value & ~_irqLevels;
            _irqLevels = value;
            if (rising != 0)
            {
                _pending |= (ulong)rising << ExcIrq0;
                OnPend();
            }
        }
    }

    /// <summary>Una IRQ por flanco (como escribir NVIC_ISPR): queda pendiente aunque la línea baje.</summary>
    public void PendIrq(int irq)
    {
        _pending |= 1ul << (ExcIrq0 + irq);
        OnPend();
    }

    public void PendException(int number)
    {
        _pending |= 1ul << number;
        OnPend();
    }

    private void OnPend()
    {
        _attention = true;
        if (_sevOnPend) _event = true;
        if (_sleeping && (_sevOnPend && !_wfi || WouldTake())) Wake();
    }

    /// <summary>Un evento de SEV del otro núcleo (o de la E/S): despierta un WFE.</summary>
    public void SignalEvent()
    {
        _event = true;
        if (_sleeping && !_wfi) Wake();
    }

    private void Wake()
    {
        _sleeping = false;
        _event = _wfi && _event;
        _attention = true;
        Woken?.Invoke(this);
    }

    /// <summary>El núcleo despertó (el chip lo pone al día con el reloj).</summary>
    public Action<CortexM0>? Woken { get; set; }

    private int Priority(int exc) => exc switch
    {
        <= 1 => -3,
        ExcNmi => -2,
        ExcHardFault => -1,
        ExcSvc => _priSvc,
        ExcPendSv => _priPendSv,
        ExcSysTick => _priSysTick,
        >= ExcIrq0 => _irqPriority[exc - ExcIrq0],
        _ => 256,
    };

    private int ExecutionPriority()
    {
        int p = 256;
        for (ulong a = _active; a != 0; a &= a - 1)
            p = Math.Min(p, Priority(BitOperations.TrailingZeroCount(a)));
        if (_primask) p = Math.Min(p, 0);
        return p;
    }

    /// <summary>La excepción pendiente que se tomaría ahora (o -1).</summary>
    private int PendingToTake(bool ignorePrimask = false)
    {
        ulong candidates = _pending & ~((ulong)~_enabled << ExcIrq0 & 0xFFFF_FFFF_0000ul);
        if (candidates == 0) return -1;
        int exec = 256;
        for (ulong a = _active; a != 0; a &= a - 1)
            exec = Math.Min(exec, Priority(BitOperations.TrailingZeroCount(a)));
        if (_primask && !ignorePrimask) exec = Math.Min(exec, 0);
        int best = -1, bestPri = int.MaxValue;
        for (ulong c = candidates; c != 0; c &= c - 1)
        {
            int e = BitOperations.TrailingZeroCount(c), p = Priority(e);
            if (p < bestPri) (best, bestPri) = (e, p);
        }
        return bestPri < exec ? best : -1;
    }

    // Con PRIMASK, WFI despierta igual con una interrupción pendiente que tendría prioridad (B1.5.19 de DDI 0419).
    private bool WouldTake() => PendingToTake(ignorePrimask: true) >= 0;

    private bool _faulting;

    private uint _instructionPc;

    private void Fault(string reason)
    {
        FaultReason = reason;
        if (FaultLog.Count < 16) FaultLog.Add($"0x{_instructionPc:X8}: {reason}");
        // El retorno del HardFault es la instrucción que falló.
        _r[15] = _instructionPc;
        // Solo un fallo dentro del HardFault o del NMI bloquea (B1.5.15); otro en la misma instrucción, con el HardFault ya pendiente, no.
        if (_ipsr == ExcHardFault || _ipsr == ExcNmi)
        {
            Locked = true;
            return;
        }
        if (_faulting) return;
        _faulting = true;
        _pending |= 1ul << ExcHardFault;
        _attention = true;
    }

    private void Enter(int exc, uint returnAddress)
    {
        _faulting = false;
        uint xpsr = Xpsr & ~0x200u;
        uint sp = _r[13];
        bool align = (sp & 4) != 0;
        sp = (sp - 32) & ~7u;
        if (align) xpsr |= 0x200;
        if (!Push(sp, xpsr, returnAddress)) return;
        uint excReturn = _ipsr != 0 ? 0xFFFFFFF1 : _spsel ? 0xFFFFFFFD : 0xFFFFFFF9;
        _r[13] = sp;
        // En modo excepción el SP es el MSP.
        if (_ipsr == 0 && _spsel)
        {
            _psp = sp;
            _r[13] = _msp;
        }
        _pending &= ~(1ul << exc);
        _active |= 1ul << exc;
        _ipsr = exc;
        _r[14] = excReturn;
        uint vector = _bus.Read32(this, Vtor + (uint)exc * 4);
        if ((vector & 1) == 0)
        {
            Fault($"el vector {exc} (0x{vector:X8}) no tiene el bit Thumb");
            return;
        }
        _r[15] = vector & ~1u;
        Cycle += 15;
        _attention = true;
        Entered?.Invoke(this, exc);
    }

    /// <summary>Entró en una excepción (el chip borra lo que se borre al atenderla).</summary>
    public Action<CortexM0, int>? Entered { get; set; }

    private bool Push(uint sp, uint xpsr, uint returnAddress)
    {
        if (_bus.Faults(sp) || _bus.Faults(sp + 28))
        {
            Locked = true;
            FaultReason = $"la pila (0x{sp:X8}) no es memoria al entrar en una excepción";
            return false;
        }
        _bus.Write32(this, sp, _r[0]);
        _bus.Write32(this, sp + 4, _r[1]);
        _bus.Write32(this, sp + 8, _r[2]);
        _bus.Write32(this, sp + 12, _r[3]);
        _bus.Write32(this, sp + 16, _r[12]);
        _bus.Write32(this, sp + 20, _r[14]);
        _bus.Write32(this, sp + 24, returnAddress);
        _bus.Write32(this, sp + 28, xpsr);
        return true;
    }

    private void ExceptionReturn(uint excReturn)
    {
        int exc = _ipsr;
        _active &= ~(1ul << exc);
        // Una IRQ por nivel con la línea aún alta vuelve a quedar pendiente.
        if (exc >= ExcIrq0 && (_irqLevels >> (exc - ExcIrq0) & 1) != 0) _pending |= 1ul << exc;
        uint frame;
        switch (excReturn & 0xF)
        {
            case 0x1:
                frame = _r[13];
                break;
            case 0x9:
                frame = _r[13];
                _spsel = false;
                break;
            case 0xD:
                _msp = _r[13];
                frame = _psp;
                _spsel = true;
                break;
            default:
                Fault($"EXC_RETURN 0x{excReturn:X8} no vale");
                return;
        }
        uint xpsr = _bus.Read32(this, frame + 28);
        _r[0] = _bus.Read32(this, frame);
        _r[1] = _bus.Read32(this, frame + 4);
        _r[2] = _bus.Read32(this, frame + 8);
        _r[3] = _bus.Read32(this, frame + 12);
        _r[12] = _bus.Read32(this, frame + 16);
        _r[14] = _bus.Read32(this, frame + 20);
        _r[15] = _bus.Read32(this, frame + 24) & ~1u;
        frame += 32;
        if ((xpsr & 0x200) != 0) frame |= 4;
        _r[13] = frame;
        Xpsr = xpsr;
        if ((excReturn & 0xF) != 0x1) _ipsr = 0;
        _attention = true;
        Cycle += 10;
        // El retorno de excepción pone el evento de WFE (B1.5.18).
        _event = true;
        // EPSR.T = 0 en el marco: la instrucción de vuelta no se puede ejecutar (B1.4.2): HardFault con ella como retorno.
        if ((xpsr & 1u << 24) == 0)
        {
            _instructionPc = _r[15];
            Fault("EPSR.T = 0 al volver de la excepción");
        }
    }

    // ── Bucle ────────────────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Ejecuta hasta que <see cref="Cycle"/> llegue a <paramref name="untilCycle"/>, se duerma, pare en un punto de parada o se bloquee.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public void Run(ulong untilCycle)
    {
        AtBreak = false;
        RunLimit = untilCycle;
        while (Cycle < RunLimit)
        {
            if (Off || Locked || _sleeping) return;
            if (_attention)
            {
                _attention = false;
                if (_stop)
                {
                    _attention = true;
                    return;
                }
                int take = PendingToTake();
                if (take >= 0)
                {
                    Enter(take, _r[15]);
                    if (Locked) return;
                    continue;
                }
                if (_breaks is { Count: > 0 } && _breaks.Contains(_r[15]) && !_stepOver)
                {
                    _attention = true;
                    AtBreak = true;
                    return;
                }
                _stepOver = false;
                if (_breaks is { Count: > 0 }) _attention = true;
            }
            Step();
            if (_breaks is { Count: > 0 }) _attention = true;
        }
    }

    private bool _stepOver;

    /// <summary>El ciclo hasta el que corre <see cref="Run"/>: el chip lo baja si se arma un evento antes.</summary>
    public ulong RunLimit { get; set; }

    /// <summary>Ejecuta una sola instrucción (el paso del depurador), aunque haya un punto de parada en ella.</summary>
    public void StepOne()
    {
        int take = PendingToTake();
        if (take >= 0) Enter(take, _r[15]);
        else if (!Off && !Locked && !_sleeping)
        {
            ushort op = _bus.Read16(this, _r[15]);
            if ((op & 0xFF00) == 0xBE00)
            {
                // Con el depurador, BKPT para (no da HardFault): el paso se queda en él.
                if (DebuggerAttached) AtBreak = true;
                else Fault("BKPT");
            }
            else Step();
        }
        _attention = true;
    }

    /// <summary>Salta el punto de parada del PC actual en la próxima <see cref="Run"/> (seguir tras parar en él).</summary>
    public void ResumeFromBreak()
    {
        _stepOver = true;
        _attention = true;
    }

    /// <summary>Lo que el núcleo hace al ejecutar WFI o WFE con nada pendiente: duerme (el chip salta al siguiente evento).</summary>
    private void Sleep(bool wfi)
    {
        if (!wfi && _event)
        {
            _event = false;
            return;
        }
        if (WouldTake()) return;
        _wfi = wfi;
        _sleeping = true;
    }

    // ── Memoria ─────────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>La SRAM y la flash del chip para los accesos rápidos (las pone el chip; vacías, todo va por el bus).</summary>
    public byte[] Sram { get; set; } = [];

    public byte[] Flash { get; set; } = [];

    private uint Load32(uint a)
    {
        if (a - 0x20000000u < (uint)Sram.Length && (a & 3) == 0) return System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(Sram.AsSpan((int)(a - 0x20000000u)));
        if ((a & 3) != 0) { Fault($"LDR desalineado en 0x{a:X8}"); return 0; }
        if (a >= 0xE0000000) return Ppb.Read(this, a);
        if (_bus.Faults(a)) { Fault($"lectura de 0x{a:X8}, que no es de nada"); return 0; }
        return _bus.Read32(this, a);
    }

    private uint Load16(uint a)
    {
        if ((a & 1) != 0) { Fault($"LDRH desalineado en 0x{a:X8}"); return 0; }
        if (a >= 0xE0000000) return Ppb.Read(this, a & ~3u) >> (int)(8 * (a & 2)) & 0xFFFF;
        if (_bus.Faults(a)) { Fault($"lectura de 0x{a:X8}, que no es de nada"); return 0; }
        return _bus.Read16(this, a);
    }

    private uint Load8(uint a)
    {
        if (a >= 0xE0000000) return Ppb.Read(this, a & ~3u) >> (int)(8 * (a & 3)) & 0xFF;
        if (_bus.Faults(a)) { Fault($"lectura de 0x{a:X8}, que no es de nada"); return 0; }
        return _bus.Read8(this, a);
    }

    private void Store32(uint a, uint v)
    {
        if (a - 0x20000000u < (uint)Sram.Length && (a & 3) == 0)
        {
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(Sram.AsSpan((int)(a - 0x20000000u)), v);
            return;
        }
        if ((a & 3) != 0) { Fault($"STR desalineado en 0x{a:X8}"); return; }
        if (a >= 0xE0000000) { Ppb.Write(this, a, v); return; }
        if (_bus.WriteFaults(a)) { Fault($"escritura en 0x{a:X8}, que no es de nada"); return; }
        _bus.Write32(this, a, v);
    }

    private void Store16(uint a, uint v)
    {
        if ((a & 1) != 0) { Fault($"STRH desalineado en 0x{a:X8}"); return; }
        if (a >= 0xE0000000) { PpbNarrow(a, v, 0xFFFF); return; }
        if (_bus.WriteFaults(a)) { Fault($"escritura en 0x{a:X8}, que no es de nada"); return; }
        _bus.Write16(this, a, (ushort)v);
    }

    private void Store8(uint a, uint v)
    {
        if (a >= 0xE0000000) { PpbNarrow(a, v, 0xFF); return; }
        if (_bus.WriteFaults(a)) { Fault($"escritura en 0x{a:X8}, que no es de nada"); return; }
        _bus.Write8(this, a, (byte)v);
    }

    /// <summary>
    /// Un STRB o STRH al PPB escribe solo su carril: en los registros de poner y quitar (ISER, ICER, ISPR, ICPR) los demás carriles
    /// van a 0, que no cambia nada; en los demás (las prioridades de NVIC_IPR, el SCB) se conserva lo que había.
    /// </summary>
    private void PpbNarrow(uint a, uint v, uint width)
    {
        int lane = (int)(a & 3) * 8;
        uint word = a & ~3u, mask = width << lane, value = (v & width) << lane;
        if (word is >= 0xE000E100 and < 0xE000E300) Ppb.Write(this, word, value);
        else Ppb.Write(this, word, (Ppb.Read(this, word, peek: true) & ~mask) | value);
    }

    /// <summary>Lo que ve el depurador: memoria sin fallos (el PPB incluido).</summary>
    public uint DebugRead32(uint a) => a >= 0xE0000000 ? Ppb.Read(this, a & ~3u, peek: true) : _bus.Faults(a) ? 0 : _bus.Read32(this, a & ~3u);

    // ── PPB: SysTick, NVIC y SCB ──────────────────────────────────────────────────────────────────────────────────────

    private static class Ppb
    {
        public static uint Read(CortexM0 c, uint a, bool peek = false) => a switch
        {
            0xE000E010 => peek ? c.SysTick.PeekCsr() : c.SysTick.ReadCsr(),
            0xE000E014 => c.SysTick.Reload,
            0xE000E018 => c.SysTick.Current(c.Cycle),
            0xE000E01C => 0x00000000,
            0xE000E100 or 0xE000E180 => c._enabled,
            0xE000E200 or 0xE000E280 => (uint)(c._pending >> ExcIrq0),
            >= 0xE000E400 and <= 0xE000E41C => c.IprWord((int)(a - 0xE000E400) / 4),
            0xE000ED00 => 0x410CC601,
            0xE000ED04 => c.Icsr(),
            0xE000ED08 => c.Vtor,
            0xE000ED0C => 0xFA050000,
            0xE000ED10 => (c._sevOnPend ? 0x10u : 0) | (c._sleepDeep ? 4u : 0),
            0xE000ED14 => 0x208,
            0xE000ED1C => (uint)c._priSvc << 24,
            0xE000ED20 => (uint)c._priPendSv << 16 | (uint)c._priSysTick << 24,
            0xE000ED24 => (c._pending >> ExcSvc & 1) != 0 ? 1u << 15 : 0,
            0xE000ED90 => 0x00000800,
            _ => 0,
        };

        public static void Write(CortexM0 c, uint a, uint v)
        {
            switch (a)
            {
                case 0xE000E010: c.SysTick.WriteCsr(v, c.Cycle); c.SysTickChanged?.Invoke(c); break;
                case 0xE000E014: c.SysTick.Reload = v & 0xFFFFFF; c.SysTickChanged?.Invoke(c); break;
                case 0xE000E018: c.SysTick.ClearCurrent(c.Cycle); c.SysTickChanged?.Invoke(c); break;
                case 0xE000E100: c._enabled |= v; c._attention = true; break;
                case 0xE000E180: c._enabled &= ~v; break;
                case 0xE000E200: c._pending |= (ulong)v << ExcIrq0; c.OnPend(); break;
                case 0xE000E280:
                    // Por nivel: si la línea sigue alta, vuelve a quedar pendiente en el acto.
                    c._pending &= ~((ulong)(v & ~c._irqLevels) << ExcIrq0);
                    break;
                case >= 0xE000E400 and <= 0xE000E41C:
                {
                    int w = (int)(a - 0xE000E400) / 4;
                    for (int i = 0; i < 4; i++) c._irqPriority[w * 4 + i] = (byte)(v >> (8 * i) & 0xC0);
                    c._attention = true;
                    break;
                }
                case 0xE000ED04:
                    if ((v & 1u << 31) != 0) c.PendException(ExcNmi);
                    if ((v & 1u << 28) != 0) c.PendException(ExcPendSv);
                    if ((v & 1u << 27) != 0) c._pending &= ~(1ul << ExcPendSv);
                    if ((v & 1u << 26) != 0) c.PendException(ExcSysTick);
                    if ((v & 1u << 25) != 0) c._pending &= ~(1ul << ExcSysTick);
                    break;
                case 0xE000ED08: c.Vtor = v & 0xFFFFFF00; break;
                case 0xE000ED0C:
                    if (v >> 16 == 0x05FA && (v & 4) != 0) c.ResetRequested?.Invoke();
                    break;
                case 0xE000ED10: (c._sevOnPend, c._sleepDeep) = ((v & 0x10) != 0, (v & 4) != 0); break;
                case 0xE000ED1C: c._priSvc = (byte)(v >> 24 & 0xC0); c._attention = true; break;
                case 0xE000ED20: (c._priPendSv, c._priSysTick) = ((byte)(v >> 16 & 0xC0), (byte)(v >> 24 & 0xC0)); c._attention = true; break;
            }
        }
    }

    /// <summary>AIRCR.SYSRESETREQ: el chip se reinicia.</summary>
    public Action? ResetRequested { get; set; }

    private uint IprWord(int w) => (uint)(_irqPriority[w * 4] | _irqPriority[w * 4 + 1] << 8 | _irqPriority[w * 4 + 2] << 16 | _irqPriority[w * 4 + 3] << 24);

    private uint Icsr()
    {
        int pending = -1;
        for (ulong c = _pending; c != 0; c &= c - 1)
        {
            int e = BitOperations.TrailingZeroCount(c);
            if (pending < 0 || Priority(e) < Priority(pending)) pending = e;
        }
        uint v = (uint)_ipsr;
        if (pending > 0) v |= (uint)pending << 12;
        if ((_pending & 0xFFFF_FFFF_0000ul) != 0) v |= 1u << 22;
        if ((_pending >> ExcPendSv & 1) != 0) v |= 1u << 28;
        if ((_pending >> ExcSysTick & 1) != 0) v |= 1u << 26;
        if ((_pending >> ExcNmi & 1) != 0) v |= 1u << 31;
        return v;
    }

    /// <summary>El SysTick venció (lo llama el chip): COUNTFLAG y, con TICKINT, la excepción.</summary>
    public void SysTickFired()
    {
        if (SysTick.Fire()) PendException(ExcSysTick);
    }

    /// <summary>Bloquea la CPU con un motivo (la bootrom mínima, cuando el programa salta a donde no hay nada).</summary>
    public void Lock(string reason)
    {
        Locked = true;
        FaultReason = reason;
    }

    /// <summary>Vuelve de una función de la ROM como su BX LR.</summary>
    public void ReturnFromRom() => BxWritePc(_r[14]);

    /// <summary>Las banderas NZCV (las comparaciones de la ROM que dejan su resultado en ellas).</summary>
    public void SetFlags(bool n, bool z, bool c, bool v) => (_n, _z, _c, _v) = (n, z, c, v);

    /// <summary>Tiempo de espera hasta poder tomar algo: para el chip, si el núcleo duerme y nada lo despertará salvo un evento.</summary>
    public bool CanWake => WouldTake() || (!_wfi && _event);
}

/// <summary>
/// El SysTick de un Cortex-M0+ (B3.3 de DDI 0419): CSR, RVR y CVR. Cuenta hacia abajo con el reloj del núcleo (CLKSOURCE = 1) o con
/// la referencia externa (en el RP2040, el tic de 1 µs del perro guardián, §2.4.7 de la hoja); al llegar a 0 recarga, pone
/// COUNTFLAG y, con TICKINT, pide la excepción. El valor se calcula al leerlo desde el ciclo de la última carga.
/// </summary>
public sealed class SysTick
{
    private uint _csr;
    private ulong _loadedAt;
    private uint _loadedValue;
    private bool _countFlag;

    public uint Reload { get; set; }

    public bool Enabled => (_csr & 1) != 0;

    public bool TickInt => (_csr & 2) != 0;

    /// <summary>Cuenta con el reloj del núcleo (si no, con el tic de 1 µs: el chip pone <see cref="CyclesPerTick"/>).</summary>
    public bool CoreClock => (_csr & 4) != 0;

    /// <summary>Ciclos del núcleo por cuenta (1 con el reloj del núcleo; f_sys/1 MHz con la referencia externa).</summary>
    public ulong CyclesPerTick { get; set; } = 1;

    public void Reset() => (_csr, _loadedAt, _loadedValue, _countFlag, Reload) = (0, 0, 0, false, 0);

    public uint PeekCsr() => _csr | (_countFlag ? 1u << 16 : 0);

    public uint ReadCsr()
    {
        uint v = _csr | (_countFlag ? 1u << 16 : 0);
        _countFlag = false;
        return v;
    }

    public void WriteCsr(uint v, ulong cycle)
    {
        bool was = Enabled;
        uint current = Current(cycle);
        _csr = v & 7;
        // Al poner ENABLE la cuenta se carga de RVR (B3.3.3), quede el resto que quede.
        if (Enabled && !was) (_loadedAt, _loadedValue) = (cycle, Reload);
        else if (!Enabled) (_loadedAt, _loadedValue) = (cycle, current);
    }

    public void ClearCurrent(ulong cycle)
    {
        (_loadedAt, _loadedValue) = (cycle, Enabled ? Reload : 0);
        _countFlag = false;
    }

    public uint Current(ulong cycle)
    {
        if (!Enabled) return _loadedValue;
        ulong ticks = (cycle - _loadedAt) / Math.Max(1, CyclesPerTick);
        if (ticks <= _loadedValue) return (uint)(_loadedValue - ticks);
        if (Reload == 0) return 0;
        ulong after = ticks - _loadedValue - 1;
        return (uint)(Reload - after % ((ulong)Reload + 1));
    }

    /// <summary>El próximo ciclo en que llega a 0 (o <see cref="ulong.MaxValue"/>).</summary>
    public ulong NextZero(ulong cycle)
    {
        if (!Enabled) return ulong.MaxValue;
        uint current = Current(cycle);
        // RVR = 0 lo para en la siguiente vuelta (B3.3.1).
        if (Reload == 0 && current == 0) return ulong.MaxValue;
        ulong per = Math.Max(1, CyclesPerTick);
        ulong ticks = current == 0 ? (ulong)Reload + 1 : current;
        return cycle + ticks * per;
    }

    /// <summary>Llegó a 0: COUNTFLAG; true si pide la excepción.</summary>
    public bool Fire()
    {
        _countFlag = true;
        return TickInt;
    }
}
