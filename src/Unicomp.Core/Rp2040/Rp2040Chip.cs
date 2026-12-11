// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using Unicomp.Core.Cosim;

namespace Unicomp.Core.Rp2040;

/// <summary>Lo que el chip le cuenta al mundo y le pregunta (el <see cref="Rp2040Mcu"/> o un anfitrión de prueba). Los instantes, en ns del micro.</summary>
public interface IRp2040Host
{
    void PinChanged(ulong ns, PinState state);

    void Pwm(ulong ns, PwmDescriptor pwm);

    /// <summary>Un byte que sale por una «UART» del monitor: 0 es el USB CDC, 1 la UART0, 2 la UART1.</summary>
    void UartByte(ulong ns, int uart, uint baud, uint frameNs, byte value);

    void Notice(ulong ns, string text);

    /// <summary>Una llamada síncrona de bus (I²C, SPI, 1-Wire) como las del layout 1.2.</summary>
    uint BusCall(ulong ns, uint kind, uint a, uint b);

    /// <summary>La tensión (V) de la fila de la pista analógica: 0–3 son GP26–GP29, 4 es la alimentación (ADC_VREF); NaN al aire.</summary>
    double Analog(int row, ulong ns);

    /// <summary>La temperatura del chip (°C) para su sensor del ADC.</summary>
    double TemperatureC => 27;
}

/// <summary>
/// El RP2040 (hoja de datos de Raspberry Pi, «RP2040 Datasheet», citada por sección): dos Cortex-M0+, la ROM (una bootrom mínima en C#,
/// <see cref="Rp2040Rom"/>), 264 KiB de SRAM con su alias sin entrelazar, la flash QSPI de la placa por XIP y el SSI, y los periféricos
/// del APB, del AHB-Lite y del SIO. El tiempo va en ps; los dos núcleos corren por tramos cortos al mismo reloj (clk_sys, que sale de
/// los PLL y los divisores de CLOCKS) y los periféricos van por eventos con su instante. Al dormir los dos núcleos, el reloj salta al
/// siguiente evento.
/// </summary>
public sealed partial class Rp2040Chip : IArmBus
{
    public const uint RomSize = 0x4000, SramSize = 264 * 1024, SramBase = 0x20000000, XipBase = 0x10000000;

    /// <summary>Ciclos que un núcleo adelanta al otro como mucho.</summary>
    private const ulong Slice = 64;

    private readonly CortexM0[] _cores;
    private readonly RpPeripheral?[] _apb = new RpPeripheral?[32];
    private readonly PriorityQueue<(RpEvent Event, int Generation), (ulong Ps, long Seq)> _queue = new();
    private long _seq;
    private ulong _nowPs;
    private CortexM0? _running;

    public Rp2040Chip(IRp2040Host host, int flashBytes = 2 * 1024 * 1024)
    {
        Host = host;
        Flash = new byte[flashBytes];
        Array.Fill(Flash, (byte)0xFF);
        Sram = new byte[SramSize];
        UsbRam = new byte[4096];
        Rom = Rp2040Rom.Build();
        _cores = [new CortexM0(this, 0), new CortexM0(this, 1)];
        foreach (var c in _cores)
        {
            (c.Sram, c.Flash) = (Sram, Flash);
            c.Woken = Woke;
            c.SendEvent = Sev;
            c.ResetRequested = () => Schedule(NowPs, _ => Reset(warm: false));
            c.SysTickChanged = ArmSysTick;
            c.Entered = (_, _) => { };
        }
        Clocks = new RpClocks(this);
        Resets = new RpResets(this);
        Psm = new RpPsm(this);
        Watchdog = new RpWatchdog(this);
        Sio = new RpSio(this);
        Gpio = new RpGpio(this);
        Pads = new RpPads(this);
        _softI2c = new RpSoftI2c(this);
        Timer = new RpTimer(this);
        Uarts = [new RpUart(this, 0), new RpUart(this, 1)];
        Spis = [new RpSpi(this, 0), new RpSpi(this, 1)];
        I2cs = [new RpI2c(this, 0), new RpI2c(this, 1)];
        Adc = new RpAdc(this);
        Pwm = new RpPwm(this);
        Usb = new RpUsb(this);
        Pios = [new RpPio(this, 0), new RpPio(this, 1)];
        Dma = new RpDma(this);
        Ssi = new RpSsi(this);
        Xip = new RpXip(this);
        _xipAux = new RpXipAux(this);
        IoQspi = new RpIoQspi(this);
        Rom2 = new Rp2040Rom(this);
        Map(0, new RpSysInfo(this));
        Map(1, SysCfg = new RpSysCfg(this));
        Map(2, Clocks);
        Map(3, Resets);
        Map(4, Psm);
        Map(5, Gpio);
        Map(6, IoQspi);
        Map(7, Pads);
        Map(8, PadsQspi = new RpScratch(this, 0x40020000, 0x18));
        Map(9, _xosc = new RpXosc(this));
        Map(10, Clocks.PllSys);
        Map(11, Clocks.PllUsb);
        Map(12, BusCtrl = new RpBusCtrl(this));
        Map(13, Uarts[0]);
        Map(14, Uarts[1]);
        Map(15, Spis[0]);
        Map(16, Spis[1]);
        Map(17, I2cs[0]);
        Map(18, I2cs[1]);
        Map(19, Adc);
        Map(20, Pwm);
        Map(21, Timer);
        Map(22, Watchdog);
        Map(23, Rtc = new RpRtc(this));
        Map(24, _rosc = new RpRosc(this));
        Map(25, Vreg = new RpVreg(this));
        Map(27, Tbman = new RpScratch(this, 0x4006C000, 0x4, 0x5));
    }

    private void Map(int block, RpPeripheral p) => _apb[block] = p;

    public IRp2040Host Host { get; }

    /// <summary>El cerrojo del chip: el hilo del gdbstub y el de la simulación no lo tocan a la vez.</summary>
    public object Sync { get; } = new();

    public byte[] Rom { get; }

    public byte[] Flash { get; }

    /// <summary>La caché de XIP y su XIP_CTRL.</summary>
    public RpXip Xip { get; }

    /// <summary>Lo copia el DMA: los fallos de la caché de XIP no esperan en un núcleo.</summary>
    internal bool InDma { get; set; }

    private readonly RpXipAux _xipAux;

    public ushort FetchFlash(CortexM0 core, uint pc, out int stall) => Xip.Fetch16(pc, out stall);

    public bool WriteFaults(uint a) => Faults(a) || Xip.BadWrite(a);

    // Una lectura de datos de la flash pasa por la caché: el núcleo espera lo que cueste un fallo.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private uint XipData(CortexM0 core, uint a)
    {
        uint w = Xip.Load(a, out int stall);
        if (stall > 0 && !InDma) core.Cycle += (ulong)stall;
        return w;
    }

    public byte[] Sram { get; }

    /// <summary>La DPRAM del USB (4 KiB en 0x50100000).</summary>
    public byte[] UsbRam { get; }

    public CortexM0 Core0 => _cores[0];

    public CortexM0 Core1 => _cores[1];

    public IReadOnlyList<CortexM0> Cores => _cores;

    public RpClocks Clocks { get; }

    public RpResets Resets { get; }

    public RpPsm Psm { get; }

    public RpWatchdog Watchdog { get; }

    public RpSio Sio { get; }

    public RpGpio Gpio { get; }

    public RpPads Pads { get; }

    private readonly RpSoftI2c _softI2c;

    public RpTimer Timer { get; }

    public RpUart[] Uarts { get; }

    public RpSpi[] Spis { get; }

    public RpI2c[] I2cs { get; }

    public RpAdc Adc { get; }

    public RpPwm Pwm { get; }

    public RpUsb Usb { get; }

    public RpPio[] Pios { get; }

    public RpDma Dma { get; }

    public RpSsi Ssi { get; }

    public RpIoQspi IoQspi { get; }

    internal Rp2040Rom Rom2 { get; }

    public RpVreg Vreg { get; }

    public RpRtc Rtc { get; }

    /// <summary>La radio de la Pico W en GP23–GP25 y GP29 (null en la Pico).</summary>
    public Cyw43439? Cyw43 { get; private set; }

    /// <summary>Monta el CYW43439 de la Pico W (una vez).</summary>
    public Cyw43439 AddCyw43() => Cyw43 ??= new Cyw43439(this);

    private readonly RpXosc _xosc;
    private readonly RpRosc _rosc;

    public RpSysCfg SysCfg { get; }

    public RpBusCtrl BusCtrl { get; }

    public RpScratch PadsQspi { get; }

    public RpScratch Tbman { get; }

    /// <summary>Instrucciones de los dos núcleos.</summary>
    public ulong Instructions => _cores[0].Instructions + _cores[1].Instructions;

    /// <summary>Lo que lleva cada aviso dado (uno por texto).</summary>
    private readonly HashSet<string> _noticed = [];

    /// <summary>Un aviso para el montaje (una vez por texto).</summary>
    public void Notice(string text)
    {
        if (_noticed.Add(text)) Host.Notice(NowNs, text);
    }

    // ── Tiempo ──────────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>El instante de ahora en ps: el del núcleo que corre o el del evento que se atiende.</summary>
    public ulong NowPs => _running is { } c ? Clocks.PsAt(c.Cycle) : _nowPs;

    public ulong NowNs => NowPs / 1000;

    /// <summary>El ciclo de clk_sys de ahora.</summary>
    public ulong NowCycle => _running?.Cycle ?? Clocks.CycleAt(_nowPs);

    /// <summary>El núcleo que está ejecutando (null fuera de él: eventos, mundo).</summary>
    public CortexM0? Running => _running;

    public void Arm(RpEvent e, ulong ps)
    {
        // El núcleo que corre no pasa del instante del evento nuevo.
        if (_running is { } c)
        {
            ulong cycle = Clocks.CycleAt(ps);
            if (cycle < c.RunLimit) c.RunLimit = Math.Max(cycle, c.Cycle);
        }
        e.Generation++;
        e.At = ps;
        _queue.Enqueue((e, e.Generation), (ps, _seq++));
    }

    /// <summary>Una acción suelta en un instante (las entradas del mundo).</summary>
    public void Schedule(ulong ps, Action<ulong> action) => Arm(new RpEvent(this, action), ps);

    private bool NextEvent(out ulong ps)
    {
        while (_queue.TryPeek(out var item, out var key))
        {
            if (item.Event.Generation == item.Generation)
            {
                ps = key.Ps;
                return true;
            }
            _queue.Dequeue();
        }
        ps = ulong.MaxValue;
        return false;
    }

    /// <summary>
    /// Corre el chip hasta <paramref name="targetPs"/>: el núcleo más atrasado da un tramo (como mucho <see cref="Slice"/> ciclos por
    /// delante del otro y nunca más allá del próximo evento), y un evento se atiende cuando los dos núcleos que corren lo han alcanzado.
    /// False si paró el depurador (<see cref="Stopped"/>).
    /// </summary>
    public bool RunUntil(ulong targetPs)
    {
        Stopped = null;
        while (true)
        {
            if (StopRequested)
            {
                StopRequested = false;
                Stopped = Core0;
                return false;
            }
            NextEvent(out ulong eventPs);
            if (eventPs <= targetPs && eventPs <= _nowPs)
            {
                var (e, _) = _queue.Dequeue();
                e.At = ulong.MaxValue;
                e.Fire(eventPs);
                continue;
            }
            ulong limitPs = Math.Min(targetPs, eventPs), limitCycle = Clocks.CycleAt(limitPs);
            CortexM0? c = null;
            foreach (var k in _cores)
                if (Runnable(k) && k.Cycle < limitCycle && (c is null || k.Cycle < c.Cycle)) c = k;
            if (c is null)
            {
                // Lo que duerme queda al día con el reloj.
                _nowPs = Math.Max(_nowPs, limitPs);
                if (_nowPs >= targetPs && eventPs > targetPs) return true;
                continue;
            }
            var other = _cores[1 - c.Number];
            ulong until = Runnable(other) ? Math.Min(limitCycle, Math.Max(other.Cycle, c.Cycle) + Slice) : limitCycle;
            _running = c;
            try
            {
                c.Run(until);
            }
            finally
            {
                _running = null;
            }
            if (c.AtBreak || c.StopRequested)
            {
                Stopped = c;
                return false;
            }
            if (c.Locked) LockedUp(c);
        }
    }

    /// <summary>El núcleo que paró el depurador en la última corrida (null si no paró).</summary>
    public CortexM0? Stopped { get; set; }

    private bool Runnable(CortexM0 c) => !Dormant && !c.Off && !c.Locked && !c.Sleeping;

    /// <summary>
    /// DORMANT (§2.11.5): «coma» en XOSC.DORMANT o ROSC.DORMANT para el oscilador y con él todo lo que va a su reloj: los núcleos no
    /// ejecutan y el temporizador no cuenta. Lo despierta un suceso de DORMANT_WAKE en un pin (o la alarma del RTC con reloj externo).
    /// </summary>
    public bool Dormant { get; private set; }

    public const uint DormantComa = 0x636F6D61, DormantWake = 0x77616B65;

    internal void EnterDormant()
    {
        if (Dormant) return;
        Dormant = true;
        Timer.Freeze(true);
        // Lo que va a clk_sys (el PIO) se para; el RTC, si su reloj es de dentro.
        foreach (var pio in Pios) pio.Freeze(true);
        Rtc.Freeze(true);
        // El núcleo que escribió acaba su instrucción y no sigue.
        foreach (var c in _cores) c.RunLimit = Math.Min(c.RunLimit, c.Cycle);
        // Un suceso de despertar que ya está (un nivel, un flanco sin borrar) despierta en el acto (§2.11.5.2).
        Gpio.DormantWakeCheck();
    }

    internal void WakeFromDormant()
    {
        if (!Dormant) return;
        Dormant = false;
        Timer.Freeze(false);
        foreach (var pio in Pios) pio.Freeze(false);
        Rtc.Freeze(false);
        _xosc.Woke();
        _rosc.Woke();
        foreach (var c in _cores) Woke(c);
    }

    private readonly bool[] _lockNoticed = new bool[2];

    private void LockedUp(CortexM0 c)
    {
        if (_lockNoticed[c.Number]) return;
        _lockNoticed[c.Number] = true;
        Host.Notice(NowNs, $"El núcleo {c.Number} del RP2040 se bloqueó (LOCKUP) en 0x{c.Pc:X8}: {c.FaultReason}");
    }

    private void Woke(CortexM0 c)
    {
        ulong now = _running is { } r && r != c ? r.Cycle : Clocks.CycleAt(_nowPs);
        if (c.Cycle < now) c.Cycle = now;
    }

    private void Sev(CortexM0 from)
    {
        from.SetOwnEvent();
        _cores[1 - from.Number].SignalEvent();
    }

    // ── Interrupciones ───────────────────────────────────────────────────────────────────────────────────────────────────

    private uint _irqShared;
    private readonly uint[] _irqCore = new uint[2];

    /// <summary>La línea de una IRQ que va a los dos núcleos (todas menos IO_IRQ_BANK0 y las del SIO, que son de cada uno).</summary>
    public void SetIrq(int irq, bool level)
    {
        uint bit = 1u << irq;
        uint now = level ? _irqShared | bit : _irqShared & ~bit;
        if (now == _irqShared) return;
        _irqShared = now;
        _cores[0].IrqLevels = _irqShared | _irqCore[0];
        _cores[1].IrqLevels = _irqShared | _irqCore[1];
    }

    /// <summary>La línea de una IRQ de un solo núcleo.</summary>
    public void SetIrq(int core, int irq, bool level)
    {
        uint bit = 1u << irq;
        uint now = level ? _irqCore[core] | bit : _irqCore[core] & ~bit;
        if (now == _irqCore[core]) return;
        _irqCore[core] = now;
        _cores[core].IrqLevels = _irqShared | _irqCore[core];
    }

    public const int IrqTimer0 = 0, IrqPwmWrap = 4, IrqUsb = 5, IrqPio0 = 7, IrqPio1 = 9, IrqDma0 = 11, IrqIoBank0 = 13, IrqSioProc0 = 15,
        IrqSpi0 = 18, IrqUart0 = 20, IrqAdcFifo = 22, IrqI2c0 = 23, IrqRtc = 25;

    private readonly RpEvent?[] _sysTick = new RpEvent?[2];

    private void ArmSysTick(CortexM0 c)
    {
        var e = _sysTick[c.Number] ??= new RpEvent(this, _ =>
        {
            c.SysTickFired();
            ArmSysTick(c);
        });
        c.SysTick.CyclesPerTick = c.SysTick.CoreClock ? 1 : Math.Max(1, Clocks.SysHz / 1_000_000);
        // Con el núcleo dormido, apagado o bloqueado su ciclo está parado: se cuenta desde el reloj de ahora.
        ulong cycle = c.SysTick.NextZero(Math.Max(c.Cycle, NowCycle));
        if (cycle == ulong.MaxValue) e.Cancel();
        else e.Arm(Clocks.PsAt(cycle));
    }

    // ── Reinicio y carga ─────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>Lo que una imagen <c>no_flash</c> pone en la SRAM al arrancar (null si arranca de la flash).</summary>
    public List<(uint Address, byte[] Data)>? RamImage { get; set; }

    /// <summary>Lo pidió el depurador: <see cref="RunUntil"/> vuelve en cuanto lo ve, corran o duerman los núcleos.</summary>
    public bool StopRequested
    {
        get => _stopRequested;
        set => _stopRequested = value;
    }

    private volatile bool _stopRequested;

    /// <summary>Carga una imagen (UF2, ELF o binario de flash) en la flash.</summary>
    public void Load(byte[] image) => Rp2040Image.Load(this, image);

    /// <summary>
    /// El reinicio del chip: periféricos, SRAM (con <paramref name="warm"/> la SRAM se conserva), núcleo 1 esperando en la ROM y el
    /// núcleo 0 arrancando como la bootrom (§2.8.1): el boot2 de los primeros 256 B de la flash copiado a 0x20041F00 y llamado con LR = 0,
    /// o, tras un watchdog_reboot con su número mágico en SCRATCH4–7, el PC y el SP que dejó.
    /// </summary>
    public void Reset(bool warm = false)
    {
        (uint magic, uint check, uint pc, uint sp) = (Watchdog.Scratch[4], Watchdog.Scratch[5], Watchdog.Scratch[6], Watchdog.Scratch[7]);
        // Un reinicio arranca los osciladores: se sale de DORMANT (cada periférico deshace su parada en su Reset).
        Dormant = false;
        // Los eventos de los periféricos los cancela su Reset; los del mundo (entradas, 1-Wire, depurador) siguen en la cola.
        foreach (var e in _sysTick) e?.Cancel();
        foreach (var p in _apb) p?.Reset();
        foreach (var p in new RpPeripheral[] { Sio, Usb, Pios[0], Pios[1], Dma, Ssi }) p.Reset();
        Xip.Reset();
        Watchdog.ScratchKeep(warm);
        if (warm) Vreg.WarmReset();
        if (!warm) Array.Clear(Sram);
        _irqShared = 0;
        _irqCore[0] = _irqCore[1] = 0;
        foreach (var c in _cores) c.IrqLevels = 0;
        Array.Clear(_lockNoticed);
        foreach (var c in _cores)
        {
            c.Reset(0);
            c.Cycle = Clocks.CycleAt(_nowPs);
        }
        Core1.Off = true;
        Rom2.ResetLauncher();
        if (magic == 0xB007C0D3 && check == (pc ^ unchecked((uint)-0xB007C0D3)) && pc != 0)
        {
            Watchdog.Scratch[4] = 0;
            Core0.Start(pc, sp);
            return;
        }
        if (RamImage is { Count: > 0 } ram)
        {
            // Un programa de SRAM (no_flash): la bootrom lo copia y arranca desde la tabla de vectores del principio.
            foreach (var (address, data) in ram) data.CopyTo(Sram.AsSpan((int)(address - SramBase)));
            uint vt = ram.Min(r => r.Address);
            Core0.Vtor = vt;
            Core0.Start(Read32(Core0, vt + 4), Read32(Core0, vt));
            return;
        }
        Flash.AsSpan(0, 256).CopyTo(Sram.AsSpan(0x41F00));
        if (Flash.AsSpan(0, 256).IndexOfAnyExcept((byte)0xFF) < 0)
        {
            Host.Notice(NowNs, "La flash del RP2040 está vacía: la bootrom se queda en modo BOOTSEL (no hay programa)");
            Core0.Off = true;
            return;
        }
        // La pila de la bootrom está en lo alto de SRAM4 (§2.8.1): la de SRAM5 la ocupa el boot2.
        Core0.Start(0x20041F01, 0x20041000, 0);
    }

    // ── Bus ─────────────────────────────────────────────────────────────────────────────────────────────────────────────

    public bool Faults(uint a) => (a >> 24) switch
    {
        0x00 => a >= RomSize,
        0x10 or 0x11 or 0x12 or 0x13 => false,
        0x14 => false,
        0x15 => a >= 0x15004000,
        0x18 => false,
        0x20 => a >= SramBase + SramSize,
        0x21 => a >= 0x21040000,
        0x40 => a >= 0x40070000,
        0x50 => a >= 0x50500000,
        0xD0 => a >= 0xD0000180,
        0xE0 => false,
        _ => true,
    };

    /// <summary>La dirección del alias sin entrelazar (0x21000000) en la SRAM entrelazada (§2.6.2: palabra i del banco b).</summary>
    private static uint Unstriped(uint a)
    {
        uint off = a - 0x21000000, bank = off >> 16, word = (off & 0xFFFF) >> 2;
        return (word * 4 + bank) * 4 + (a & 3);
    }

    private XipCache? _xipSram;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public uint Read32(CortexM0 core, uint a)
    {
        if (a - SramBase < SramSize) return BinaryPrimitives.ReadUInt32LittleEndian(Sram.AsSpan((int)(a - SramBase)));
        if (a - XipBase < 0x04000000)
        {
            return XipData(core, a);
        }
        return ReadSlow(a & ~3u);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private uint FlashRead32(uint a)
    {
        int i = (int)(a & 0xFFFFFF) % Flash.Length;
        return BinaryPrimitives.ReadUInt32LittleEndian(Flash.AsSpan(i & ~3));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ushort Read16(CortexM0 core, uint a)
    {
        if (a - SramBase < SramSize) return BinaryPrimitives.ReadUInt16LittleEndian(Sram.AsSpan((int)(a - SramBase)));
        if (a - XipBase < 0x04000000)
        {
            return (ushort)(XipData(core, a) >> (int)(8 * (a & 2)));
        }
        // Fuera de todo, la búsqueda de instrucción da UDF: un HardFault como el del bus.
        if (Faults(a)) return 0xDEFE;
        return (ushort)(ReadSlow(a & ~3u) >> (int)(8 * (a & 2)));
    }

    public byte Read8(CortexM0 core, uint a)
    {
        if (a - SramBase < SramSize) return Sram[a - SramBase];
        if (a - XipBase < 0x04000000)
        {
            return (byte)(XipData(core, a) >> (int)(8 * (a & 3)));
        }
        return (byte)(ReadSlow(a & ~3u) >> (int)(8 * (a & 3)));
    }

    private uint ReadSlow(uint a)
    {
        switch (a >> 24)
        {
            case 0x00: return a < RomSize ? BinaryPrimitives.ReadUInt32LittleEndian(Rom.AsSpan((int)a)) : 0;
            case 0x14: return Xip.Read(a);
            case 0x15: return (_xipSram ??= new XipCache()).Read(a);
            case 0x18: return Ssi.Read(a & 0xFFF);
            case 0x21:
            {
                uint s = Unstriped(a);
                return s < SramSize ? BinaryPrimitives.ReadUInt32LittleEndian(Sram.AsSpan((int)s)) : 0;
            }
            case 0x40:
            {
                var p = a < 0x40070000 ? _apb[(a >> 14) & 0x1F] : null;
                if (p is null) return Unmapped(a);
                return p.Read(a & 0xFFF);
            }
            case 0x50: return AhbRead(a);
            case 0xD0: return Sio.ReadFor(_running?.Number ?? 0, a & 0xFFF);
            default: return 0;
        }
    }

    private uint Unmapped(uint a)
    {
        Notice($"Acceso a 0x{a:X8}, un bloque del RP2040 sin emular: lee 0");
        return 0;
    }

    private RpPeripheral? Ahb(uint a, out bool aliased) => (a >> 20) switch
    {
        0x500 => Set(Dma, out aliased, true),
        0x501 when (a & 0xF0000) == 0x10000 => Set(Usb, out aliased, true),
        0x502 => Set(Pios[0], out aliased, true),
        0x503 => Set(Pios[1], out aliased, true),
        0x504 => Set(_xipAux, out aliased, false),
        _ => Set(null, out aliased, false),
    };

    private static RpPeripheral? Set(RpPeripheral? p, out bool aliased, bool value)
    {
        aliased = value;
        return p;
    }

    private uint AhbRead(uint a)
    {
        if ((a & 0xFFFFF000) == 0x50100000) return BinaryPrimitives.ReadUInt32LittleEndian(UsbRam.AsSpan((int)(a & 0xFFF)));
        return Ahb(a, out _) is { } p ? p.Read(a & 0xFFF) : Unmapped(a);
    }

    public void Write32(CortexM0 core, uint a, uint v)
    {
        if (a - SramBase < SramSize)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(Sram.AsSpan((int)(a - SramBase)), v);
            return;
        }
        WriteSlow(a & ~3u, v, 0xFFFFFFFF);
    }

    public void Write16(CortexM0 core, uint a, ushort v)
    {
        if (a - SramBase < SramSize)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(Sram.AsSpan((int)(a - SramBase)), v);
            return;
        }
        // Escritura estrecha a la E/S (§2.1.4): el dato va repetido en los dos medios del bus y escribe la palabra entera.
        if (a >> 28 is 4 or 5 or 0xD && (a & 0xFFFFF000) != 0x50100000) WriteSlow(a & ~3u, v * 0x00010001u, 0xFFFFFFFF);
        else WriteSlow(a & ~3u, (uint)v << (int)(8 * (a & 2)), 0xFFFFu << (int)(8 * (a & 2)));
    }

    public void Write8(CortexM0 core, uint a, byte v)
    {
        if (a - SramBase < SramSize)
        {
            Sram[a - SramBase] = v;
            return;
        }
        if (a >> 28 is 4 or 5 or 0xD && (a & 0xFFFFF000) != 0x50100000) WriteSlow(a & ~3u, v * 0x01010101u, 0xFFFFFFFF);
        else WriteSlow(a & ~3u, (uint)v << (int)(8 * (a & 3)), 0xFFu << (int)(8 * (a & 3)));
    }

    /// <summary>Escribe por el bus (la E/S con sus alias atómicos); <paramref name="lanes"/> son los bytes que toca en la memoria.</summary>
    private void WriteSlow(uint a, uint v, uint lanes)
    {
        switch (a >> 24)
        {
            case 0x15:
                (_xipSram ??= new XipCache()).Write(a, v, lanes);
                return;
            case 0x14:
                Xip.Write(a, v);
                return;
            case 0x10 or 0x11 or 0x12 or 0x13:
                Xip.Written(a);
                return;
            case 0x00:
                return;
            case 0x18:
                Ssi.Write(a & 0xFFF, v, 0xFFFFFFFF);
                return;
            case 0x21:
            {
                uint s = Unstriped(a);
                if (s >= SramSize) return;
                uint old = BinaryPrimitives.ReadUInt32LittleEndian(Sram.AsSpan((int)s));
                BinaryPrimitives.WriteUInt32LittleEndian(Sram.AsSpan((int)s), (old & ~lanes) | (v & lanes));
                return;
            }
            case 0x40:
            {
                var p = a < 0x40070000 ? _apb[(a >> 14) & 0x1F] : null;
                if (p is null)
                {
                    Unmapped(a);
                    return;
                }
                Atomic(p, a, v);
                return;
            }
            case 0x50:
            {
                if ((a & 0xFFFFF000) == 0x50100000)
                {
                    uint old = BinaryPrimitives.ReadUInt32LittleEndian(UsbRam.AsSpan((int)(a & 0xFFF)));
                    uint nv = (old & ~lanes) | (v & lanes);
                    BinaryPrimitives.WriteUInt32LittleEndian(UsbRam.AsSpan((int)(a & 0xFFF)), nv);
                    Usb.DpramWritten(a & 0xFFF, old, nv);
                    return;
                }
                if (Ahb(a, out _) is { } p) Atomic(p, a, v);
                else Unmapped(a);
                return;
            }
            case 0xD0:
                Sio.WriteFor(_running?.Number ?? 0, a & 0xFFF, v);
                return;
        }
    }

    private static void Atomic(RpPeripheral p, uint a, uint v)
    {
        uint offset = a & 0xFFF;
        switch ((a >> 12) & 3)
        {
            case 0: p.Write(offset, v, 0xFFFFFFFF); break;
            case 1: p.Write(offset, ~p.Peek(offset), v); break;
            case 2: p.Write(offset, 0xFFFFFFFF, v); break;
            default: p.Write(offset, 0, v); break;
        }
    }

    public int RomCall(CortexM0 core, uint pc) => Rom2.Call(core, pc);

    /// <summary>La caché de XIP usada como SRAM (0x15000000, 16 KiB) cuando el programa la apaga.</summary>
    private sealed class XipCache
    {
        private readonly byte[] _ram = new byte[0x4000];

        public uint Read(uint a) => BinaryPrimitives.ReadUInt32LittleEndian(_ram.AsSpan((int)(a & 0x3FFC)));

        public void Write(uint a, uint v, uint lanes)
        {
            var s = _ram.AsSpan((int)(a & 0x3FFC));
            BinaryPrimitives.WriteUInt32LittleEndian(s, (BinaryPrimitives.ReadUInt32LittleEndian(s) & ~lanes) | (v & lanes));
        }
    }

    // ── Para el depurador y las pruebas ─────────────────────────────────────────────────────────────────────────────────

    /// <summary>Lee memoria sin efectos de E/S salvo los de lectura de los periféricos (para gdb).</summary>
    public byte DebugRead8(uint a)
    {
        if (Faults(a)) return 0;
        if (a >= 0xE0000000) return (byte)(_cores[0].DebugRead32(a & ~3u) >> (int)(8 * (a & 3)));
        // gdb lee la flash sin pasar por la caché (ni la cuenta ni la llena).
        if (a - XipBase < 0x04000000) return Flash[(int)(a & 0xFFFFFF) % Flash.Length];
        if (a >> 24 == 0x14) return 0;
        if (a >> 24 == 0x18) return (byte)(Ssi.Peek(a & 0xFFC) >> (int)(8 * (a & 3)));
        if (a >> 24 is 0x40 or 0x50 or 0xD0 && (a & 0xFFFFF000) != 0x50100000)
        {
            uint w = a >> 24 == 0xD0 ? Sio.Peek(a & 0xFFC) : (a >> 24 == 0x40 ? _apb[(a >> 14) & 0x1F] : Ahb(a, out _))?.Peek(a & 0xFFC) ?? 0;
            return (byte)(w >> (int)(8 * (a & 3)));
        }
        return Read8(_cores[0], a);
    }

    public void DebugWrite8(uint a, byte v)
    {
        if (Faults(a)) return;
        if (a - XipBase < 0x04000000)
        {
            Flash[(int)(a & 0xFFFFFF) % Flash.Length] = v;
            Xip.Written(0x10000000 | (a & 0xFFFFFF));
            return;
        }
        Write8(_cores[0], a, v);
    }
}
