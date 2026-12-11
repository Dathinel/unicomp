// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Diagnostics;
using Unicomp.Core.Cosim;

namespace Unicomp.Core.Avr;

/// <summary>
/// Un AVR emulado en el propio proceso detrás de <see cref="IMcuEngine"/>, como el ESP32 de QEMU: el coordinador le deja las
/// entradas con su sello y la pista analógica, lo suelta hasta <c>T_w</c> y lee lo que sacó. La corrida es síncrona (corre en
/// <see cref="Await"/>, en el hilo de la simulación) y sus llamadas de bus las atiende el mundo en el acto. Tiempo: ns del micro =
/// ciclos·62,5 desde el arranque; granularidad de 1 ns. Con <see cref="AvrMcuOptions.Debug"/> abre su gdbstub
/// (<see cref="AvrGdbStub"/>) y el depurador lo para y lo sigue.
/// </summary>
public sealed class AvrMcu : IMcuEngine, IAvrHost
{
    private enum OutKind : byte { Pin, Pwm, Uart, Notice }

    private readonly record struct Out(ulong Cycle, OutKind Kind, uint Raw, PwmDescriptor Pwm, uint Baud, uint Frame, string? Text);

    private readonly AvrChip _chip;
    private readonly List<Out> _outs = [];
    private readonly SortedList<(ulong Cycle, long Seq), Action> _timed = [];
    private long _seq;
    private ulong _target;
    private IMcuCallHandler? _calls;
    private ulong _calledCount, _runs;
    private int[] _track = [];
    private ulong _trackT0;
    private uint _trackDt;
    private int _trackCount;
    private UInt128 _oneWire;
    private readonly AvrGdbStub? _gdb;
    private ulong _reachedNs;

    /// <summary>La fila de AVcc en la pista (8 en el 328P, 16 en el 2560).</summary>
    private int SupplyRow => _chip.SupplyRow;

    public AvrMcu(string reference, AvrMcuOptions options)
    {
        ArgumentException.ThrowIfNullOrEmpty(reference);
        ArgumentNullException.ThrowIfNull(options);
        Reference = reference;
        try
        {
            _chip = options.Chip switch
            {
                "atmega328p" => AvrChip.Atmega328P(this),
                "atmega2560" => AvrChip.Atmega2560(this),
                _ => throw new NotSupportedException($"El chip «{options.Chip}» no está emulado"),
            };
            _chip.LoadHex(File.ReadAllText(options.Hex));
            if (options.Debug)
            {
                _gdb = new AvrGdbStub(this, _chip.Core, _chip.SideEffectRegisters);
                _chip.Ports.LevelChanged += _gdb.LevelChanged;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException or ArgumentException or NotSupportedException
            or System.Net.Sockets.SocketException)
        {
            _chip ??= AvrChip.Atmega328P(this);
            Fault = new McuFault(McuFaultKind.StartFailed, $"El micro {reference} no pudo arrancar", e.Message);
        }
    }

    public string Reference { get; }

    /// <summary>El chip (para las pruebas y el depurador).</summary>
    public AvrChip Chip => _chip;

    /// <summary>El puerto TCP del gdbstub (0 si se abrió sin depurador).</summary>
    public int GdbPort => _gdb?.Port ?? 0;

    public uint GranularityNs => 1;

    public ulong ReachedNs => _reachedNs;

    public ulong DoneRuns => _runs;

    public McuFault? Fault { get; private set; }

    public McuCounters Counters => new(_chip.Core.Instructions, _runs, _calledCount, _chip.Adc.Conversions, 0, 0);

    public ulong IdleVirtualNs => 0;

    public TimeSpan LastRunWall { get; private set; }

    public bool HasRoom(int records) => true;

    private void At(ulong ns, Action action)
    {
        ulong cycle = AvrChip.NsToCycles(ns);
        if (cycle <= _chip.Core.Cycle) action();
        else _timed.Add((cycle, _seq++), action);
    }

    public bool PostPinLevel(ulong t, int gpio, bool level)
    {
        // Una línea de 1-Wire la hace el micro con las llamadas (como el módulo del ESP32): lo que el MNA vio de ella llega una corrida tarde
        // (el pulso del propio maestro, la subida por el pull-up) y caería en otra ranura; suelta lee 1 salvo cuando el dispositivo la baja.
        if (gpio < 128 && ((_oneWire >> gpio) & UInt128.One) != 0) return true;
        _chip.Ports.Input(AvrChip.NsToCycles(t), gpio, level);
        return true;
    }

    public bool PostEnLevel(ulong t, bool level)
    {
        At(t, () => _chip.SetResetPin(level));
        return true;
    }

    public bool PostResetLevel(ulong t, bool level, bool brownout)
    {
        At(t, () => _chip.SetResetPin(level, brownout));
        return true;
    }

    public bool PostUartRx(ulong t, int uart, ReadOnlySpan<byte> bytes)
    {
        if (uart >= 0 && uart < _chip.Usarts.Count) _chip.Usarts[uart].Receive(AvrChip.NsToCycles(t), bytes);
        return true;
    }

    public void WriteAnalog(ulong t0Ns, uint dtNs, int count, ReadOnlySpan<int> microvolts)
    {
        if (_track.Length < microvolts.Length) _track = new int[microvolts.Length];
        microvolts.CopyTo(_track);
        (_trackT0, _trackDt, _trackCount) = (t0Ns, dtNs, count);
    }

    public void Release(ulong targetNs, CosimLayout.WorldBits flags) => (_target, _targetNs) = (AvrChip.NsToCycles(targetNs), targetNs);

    private ulong _targetNs;

    public bool SupportsBusCalls => true;

    public II2cTarget? I2cTarget => _chip.Twi;

    public bool PostBusPins(ulong t, uint kind, ulong mask) => PostBusPinsWide(t, kind, mask);

    public bool PostBusPinsWide(ulong t, uint kind, UInt128 mask)
    {
        if (kind == CosimRecords.BusSpiCs) _chip.Spi.CsMask = mask;
        else if (kind == CosimRecords.BusOneWire) UseOneWire(mask);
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
            while (_chip.Core.Cycle < _target)
            {
                while (_timed.Count > 0 && _timed.Keys[0].Cycle <= _chip.Core.Cycle)
                {
                    var a = _timed.Values[0];
                    _timed.RemoveAt(0);
                    a();
                }
                ulong until = _timed.Count > 0 ? Math.Min(_target, _timed.Keys[0].Cycle) : _target;
                // Con RESET bajo la CPU no corre, con depurador o sin él.
                if (_gdb is { } gdb && !_chip.HeldInReset)
                {
                    if (!gdb.Run(until))
                    {
                        _haltedRun = true;
                        return null;
                    }
                }
                else _chip.Run(until);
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
        // El micro llega al primer ciclo en o tras el objetivo (hasta 62 ns más); se da el objetivo pedido, como QEMU con su icount.
        _reachedNs = Math.Max(_reachedNs, _targetNs);
        return new McuRunEnd(_reachedNs, false);
    }

    public bool ReadOutputs(IMcuOutputSink sink)
    {
        ArgumentNullException.ThrowIfNull(sink);
        Span<byte> one = stackalloc byte[1];
        foreach (var o in _outs)
        {
            ulong t = AvrChip.CyclesToNs(o.Cycle);
            switch (o.Kind)
            {
                case OutKind.Pin: sink.OnPinState(t, new PinState(o.Raw)); break;
                case OutKind.Pwm: sink.OnPwm(t, o.Pwm); break;
                case OutKind.Uart:
                    one[0] = (byte)o.Raw;
                    sink.OnUartTx(t, (int)(o.Raw >> 8), o.Baud, o.Frame, one);
                    break;
                case OutKind.Notice: sink.OnNotice(t, 0, o.Text!); break;
            }
        }
        _outs.Clear();
        return true;
    }

    // ── Depurador ──────────────────────────────────────────────────────────────────────────────────────────────────────────

    public bool SupportsDebug => _gdb is not null;

    // Parado en la última corrida: lo sigue siendo hasta la próxima Await, aunque gdb mande «c» antes de que el coordinador lo mire.
    public bool Halted => _haltedRun || (_gdb?.Halted ?? false);

    private bool _haltedRun;

    public ulong HaltedNs => AvrChip.CyclesToNs(_chip.Core.Cycle);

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

    // ── IAvrHost ─────────────────────────────────────────────────────────────────────────────────────────────────────────

    void IAvrHost.PinChanged(ulong cycle, PinState state)
    {
        _outs.Add(new Out(cycle, OutKind.Pin, state.Raw, default, 0, 0, null));
    }

    void IAvrHost.Pwm(ulong cycle, PwmDescriptor pwm) => _outs.Add(new Out(cycle, OutKind.Pwm, 0, pwm, 0, 0, null));

    void IAvrHost.UartByte(ulong cycle, int uart, uint baud, uint frameNs, byte value) => _outs.Add(new Out(cycle, OutKind.Uart, (uint)(uart << 8 | value), default, baud, frameNs, null));

    void IAvrHost.Notice(ulong cycle, string text) => _outs.Add(new Out(cycle, OutKind.Notice, 0, default, 0, 0, text));

    uint IAvrHost.BusCall(ulong cycle, uint kind, uint a, uint b)
    {
        _calledCount++;
        return _calls is { } c ? c.OnCall(AvrChip.CyclesToNs(cycle), kind, a, b).Value : (kind == CosimRecords.CallI2c ? 1u : 0xFFu);
    }

    /// <summary>La tensión del canal en ese ciclo, interpolada en la pista de la corrida (filas 0–7 = canales del ADC, 8 = AVcc).</summary>
    double IAvrHost.Analog(int channel, ulong cycle) => Track(channel, cycle);

    double IAvrHost.Vcc => _trackCount == 0 ? 5.0 : Track(SupplyRow, _chip.Core.Cycle) is var v && double.IsFinite(v) ? v : 5.0;

    private double Track(int row, ulong cycle)
    {
        if (_trackCount == 0 || row >= CosimLayout.AnalogPins) return double.NaN;
        double ns = AvrChip.CyclesToNs(cycle), x = _trackDt == 0 ? 0 : (ns - _trackT0) / _trackDt;
        int i = (int)Math.Clamp(Math.Floor(x), 0, _trackCount - 1), j = Math.Min(i + 1, _trackCount - 1);
        int a = _track[row * _trackCount + i], b = _track[row * _trackCount + j];
        if (a == int.MinValue || b == int.MinValue) return double.NaN;
        double f = Math.Clamp(x - i, 0, 1);
        return (a + (b - a) * f) * 1e-6;
    }

    // ── 1-Wire por llamadas (layout 1.2) ────────────────────────────────────────────────────────────────────────────────

    private readonly Dictionary<int, ulong> _lowSince = [];
    private readonly Dictionary<int, ulong> _oneWireHold = [];
    private bool _oneWireHooked;

    /// <summary>
    /// Las líneas de 1-Wire se atienden por llamadas, como en el ESP32: al bajar el maestro la línea (salida a 0) va el evento 0 y al
    /// soltarla el 1 con lo que estuvo baja; si el dispositivo contesta tirando de la línea, el pin se lee bajo en su ventana.
    /// </summary>
    private void UseOneWire(UInt128 mask)
    {
        // Suelta, la línea lee 1 (el pull-up del bus, como en el módulo del ESP32) desde ya, no desde la primera transacción.
        for (int g = 0; g < 128; g++)
            if (((mask >> g) & UInt128.One) != 0 && ((_oneWire >> g) & UInt128.One) == 0 && !_chip.Ports.IsOutput(g)) _chip.Ports.Input(_chip.Core.Cycle, g, true);
        _oneWire = mask;
        if (_oneWireHooked) return;
        _oneWireHooked = true;
        _chip.Ports.OutputChanged += (cycle, gpio, level) =>
        {
            if (gpio >= 128 || ((_oneWire >> gpio) & UInt128.One) == 0 || !_chip.Ports.IsOutput(gpio)) return;
            // La OneWire de AVR acaba la ranura de escritura llevando la salida a 1 (DIRECT_WRITE_HIGH), sin pasar a entrada: también suelta.
            if (level)
            {
                Release(cycle, gpio);
                return;
            }
            _lowSince[gpio] = cycle;
            uint r = Call1W(cycle, gpio, 0, 0);
            if ((r & 1) != 0) Hold(gpio, cycle, r);
        };
        _chip.Ports.Released += Release;
    }

    private void Release(ulong cycle, int gpio)
    {
        if (gpio >= 128 || ((_oneWire >> gpio) & UInt128.One) == 0) return;
        uint r = 0;
        // Sin una bajada del maestro antes (el pin era salida al pasar a 1-Wire) no hay ranura: solo suelta la línea.
        if (_lowSince.Remove(gpio, out ulong since))
        {
            ulong lowNs = AvrChip.CyclesToNs(cycle) - AvrChip.CyclesToNs(since);
            r = Call1W(cycle, gpio, 1, (uint)Math.Min(lowNs, uint.MaxValue));
        }
        if ((r & 1) != 0) Hold(gpio, cycle, r);
        // Sin respuesta, la línea sube por su pull-up en el acto (el mundo lo diría una corrida tarde).
        else if (!_oneWireHold.TryGetValue(gpio, out ulong end) || end <= cycle) _chip.Ports.Input(cycle, gpio, true);
    }

    /// <summary>El dispositivo tira de la línea desde (bits 8–19) µs tras <paramref name="from"/> durante (bits 20–31) µs.</summary>
    private void Hold(int gpio, ulong from, uint r)
    {
        ulong start = from + ((r >> 8) & 0xFFF) * 16, end = start + ((r >> 20) & 0xFFF) * 16;
        if (end <= _chip.Core.Cycle) return;
        _oneWireHold[gpio] = end;
        _chip.Ports.Input(Math.Max(start, _chip.Core.Cycle), gpio, false);
        _chip.Ports.Input(end, gpio, true);
    }

    private uint Call1W(ulong cycle, int gpio, int ev, uint b) => ((IAvrHost)this).BusCall(cycle, CosimRecords.CallOneWire, (uint)gpio | (uint)ev << 8, b);

    public void Dispose() => _gdb?.Dispose();
}

/// <summary>Con qué se abre un AVR: el HEX compilado, el chip («atmega328p») y si lleva el gdbstub.</summary>
public sealed record AvrMcuOptions(string Hex)
{
    public string Chip { get; init; } = "atmega328p";

    public bool Debug { get; init; }
}
