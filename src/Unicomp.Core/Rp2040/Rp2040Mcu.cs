using System.Diagnostics;
using Unicomp.Core.Cosim;

namespace Unicomp.Core.Rp2040;

/// <summary>
/// Un RP2040 emulado en el propio proceso detrás de <see cref="IMcuEngine"/>, como el AVR de F9: el coordinador deja las entradas con su
/// sello y la pista analógica, lo suelta hasta <c>T_w</c> y lee lo que sacó. La corrida es síncrona (en <see cref="Await"/>, en el hilo
/// de la simulación) y sus llamadas de bus las atiende el mundo en el acto. El monitor serie ve el USB CDC como UART 0 y las UART0 y
/// UART1 del chip como 1 y 2. Con <see cref="Rp2040McuOptions.Debug"/> abre su gdbstub (<see cref="Rp2040GdbStub"/>). Con
/// <see cref="Rp2040McuOptions.PersistFlash"/>, la flash (el sistema de archivos de MicroPython) se guarda en su archivo al cerrar.
/// </summary>
public sealed class Rp2040Mcu : IMcuEngine, IRp2040Host
{
    private enum OutKind : byte { Pin, Pwm, Uart, Notice }

    private readonly record struct Out(ulong Ns, OutKind Kind, uint Raw, PwmDescriptor Pwm, uint Baud, uint Frame, string? Text);

    private readonly Rp2040Chip _chip;
    private readonly Rp2040McuOptions _options;
    private readonly List<Out> _outs = [];
    private ulong _targetNs, _reachedNs, _calledCount, _runs;
    private IMcuCallHandler? _calls;
    private int[] _track = [];
    private ulong _trackT0;
    private uint _trackDt;
    private int _trackCount;
    private UInt128 _oneWire, _spiCs;
    private readonly Rp2040GdbStub? _gdb;
    private bool _flashDirty, _held, _haltedRun;

    public Rp2040Mcu(string reference, Rp2040McuOptions options)
    {
        ArgumentException.ThrowIfNullOrEmpty(reference);
        ArgumentNullException.ThrowIfNull(options);
        Reference = reference;
        _options = options;
        _chip = new Rp2040Chip(this, options.FlashBytes);
        try
        {
            _chip.Load(File.ReadAllBytes(options.Image));
            _chip.Rom2.FlashWritten += () => _flashDirty = true;
            _chip.Gpio.PadChanged += PadChanged;
            if (options.PicoW)
            {
                // El LED de la placa va por WL_GPIO0 de la radio: sale al mundo como el número que lo nombra en la tarjeta.
                _chip.AddCyw43().GpioChanged += (n, level) =>
                {
                    if (n == 0) ((IRp2040Host)this).PinChanged(_chip.NowNs, PinState.Create(McuFamily.Rp2040WlGpio0, PinMode.GpioOutput, level));
                };
            }
            if (options.Debug)
            {
                _gdb = new Rp2040GdbStub(_chip, reference);
                _chip.Gpio.LevelChanged += _gdb.LevelChanged;
            }
            _chip.Reset();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException or ArgumentException or System.Net.Sockets.SocketException)
        {
            Fault = new McuFault(McuFaultKind.StartFailed, $"El micro {reference} no pudo arrancar", e.Message);
        }
    }

    public string Reference { get; }

    /// <summary>El chip (para las pruebas y el depurador).</summary>
    public Rp2040Chip Chip => _chip;

    /// <summary>El puerto TCP del gdbstub (0 si se abrió sin depurador).</summary>
    public int GdbPort => _gdb?.Port ?? 0;

    public uint GranularityNs => 1;

    public ulong ReachedNs => _reachedNs;

    public ulong DoneRuns => _runs;

    public McuFault? Fault { get; private set; }

    public McuCounters Counters => new(_chip.Instructions, _runs, _calledCount, _chip.Adc.Conversions, 0, 0);

    public ulong IdleVirtualNs => 0;

    public TimeSpan LastRunWall { get; private set; }

    public bool HasRoom(int records) => true;

    private void At(ulong ns, Action action)
    {
        ulong ps = ns * 1000;
        // El gdbstub escribe en la E/S desde su hilo: lo del mundo entra con el cerrojo del chip.
        lock (_chip.Sync)
        {
            if (ps <= _chip.NowPs) action();
            else _chip.Schedule(ps, _ => action());
        }
    }

    public bool PostPinLevel(ulong t, int gpio, bool level)
    {
        // Una línea de 1-Wire la lleva el micro con las llamadas (como en el AVR): lo que el MNA vio llega una corrida tarde.
        if (gpio < 128 && ((_oneWire >> gpio) & UInt128.One) != 0) return true;
        // Lo mismo el I²C por software sobre los pines de un I²C: su nivel lo lleva el decodificador.
        if (gpio < 32 && (_chip.Gpio.SoftI2cPins >> gpio & 1) != 0) return true;
        At(t, () => _chip.Gpio.Input(gpio, level));
        return true;
    }

    public bool PostEnLevel(ulong t, bool level)
    {
        At(t, () =>
        {
            if (level == !_held) return;
            _held = !level;
            _chip.Reset();
            if (_held) _chip.Core0.Off = _chip.Core1.Off = true;
        });
        return true;
    }

    public bool PostUartRx(ulong t, int uart, ReadOnlySpan<byte> bytes)
    {
        byte[] copy = bytes.ToArray();
        At(t, () =>
        {
            if (uart == 0) _chip.Usb.Send(copy);
            else if (uart is 1 or 2) _chip.Uarts[uart - 1].Receive(_chip.NowPs, copy);
        });
        return true;
    }

    public void WriteAnalog(ulong t0Ns, uint dtNs, int count, ReadOnlySpan<int> microvolts)
    {
        if (_track.Length < microvolts.Length) _track = new int[microvolts.Length];
        microvolts.CopyTo(_track);
        (_trackT0, _trackDt, _trackCount) = (t0Ns, dtNs, count);
    }

    public void Release(ulong targetNs, CosimLayout.WorldBits flags) => _targetNs = targetNs;

    public bool SupportsBusCalls => true;

    private II2cTarget? _i2cTarget;
    private ISpiTarget? _spiTarget;

    /// <summary>El I2C que el programa ponga en modo esclavo (el bus lo busca en cada transacción).</summary>
    public II2cTarget? I2cTarget => _i2cTarget ??= new SlaveI2c(_chip);

    /// <summary>El SPI que el programa ponga en modo esclavo.</summary>
    public ISpiTarget? SpiTarget => _spiTarget ??= new SlaveSpi(_chip);

    /// <summary>Los dos I2C del chip vistos como un esclavo: el direccionado, o el primero en modo esclavo.</summary>
    private sealed class SlaveI2c(Rp2040Chip chip) : II2cTarget
    {
        private RpI2c? Current => chip.I2cs.FirstOrDefault(i => i.Addressed) ?? chip.I2cs.FirstOrDefault(i => i.SlaveOn);

        public int SdaGpio => Current?.SdaGpio ?? -1;

        public int SclGpio => Current?.SclGpio ?? -1;

        public bool Answers(int address, bool read) => chip.I2cs.Any(i => i.Answers(address, read));

        public bool Address(int address, bool read) => chip.I2cs.FirstOrDefault(i => i.Answers(address, read))?.Address(address, read) ?? false;

        public bool Busy => chip.I2cs.Any(i => i.Busy);

        public int Write(byte value, bool force = false) => chip.I2cs.FirstOrDefault(i => i.Addressed)?.Write(value, force) ?? 1;

        public int Read(bool masterAck, bool force = false) => chip.I2cs.FirstOrDefault(i => i.Addressed)?.Read(masterAck, force) ?? 0xFF;

        public void StopCondition()
        {
            foreach (var i in chip.I2cs) i.StopCondition();
        }
    }

    /// <summary>Los dos SPI del chip vistos como un esclavo: el primero en modo esclavo.</summary>
    private sealed class SlaveSpi(Rp2040Chip chip) : ISpiTarget
    {
        private RpSpi? Current => chip.Spis.FirstOrDefault(s => s.SlaveOn);

        public int CsGpio => Current?.CsGpio ?? -1;

        public int SckGpio => Current?.SckGpio ?? -1;

        public int RxGpio => Current?.RxGpio ?? -1;

        public int TxGpio => Current?.TxGpio ?? -1;

        public IReadOnlyList<int> CsCandidates => [.. chip.Spis.SelectMany(s => s.CsCandidates)];

        public byte Exchange(byte fromMaster) => Current?.Exchange(fromMaster) ?? 0xFF;
    }

    public bool PostBusPins(ulong t, uint kind, ulong mask) => PostBusPinsWide(t, kind, mask);

    public bool PostBusPinsWide(ulong t, uint kind, UInt128 mask)
    {
        lock (_chip.Sync) return PostBusPinsLocked(kind, mask);
    }

    private bool PostBusPinsLocked(uint kind, UInt128 mask)
    {
        if (kind == CosimRecords.BusSpiCs) _spiCs = mask;
        else if (kind == CosimRecords.BusOneWire)
        {
            _oneWire = mask;
            // La línea suelta lee 1 (su pull-up) salvo cuando el dispositivo la baja.
            for (int g = 0; g < RpGpio.Pins; g++)
                if (((mask >> g) & UInt128.One) != 0) _chip.Gpio.Input(g, true);
        }
        return true;
    }

    public McuRunEnd? Await(IMcuCallHandler calls)
    {
        if (Fault is not null) return null;
        if (_gdb is { Halted: true })
        {
            _haltedRun = true;
            return null;
        }
        _haltedRun = false;
        _calls = calls;
        var clock = Stopwatch.StartNew();
        try
        {
            ulong target = _targetNs * 1000;
            bool ran = _gdb is { } gdb ? gdb.Run(target) : _chip.RunUntil(target);
            if (!ran)
            {
                _haltedRun = true;
                return null;
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Fault = new McuFault(McuFaultKind.Error, $"El micro {Reference} se paró por un error del emulador", $"{e.GetType().Name}: {e.Message}");
            return null;
        }
        finally
        {
            LastRunWall = clock.Elapsed;
            _calls = null;
        }
        _runs++;
        _reachedNs = Math.Max(_reachedNs, _targetNs);
        return new McuRunEnd(_reachedNs, false);
    }

    public bool ReadOutputs(IMcuOutputSink sink)
    {
        ArgumentNullException.ThrowIfNull(sink);
        Span<byte> one = stackalloc byte[1];
        Out[] outs;
        lock (_chip.Sync)
        {
            outs = [.. _outs];
            _outs.Clear();
        }
        foreach (var o in outs)
        {
            switch (o.Kind)
            {
                case OutKind.Pin: sink.OnPinState(o.Ns, new PinState(o.Raw)); break;
                case OutKind.Pwm: sink.OnPwm(o.Ns, o.Pwm); break;
                case OutKind.Uart:
                    one[0] = (byte)o.Raw;
                    sink.OnUartTx(o.Ns, (int)(o.Raw >> 8), o.Baud, o.Frame, one);
                    break;
                case OutKind.Notice: sink.OnNotice(o.Ns, 0, o.Text!); break;
            }
        }
        return true;
    }

    // ── Depurador ──────────────────────────────────────────────────────────────────────────────────────────────────────

    public bool SupportsDebug => _gdb is not null;

    public bool Halted => _haltedRun || (_gdb?.Halted ?? false);

    public ulong HaltedNs => _chip.NowNs;

    public bool PostDebugBreak(ulong t)
    {
        if (_gdb is null) return false;
        At(t, _gdb.Break);
        return true;
    }

    public bool PostPinBreaks(ulong t, ulong fall, ulong rise) => PostPinBreaksWide(t, fall, rise);

    public bool PostPinBreaksWide(ulong t, UInt128 fall, UInt128 rise)
    {
        if (_gdb is null) return false;
        At(t, () => _gdb.PinBreaks(fall, rise));
        return true;
    }

    // ── IRp2040Host ───────────────────────────────────────────────────────────────────────────────────────────────────

    void IRp2040Host.PinChanged(ulong ns, PinState state) => _outs.Add(new Out(ns, OutKind.Pin, state.Raw, default, 0, 0, null));

    void IRp2040Host.Pwm(ulong ns, PwmDescriptor pwm) => _outs.Add(new Out(ns, OutKind.Pwm, 0, pwm, 0, 0, null));

    void IRp2040Host.UartByte(ulong ns, int uart, uint baud, uint frameNs, byte value) => _outs.Add(new Out(ns, OutKind.Uart, (uint)(uart << 8 | value), default, baud, frameNs, null));

    void IRp2040Host.Notice(ulong ns, string text) => _outs.Add(new Out(ns, OutKind.Notice, 0, default, 0, 0, text));

    uint IRp2040Host.BusCall(ulong ns, uint kind, uint a, uint b)
    {
        _calledCount++;
        return _calls is { } c ? c.OnCall(ns, kind, a, b).Value : (kind == CosimRecords.CallI2c ? 1u : 0xFFu);
    }

    double IRp2040Host.Analog(int row, ulong ns)
    {
        double v = Track(row, ns);
        // GP29 de la Pico mide VSYS/3 por el divisor de la placa (no sale a ningún pin); en la Pico W solo con GP25 (WL_CS) alto, y
        // si no, lee el CLK de la radio, bajo: así distingue Arduino-Pico una placa de otra.
        if (row == 3 && double.IsNaN(v) && _options.Gp29Volts is double fixedV) return _options.PicoW && !_chip.Gpio.Level(Cyw43439.PinCs) ? 0 : fixedV;
        return v;
    }

    double IRp2040Host.TemperatureC => _options.TemperatureC;

    private double Track(int row, ulong ns)
    {
        if (_trackCount == 0 || row >= CosimLayout.AnalogPins) return double.NaN;
        double x = _trackDt == 0 ? 0 : ((double)ns - _trackT0) / _trackDt;
        int i = (int)Math.Clamp(Math.Floor(x), 0, _trackCount - 1), j = Math.Min(i + 1, _trackCount - 1);
        int a = _track[row * _trackCount + i], b = _track[row * _trackCount + j];
        if (a == int.MinValue || b == int.MinValue) return double.NaN;
        double f = Math.Clamp(x - i, 0, 1);
        return (a + (b - a) * f) * 1e-6;
    }

    // ── 1-Wire y CS de SPI por llamadas (layout 1.2) ───────────────────────────────────────────────────────────────

    private readonly Dictionary<int, ulong> _lowSince = [];

    private void PadChanged(int pin, bool oe, bool level)
    {
        if (pin < 128 && ((_spiCs >> pin) & UInt128.One) != 0 && oe)
            ((IRp2040Host)this).BusCall(_chip.NowNs, CosimRecords.CallSpi, 1u << 8 | (uint)pin << 16 | (level ? 0 : 1u << 24), 0);
        if (pin >= 128 || ((_oneWire >> pin) & UInt128.One) == 0) return;
        bool low = oe && !level;
        ulong now = _chip.NowNs;
        if (low && !_lowSince.ContainsKey(pin))
        {
            _lowSince[pin] = now;
            _chip.Gpio.Input(pin, false);
            uint r = ((IRp2040Host)this).BusCall(now, CosimRecords.CallOneWire, (uint)pin, 0);
            if ((r & 1) != 0) Hold(pin, now, r);
        }
        else if (!low && _lowSince.Remove(pin, out ulong since))
        {
            uint r = ((IRp2040Host)this).BusCall(now, CosimRecords.CallOneWire, (uint)pin | 1u << 8, (uint)Math.Min(now - since, uint.MaxValue));
            if ((r & 1) != 0) Hold(pin, now, r);
            // Sin respuesta, la línea sube por su pull-up en el acto, salvo que el dispositivo la tenga baja (el 0 de una lectura).
            else if (!_holdEnd.TryGetValue(pin, out ulong end) || end <= now) _chip.Gpio.Input(pin, true);
        }
    }

    private readonly Dictionary<int, ulong> _holdEnd = [];

    /// <summary>El dispositivo tira de la línea desde (bits 8–19) µs tras <paramref name="fromNs"/> durante (bits 20–31) µs.</summary>
    private void Hold(int pin, ulong fromNs, uint r)
    {
        ulong start = fromNs + ((r >> 8) & 0xFFF) * 1000, end = start + ((r >> 20) & 0xFFF) * 1000;
        _holdEnd[pin] = end;
        At(start, () => _chip.Gpio.Input(pin, false));
        At(end, () => _chip.Gpio.Input(pin, true));
    }

    private bool _disposed;

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _gdb?.Dispose();
        if (_flashDirty && _options.PersistFlash && Fault is null)
        {
            try
            {
                File.WriteAllBytes(_options.Image, _chip.Flash);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
        }
    }
}

/// <summary>Con qué se abre un RP2040: la imagen (UF2, ELF o la flash en binario) y si lleva el gdbstub.</summary>
public sealed record Rp2040McuOptions(string Image)
{
    public bool Debug { get; init; }

    /// <summary>Guardar la flash en <see cref="Image"/> al cerrar si el programa la escribió (debe ser el binario de la flash).</summary>
    public bool PersistFlash { get; init; }

    public int FlashBytes { get; init; } = 2 * 1024 * 1024;

    /// <summary>Lo que lee GP29 si no va a ningún pin (la Pico: VSYS/3 con 5 V del USB menos el diodo, unos 1,57 V).</summary>
    public double? Gp29Volts { get; init; } = (5.0 - 0.3) / 3;

    public double TemperatureC { get; init; } = 27;

    /// <summary>La placa es una Pico W: lleva el CYW43439 (<see cref="Rp2040Chip.Cyw43"/>) en GP23–GP25 y GP29.</summary>
    public bool PicoW { get; init; }
}
