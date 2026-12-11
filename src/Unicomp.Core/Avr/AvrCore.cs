// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

namespace Unicomp.Core.Avr;

/// <summary>
/// Un periférico del AVR con su próximo evento en ciclos de CPU (desbordes, comparaciones, fin de conversión, de trama…): la CPU
/// lo despierta en ese ciclo exacto. Entre eventos, lo que se lea se calcula al vuelo desde el ciclo actual.
/// </summary>
public abstract class AvrPeripheral(AvrCore core)
{
    protected AvrCore Core { get; } = core;

    /// <summary>El ciclo del próximo evento; <see cref="ulong.MaxValue"/> si ninguno.</summary>
    public ulong Next { get; protected set; } = ulong.MaxValue;

    /// <summary>Atiende lo que vence en <paramref name="cycle"/> (≤ ciclo actual) y deja <see cref="Next"/> en el siguiente.</summary>
    public abstract void OnEvent(ulong cycle);

    /// <summary>Cambió la configuración: <see cref="Next"/> puede ser otro.</summary>
    protected void Reschedule(ulong next)
    {
        Next = next;
        Core.Reschedule();
    }

    private ulong _frozenAt;

    /// <summary>
    /// El ciclo en el tiempo del periférico: parado, el de cuando paró. Lo que programe desde fuera mientras está parado (gdb escribiendo
    /// sus registros con el micro dormido) cuenta desde ahí, y al volver se corre como lo demás.
    /// </summary>
    protected ulong Now => Frozen ? _frozenAt : Core.Cycle;

    /// <summary>
    /// Su reloj está parado (el micro duerme en un modo que lo apaga, <see cref="AvrChip"/>): la CPU no lo atiende, pero su estado y su
    /// <see cref="Next"/> siguen como estaban (quien pregunte si está ocupado lo ve ocupado). Lo que pase mientras, cuenta en el tiempo
    /// del periférico, que no avanza.
    /// </summary>
    public bool Frozen { get; private set; }

    public void Freeze()
    {
        if (Frozen) return;
        BeforeFreeze();
        (Frozen, _frozenAt) = (true, Core.Cycle);
        Core.Reschedule();
    }

    /// <summary>El reloj vuelve: todo lo que tenía en ciclos (su próximo evento y lo de <see cref="Shift"/>) llega tan tarde como estuvo parado.</summary>
    public void Thaw()
    {
        if (!Frozen) return;
        ulong by = Core.Cycle - _frozenAt;
        Frozen = false;
        if (Next != ulong.MaxValue) Next += by;
        Shift(by);
        Core.Reschedule();
        Resumed();
    }

    /// <summary>
    /// Vuelve el reloj: lo escrito parado (gdb con el micro dormido) ya está en sus registros; aquí sale lo que va hacia fuera (la
    /// trama, la transacción de bus), con la hora de verdad.
    /// </summary>
    protected virtual void Resumed()
    {
    }

    /// <summary>Lo que hay que poner al día justo antes de parar (la cuenta de un temporizador).</summary>
    protected virtual void BeforeFreeze()
    {
    }

    /// <summary>Corre <paramref name="by"/> ciclos los instantes propios (fin de trama, ventana de EEMPE, fase del preescalador…).</summary>
    protected virtual void Shift(ulong by)
    {
    }
}

/// <summary>
/// La CPU AVR de 8 bits (núcleo AVRe+ de los megaAVR), exacta por ciclo según el manual del juego de instrucciones: registros,
/// SREG, pila y espacio de datos unificado (32 registros, 64 de E/S, 160 de E/S extendida y la SRAM). El programa se decodifica
/// una vez; el bucle ejecuta instrucciones hasta el ciclo pedido y despierta a los periféricos en el ciclo de su evento. Las
/// interrupciones entran entre instrucciones (4 ciclos, 5 con PC de 22 bits), con la de vector más bajo primero y una instrucción
/// tras SEI o RETI antes de la siguiente, como el chip.
/// </summary>
public sealed partial class AvrCore
{
    public const int IoStart = 0x20, ExtIoEnd = 0x100;
    private const int SregAddr = 0x5F, SplAddr = 0x5D, SphAddr = 0x5E;
    public const byte FlagC = 1, FlagZ = 2, FlagN = 4, FlagV = 8, FlagS = 16, FlagH = 32, FlagT = 64, FlagI = 128;

    private readonly Inst[] _code;
    private readonly Func<int, byte>?[] _reads;
    private readonly Action<int, byte>?[] _writes;
    private readonly bool[] _writeOne;
    private readonly List<AvrPeripheral> _peripherals = [];
    private readonly Action<int>?[] _ack;
    private readonly bool _pc22;
    private ulong _nextEvent = ulong.MaxValue;
    private ulong _irq;
    private bool _irqBlock;
    private bool[]? _breaks;

    // ioEnd: Fin de la E/S en el espacio de datos: 0x100 en el 328P, 0x200 en el 2560 (los puertos H–L y el Timer5 viven en 0x100–0x1FF).
    public AvrCore(int flashBytes, int dataBytes, int vectors, int eepromBytes, int ioEnd = ExtIoEnd)
    {
        IoEnd = ioEnd;
        _reads = new Func<int, byte>?[ioEnd];
        _writes = new Action<int, byte>?[ioEnd];
        _writeOne = new bool[ioEnd];
        Flash = new ushort[flashBytes / 2];
        _code = new Inst[Flash.Length];
        Data = new byte[dataBytes];
        Eeprom = new byte[eepromBytes];
        Array.Fill(Eeprom, (byte)0xFF);
        _ack = new Action<int>?[vectors];
        Vectors = vectors;
        _pc22 = Flash.Length > 0x10000;
        Sp = dataBytes - 1;
        Decode();
    }

    /// <summary>Fin de la zona de E/S del espacio de datos (lo de debajo pasa por los registros de los periféricos).</summary>
    public int IoEnd { get; }

    public AvrSpm? SelfProgramming { get; set; }

    private ulong _vectorUntil;
    private ulong _vectorBlockThrough;

    internal byte ReadMcuControl()
    {
        if (AwakeCycles >= _vectorUntil) Data[0x55] &= 0xFE;
        return Data[0x55];
    }

    internal void WriteMcuControl(byte value)
    {
        byte old = ReadMcuControl();
        int vectors = old & 2;
        if ((value & 1) != 0)
        {
            _vectorUntil = AwakeCycles + 4;
            vectors |= 1;
        }
        else if ((old & 1) != 0)
        {
            vectors = value & 2;
            _vectorUntil = 0;
            _vectorBlockThrough = _instructions + 1;
        }
        Data[0x55] = (byte)((value & 0xFC) | vectors);
        _attention = true;
    }

    /// <summary>Palabras del programa (la flash).</summary>
    public ushort[] Flash { get; }

    /// <summary>Espacio de datos: registros (0–31), E/S (32–255) y SRAM.</summary>
    public byte[] Data { get; }

    public byte[] Eeprom { get; }

    public int Vectors { get; }

    /// <summary>Contador de programa en palabras.</summary>
    public int Pc
    {
        get => _pc;
        set => _pc = value;
    }

    private int _pc;
    private ulong _cycle, _instructions;
    private byte _sreg;
    private bool _sleeping, _attention;

    public ulong Cycle
    {
        get => _cycle;
        set => _cycle = value;
    }

    public ulong Instructions => _instructions;

    public byte Sreg
    {
        get => _sreg;
        set
        {
            _sreg = value;
            _attention = true;
        }
    }

    public int Sp { get; set; }

    /// <summary>Dormido por SLEEP: no ejecuta hasta una interrupción.</summary>
    public bool Sleeping => _sleeping;

    /// <summary>La instrucción en <see cref="Pc"/> es un BREAK o un punto de parada: <see cref="Run"/> volvió sin ejecutarla.</summary>
    public bool AtBreak { get; private set; }

    /// <summary>Lo pidió el depurador (la interrupción de gdb): <see cref="Run"/> vuelve antes de la próxima instrucción.</summary>
    private volatile bool _stop;

    public bool StopRequested
    {
        get => _stop;
        set
        {
            _stop = value;
            _attention = true;
        }
    }

    /// <summary>Un código que no es una instrucción (o un salto fuera de la flash): la CPU sigue como NOP y lo cuenta.</summary>
    public int IllegalCount { get; private set; }

    /// <summary>Los vectores que despiertan del modo de reposo de ahora (SMCR.SM): en Power-down, solo INT, PCINT, TWI y WDT.</summary>
    public Func<ulong> WakeMask { get; set; } = () => ulong.MaxValue;

    /// <summary>SMCR.SE: SLEEP solo duerme con este bit (lo da el chip).</summary>
    public Func<bool> SleepEnabled { get; set; } = () => true;

    public void Attach(AvrPeripheral peripheral)
    {
        _peripherals.Add(peripheral);
        Reschedule();
    }

    /// <summary>Los periféricos unidos al bucle (el chip para sus relojes al dormir).</summary>
    public IReadOnlyList<AvrPeripheral> Peripherals => _peripherals;

    private readonly Dictionary<int, Func<byte>> _peeks = [];

    /// <summary>Cómo se ve un registro cuya lectura tiene efectos sin tenerlos (el depurador): SPSR, SPDR, UDRn.</summary>
    public void MapPeek(int address, Func<byte> peek) => _peeks[address] = peek;

    /// <summary>Un registro de E/S tal como está, sin los efectos de leerlo.</summary>
    public byte PeekIo(int a) => _peeks.TryGetValue(a, out var p) ? p() : a >= IoStart && a < IoEnd ? ReadIo(a) : Peek(a);

    /// <summary>Un registro de E/S (dirección del espacio de datos) con lectura o escritura propias.</summary>
    public void MapIo(int address, Func<int, byte>? read, Action<int, byte>? write, bool writeOneSemantics = false)
    {
        _reads[address] = read;
        _writes[address] = write;
        _writeOne[address] = writeOneSemantics;
    }

    /// <summary>Lo que se hace al entrar en el vector (borrar la bandera que lo pidió).</summary>
    public void OnAcknowledge(int vector, Action<int> ack) => _ack[vector] = ack;

    /// <summary>Pide o retira el vector <paramref name="vector"/> (bandera y su habilitación).</summary>
    public void SetIrq(int vector, bool on)
    {
        if (on)
        {
            _irq |= 1ul << vector;
            _attention = true;
        }
        else _irq &= ~(1ul << vector);
    }

    public bool IrqPending(int vector) => ((_irq >> vector) & 1) != 0;

    public void Reschedule()
    {
        ulong n = ulong.MaxValue;
        foreach (var p in _peripherals) if (p.Next < n && !p.Frozen) n = p.Next;
        if (n < _nextEvent) _attention = true;
        _nextEvent = n;
    }

    /// <summary>Carga el programa en la flash (desde la palabra 0) y lo decodifica.</summary>
    public void LoadProgram(ReadOnlySpan<byte> image)
    {
        if (image.Length > Flash.Length * 2) throw new ArgumentException($"El programa ocupa {image.Length} B y la flash tiene {Flash.Length * 2} B.", nameof(image));
        Array.Fill(Flash, (ushort)0xFFFF);
        for (int i = 0; i < image.Length; i += 2) Flash[i / 2] = (ushort)(image[i] | (i + 1 < image.Length ? image[i + 1] << 8 : 0xFF00));
        Decode();
    }

    /// <summary>Puntos de parada por palabra de la flash (null, ninguno): <see cref="Run"/> para antes de ejecutarlas.</summary>
    public void SetBreakpoint(int pc, bool on)
    {
        _breaks ??= new bool[Flash.Length];
        if ((uint)pc < (uint)_breaks.Length) _breaks[pc] = on;
        _attention = true;
    }

    public void ClearBreakpoints() => _breaks = null;

    /// <summary>El reinicio: registros de la CPU a cero y PC a 0 (los periféricos se reinician aparte).</summary>
    public void ResetCpu()
    {
        Array.Clear(Data, 0, IoStart);
        Pc = SelfProgramming?.ResetWord ?? 0;
        Sreg = 0;
        Sp = Data.Length - 1;
        _irq = 0;
        _vectorUntil = 0;
        _vectorBlockThrough = 0;
        if (_sleeping) _slept += _cycle - _sleptAt;
        _sleeping = false;
    }

    private ulong _sleptAt, _slept;

    /// <summary>Ciclos con la CPU despierta (clkCPU): dormida no cuentan. La ventana de 4 ciclos de EEMPE va en estos.</summary>
    public ulong AwakeCycles
    {
        get
        {
            // Robusto ante un Cycle rebobinado (Compare lo hace dentro de Events): nunca por debajo de cero.
            ulong at = _sleeping ? _sleptAt : _cycle;
            return at > _slept ? at - _slept : 0;
        }
    }

    /// <summary>Con RESET bajo la CPU no corre: el tiempo pasa sin contar como despierto.</summary>
    public void Hold(ulong until)
    {
        if (until <= _cycle) return;
        _slept += until - _cycle;
        _cycle = until;
    }

    /// <summary>Las interrupciones pendientes (un bit por vector).</summary>
    public ulong PendingIrqs => _irq;

    // ── Espacio de datos ──────────────────────────────────────────────────────────────────────────────────────────────────────

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    public byte Read(int a)
    {
        if (a < IoStart) return Data[a];
        if (a < IoEnd) return ReadIo(a);
        return a < Data.Length ? Data[a] : (byte)0;
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    public void Write(int a, byte v)
    {
        if (a < IoStart) Data[a] = v;
        else if (a < IoEnd) WriteIo(a, v);
        else if (a < Data.Length) Data[a] = v;
    }

    public byte ReadIo(int a) => a switch
    {
        SregAddr => Sreg,
        SplAddr => (byte)Sp,
        SphAddr => (byte)(Sp >> 8),
        _ => _reads[a] is { } r ? r(a) : Data[a],
    };

    public void WriteIo(int a, byte v)
    {
        switch (a)
        {
            case SregAddr: Sreg = v; break;
            case SplAddr: Sp = (Sp & 0xFF00) | v; break;
            case SphAddr: Sp = (Sp & 0xFF) | (v << 8); break;
            default:
                if (_writes[a] is { } w) w(a, v);
                else Data[a] = v;
                break;
        }
    }

    /// <summary>El dato en <see cref="Data"/> sin efectos (para el depurador y los periféricos).</summary>
    public byte Peek(int a) => a switch
    {
        SregAddr => Sreg,
        SplAddr => (byte)Sp,
        SphAddr => (byte)(Sp >> 8),
        _ => a < Data.Length ? Data[a] : (byte)0,
    };

    // ── Bucle ─────────────────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>Ejecuta hasta llegar a <paramref name="until"/> (lo pasa en lo que dure la última instrucción) o a un punto de parada.</summary>
    public void Run(ulong until)
    {
        AtBreak = false;
        while (_cycle < until)
        {
            if (_stop) return;
            if (SelfProgramming is { StallUntil: var stalled } && stalled > _cycle)
            {
                _cycle = Math.Min(until, Math.Min(stalled, _nextEvent));
                if (_cycle >= _nextEvent) Events();
                continue;
            }
            if (_sleeping)
            {
                // Lo que llegó entre corridas (una entrada con su ciclo ya pasado) despierta al empezar, no al final de esta.
                Wake();
                if (!_sleeping) continue;
                ulong wake = Math.Min(_nextEvent, until);
                if (wake > _cycle) _cycle = wake;
                if (_cycle >= _nextEvent) Events();
                Wake();
                continue;
            }
            // Una interrupción que llegó entre corridas (una entrada con su ciclo ya pasado) entra al empezar, no al final.
            if (CanInterrupt && !_irqBlock)
            {
                Interrupt();
                continue;
            }
            bool watch = _breaks is not null;
            if (watch && (uint)_pc < (uint)_breaks!.Length && _breaks[_pc])
            {
                AtBreak = true;
                return;
            }
            Slices++;
            Execute(Math.Min(until, _nextEvent), watch || _irqBlock || (_irq != 0 && (_sreg & FlagI) != 0));
            After();
        }
    }

    /// <summary>Una instrucción (y la interrupción que toque detrás): lo que hace «stepi» del depurador.</summary>
    public void Step()
    {
        while (SelfProgramming is { StallUntil: var stalled } && stalled > _cycle)
        {
            _cycle = Math.Min(stalled, _nextEvent);
            Events();
        }
        if (_sleeping)
        {
            _cycle++;
            if (_cycle >= _nextEvent) Events();
            Wake();
            return;
        }
        Execute(ulong.MaxValue, true);
        After();
    }

    /// <summary>
    /// Una interrupción habilitada y pendiente que el modo de reposo deja pasar despierta al micro; con I a 1 entra en su vector y con I a 0
    /// sigue tras SLEEP sin entrar (el patrón «cli(); if (…) sleep_cpu();» de la hoja, §10.1).
    /// </summary>
    private void Wake()
    {
        if ((_irq & WakeMask()) == 0) return;
        Awake();
        if (CanInterrupt) Interrupt();
    }

    private void After()
    {
        if (_cycle >= _nextEvent) Events();
        // Dormido (tras SLEEP) solo despierta lo que deja pasar el modo (tabla 9-1 del 328P, 11-1 del 2560): con «cli; …; sei; sleep» y
        // un flag ya levantado de otra fuente, el chip se queda dormido.
        if (_sleeping)
        {
            Wake();
            return;
        }
        // Tras SEI o RETI va una instrucción más antes de la primera interrupción.
        if (CanInterrupt && !_irqBlock) Interrupt();
    }

    public long EventRuns { get; private set; }

    public long Slices { get; private set; }

    private void Events()
    {
        EventRuns++;
        while (_nextEvent <= Cycle)
        {
            ulong at = _nextEvent;
            foreach (var p in _peripherals)
                if (p.Next <= at && !p.Frozen) p.OnEvent(p.Next);
            Reschedule();
            if (_nextEvent == at) break;
        }
    }

    /// <summary>Al dormir (true) y al despertar (false): el chip para los relojes que el modo de reposo apaga.</summary>
    public Action<bool>? SleepChanged { get; set; }

    private void Awake()
    {
        if (!_sleeping) return;
        _slept += _cycle - _sleptAt;
        _sleeping = false;
        SleepChanged?.Invoke(false);
    }

    private void Interrupt()
    {
        int v = System.Numerics.BitOperations.TrailingZeroCount(_irq);
        Awake();
        _ack[v]?.Invoke(v);
        PushPc(Pc);
        Sreg &= unchecked((byte)~FlagI);
        Pc = VectorBase + v * 2;
        _cycle += _pc22 ? 5u : 4u;
        if (_cycle >= _nextEvent) Events();
    }

    private int VectorBase => (Data[0x55] & 2) != 0 ? (SelfProgramming?.BootStart ?? 0) / 2 : 0;
    private bool CanInterrupt => _irq != 0 && (_sreg & FlagI) != 0 && AwakeCycles >= _vectorUntil && _instructions >= _vectorBlockThrough &&
        (SelfProgramming is null || SelfProgramming.StallUntil <= _cycle && SelfProgramming.AllowsInterrupt(_pc, VectorBase));

    // La pila: en la SRAM directa; en la zona de E/S, por sus registros (Push y Pop).
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private void PushPc(int pc)
    {
        Push((byte)pc);
        Push((byte)(pc >> 8));
        if (_pc22) Push((byte)(pc >> 16));
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private int PopPc()
    {
        int pc = _pc22 ? Pop() << 16 : 0;
        pc |= Pop() << 8;
        return pc | Pop();
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private void Push(byte v)
    {
        // El espacio de datos es uno: una pila en la zona de E/S escribe sus registros (un programa roto, pero el chip lo hace).
        if (Sp >= IoStart && Sp < IoEnd) WriteIo(Sp, v);
        else if ((uint)Sp < (uint)Data.Length) Data[Sp] = v;
        Sp = (Sp - 1) & 0xFFFF;
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private byte Pop()
    {
        Sp = (Sp + 1) & 0xFFFF;
        if (Sp >= IoStart && Sp < IoEnd) return ReadIo(Sp);
        return (uint)Sp < (uint)Data.Length ? Data[Sp] : (byte)0;
    }
}
