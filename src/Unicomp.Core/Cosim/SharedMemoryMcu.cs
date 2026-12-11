// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Diagnostics;

namespace Unicomp.Core.Cosim;

/// <summary>
/// El lado del mundo del protocolo de la región (§2.4.6): escribe W2M y la pista analógica, suelta la corrida, espera la barrera
/// (breve y después evento, o activa con <c>SPIN</c>) sobre el evento del mundo y la salida del proceso, atiende las llamadas
/// síncronas y lee M2W validando todo. Un proceso muerto, un latido parado o datos inválidos dejan el micro en
/// <see cref="Fault"/> (y, en los dos últimos casos, el proceso se mata). La región ya trae la cabecera y el micro espera en la
/// barrera 0 (lo garantiza el <c>open</c> del módulo).
/// </summary>
public sealed class SharedMemoryMcu : IMcuEngine
{
    /// <summary>Vueltas de espera activa antes de dormir en el evento (§2.4.6, «La barrera»).</summary>
    public const int Spins = 2000;

    /// <summary>Sin latido en este plazo con la corrida suelta, el micro «no responde».</summary>
    public static readonly TimeSpan DefaultHungTimeout = TimeSpan.FromSeconds(5);

    private readonly CosimMemory _m;
    private readonly EventWaitHandle _microEvent;
    private readonly WaitHandle[] _waits;
    private readonly IMcuProcess _process;
    private readonly RingProducer _w2m;
    private readonly RingConsumer _m2w;
    private readonly TimeSpan _hungTimeout;
    private ulong _runSeq;
    private ulong _lastCall;
    private ulong _from, _target;
    private bool _callsLastRun;
    private bool _spin;
    private bool _unknownWarned;

    public SharedMemoryMcu(string reference, CosimMemory memory, EventWaitHandle microEvent, EventWaitHandle worldEvent, IMcuProcess process,
        uint granularityNs, TimeSpan? hungTimeout = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(reference);
        ArgumentNullException.ThrowIfNull(memory);
        ArgumentNullException.ThrowIfNull(microEvent);
        ArgumentNullException.ThrowIfNull(worldEvent);
        ArgumentNullException.ThrowIfNull(process);
        if (granularityNs == 0 || (granularityNs & (granularityNs - 1)) != 0) throw new ArgumentOutOfRangeException(nameof(granularityNs), granularityNs, "Debe ser 2^shift.");
        if (CosimLayout.ValidateHeader(memory.Bytes) is { } bad) throw new ArgumentException("Cabecera de la región: " + bad, nameof(memory));
        Reference = reference;
        (_m, _microEvent, _process, GranularityNs) = (memory, microEvent, process, granularityNs);
        _waits = [worldEvent, process.Exited];
        _hungTimeout = hungTimeout ?? DefaultHungTimeout;
        _w2m = CosimRings.W2mProducer(memory);
        _m2w = CosimRings.M2wConsumer(memory);
        _runSeq = memory.ReadU64(CosimLayout.World.RunSeq);
        _lastCall = memory.ReadU64(CosimLayout.CallBlock.RspSeq);
        ReachedNs = memory.ReadU64(CosimLayout.Micro.ReachedNs);
        DoneRuns = memory.ReadU64(CosimLayout.Micro.DoneSeq);
    }

    public string Reference { get; }

    public uint GranularityNs { get; }

    public ulong ReachedNs { get; private set; }

    public ulong DoneRuns { get; private set; }

    public McuFault? Fault { get; private set; }

    /// <summary>Lo publicado con la última corrida (se lee al pedirlo: son líneas de caché del otro lado).</summary>
    public McuCounters Counters => new(_m.ReadU64(CosimLayout.Stats.Instructions), _m.ReadU64(CosimLayout.Stats.Runs), _m.ReadU64(CosimLayout.Stats.Calls),
        _m.ReadU64(CosimLayout.Stats.AdcConversions), _m.ReadU64(CosimLayout.Stats.IdleVirtualNs), _m.ReadU64(CosimLayout.Stats.WaitWallNs));

    public TimeSpan LastRunWall { get; private set; }

    private long _beatAt;
    private System.Security.Cryptography.IncrementalHash? _trace;
    private string? _traceDone;

    /// <summary>
    /// Con true, cada registro que se lee de M2W (sello, tipo, <c>a</c> y carga) entra en <see cref="TraceHash"/>: el SHA-256 de la
    /// traza del micro, como <c>mundo-prueba --sha</c>, para las pruebas de determinismo. Se pone antes de la primera corrida.
    /// </summary>
    public bool TraceM2W
    {
        get => _trace is not null;
        set
        {
            if (value && _trace is null) _trace = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
        }
    }

    /// <summary>El SHA-256 (hex) de lo leído de M2W hasta ahora; null sin <see cref="TraceM2W"/>.</summary>
    public string? TraceHash => _trace is { } t ? Convert.ToHexString(t.GetCurrentHash()) : _traceDone;

    /// <summary>
    /// Cuánto lleva el micro sin latir con una corrida suelta (cero si no hay corrida en espera). Se lee desde cualquier hilo: la
    /// interfaz ofrece «Cerrarlo» antes de que venza el plazo de <see cref="McuFaultKind.Hung"/>.
    /// </summary>
    public TimeSpan Silence => Fault is null && Volatile.Read(ref _beatAt) is var at and not 0 ? Stopwatch.GetElapsedTime(at) : TimeSpan.Zero;

    public ulong IdleVirtualNs => _m.ReadU64(CosimLayout.Stats.IdleVirtualNs);

    /// <summary>Vueltas de espera activa antes de dormir (de fábrica <see cref="Spins"/>; 0 duerme enseguida, para medir el evento).</summary>
    public int SpinLimit { get; set; } = Spins;

    public bool HasRoom(int records) => Fault is null && _w2m.Free >= (ulong)(records * RingRecord.HeaderBytes + CosimLayout.RecordReserve);

    public bool PostPinLevel(ulong t, int gpio, bool level) => Fault is null && _w2m.TryWrite(t, RecordKind.PinLevel, CosimRecords.PinLevelA(gpio, level));

    public bool PostEnLevel(ulong t, bool level) => Fault is null && _w2m.TryWrite(t, RecordKind.EnLevel, level ? 1u : 0);

    /// <summary>El módulo dijo en <c>open</c> un layout 1.1 o más (registro <c>DEBUG</c> y <c>haltedNs</c>).</summary>
    public bool SupportsDebug { get; init; }

    public bool Halted { get; private set; }

    public ulong HaltedNs { get; private set; }

    public bool PostDebugBreak(ulong t) => SupportsDebug && Fault is null && _w2m.TryWrite(t, RecordKind.Debug, CosimRecords.DebugBreak);

    public bool PostPinBreaks(ulong t, ulong fall, ulong rise)
    {
        if (!SupportsDebug || Fault is not null) return false;
        Span<byte> masks = stackalloc byte[16];
        CosimRecords.WritePinMasks(masks, fall, rise);
        return _w2m.TryWrite(t, RecordKind.Debug, CosimRecords.DebugPinMasks, masks);
    }

    /// <summary>El módulo dijo en <c>open</c> un layout 1.2 o más (<c>BUS_PINS</c> y llamadas de SPI y de 1-Wire).</summary>
    public bool SupportsBusCalls { get; init; }

    public bool PostBusPins(ulong t, uint kind, ulong mask)
    {
        if (!SupportsBusCalls || Fault is not null) return false;
        Span<byte> payload = stackalloc byte[16];
        CosimRecords.WritePinMasks(payload, mask, 0);
        return _w2m.TryWrite(t, RecordKind.BusPins, kind, payload);
    }

    /// <summary>El módulo dijo en <c>open</c> un layout 1.3 o más (<c>NET_RX</c> y <c>NET_TX</c>).</summary>
    public bool SupportsNet { get; init; }

    public bool SupportsI2cStretch { get; init; }

    public bool PostNetRx(ulong t, int rssiDbm, ReadOnlySpan<byte> frame)
    {
        if (!SupportsNet || Fault is not null) return false;
        if (frame.Length is < CosimRecords.MinNetFrame or > CosimRecords.MaxNetFrame) throw new ArgumentOutOfRangeException(nameof(frame), frame.Length, "De 14 a 1518 bytes.");
        Span<byte> payload = stackalloc byte[CosimRecords.NetHeader + CosimRecords.MaxNetFrame];
        payload = payload[..(CosimRecords.NetHeader + frame.Length)];
        CosimRecords.WriteNetRx(payload, rssiDbm, frame);
        return _w2m.TryWrite(t, RecordKind.NetRx, 0, payload);
    }

    public bool HasNetRoom(int frameBytes) => Fault is null && _w2m.Fits(CosimRecords.NetHeader + frameBytes);

    public bool PostUartRx(ulong t, int uart, ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length is 0 or > CosimRecords.MaxUartRx) throw new ArgumentOutOfRangeException(nameof(bytes), bytes.Length, "De 1 a 4080 bytes.");
        return Fault is null && _w2m.TryWrite(t, RecordKind.UartRx, CosimRecords.UartA(uart, bytes.Length), bytes);
    }

    public void WriteAnalog(ulong t0Ns, uint dtNs, int count, ReadOnlySpan<int> microvolts)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 2);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(count, CosimLayout.AnalogMaxSamples);
        ArgumentOutOfRangeException.ThrowIfZero(dtNs);
        if (microvolts.Length != CosimLayout.AnalogPins * count) throw new ArgumentException("Se esperan 18 filas de count muestras.", nameof(microvolts));
        _m.WriteU64(CosimLayout.Analog.T0Ns, t0Ns);
        _m.WriteU32(CosimLayout.Analog.DtNs, dtNs);
        _m.WriteU32(CosimLayout.Analog.Count, (uint)count);
        for (int row = 0; row < CosimLayout.AnalogPins; row++)
            for (int i = 0; i < count; i++)
                _m.WriteI32(CosimLayout.Analog.Samples + 4 * (row * CosimLayout.AnalogMaxSamples + i), microvolts[row * count + i]);
    }

    public void Release(ulong targetNs, CosimLayout.WorldBits flags)
    {
        if (Fault is not null) return;
        if (targetNs <= ReachedNs || targetNs % GranularityNs != 0)
            throw new ArgumentOutOfRangeException(nameof(targetNs), targetNs, $"El objetivo debe pasar de {ReachedNs} y ser múltiplo de {GranularityNs}.");
        (_from, _target) = (ReachedNs, targetNs);
        _spin = (flags & CosimLayout.WorldBits.Spin) != 0;
        _w2m.Publish();
        _m.WriteU64(CosimLayout.World.TargetNs, targetNs);
        _m.WriteU32(CosimLayout.World.Flags, (uint)flags);
        _m.ExchangeU64(CosimLayout.World.RunSeq, ++_runSeq);
        if (_m.ReadU32(CosimLayout.Micro.MicroSleeping) != 0) _microEvent.Set();
    }

    public McuRunEnd? Await(IMcuCallHandler calls)
    {
        ArgumentNullException.ThrowIfNull(calls);
        if (Fault is not null) return null;
        long start = Stopwatch.GetTimestamp(), inCalls = 0;
        bool hadCalls = false, busy = _spin || _callsLastRun;
        ulong beat = _m.ReadU64(CosimLayout.Micro.Heartbeat);
        long beatAt = start;
        Volatile.Write(ref _beatAt, start);
        int spins = 0;
        while (true)
        {
            if (_m.ReadU64(CosimLayout.CallBlock.ReqSeq) is var req && req != _lastCall)
            {
                long callStart = Stopwatch.GetTimestamp();
                if (!Serve(calls, req)) return null;
                inCalls += Stopwatch.GetTimestamp() - callStart;
                hadCalls = true;
                spins = 0;
                // Mientras el mundo atiende la llamada, el micro espera sin latir: el plazo cuenta desde que se le contesta.
                Volatile.Write(ref _beatAt, beatAt = Stopwatch.GetTimestamp());
                continue;
            }
            ulong done = _m.ReadU64(CosimLayout.Micro.DoneSeq);
            if (done == _runSeq) break;
            if (done != DoneRuns) return Invalid($"doneSeq {done} con la corrida {_runSeq} suelta (la anterior, {DoneRuns})");
            if (SupportsDebug && _m.ReadU32(CosimLayout.Micro.State) == (uint)CosimLayout.MicroState.Debugger)
            {
                // Parado por el depurador: el mundo no avanza; la próxima llamada sigue esperando esta misma corrida.
                HaltedNs = _m.ReadU64(CosimLayout.Micro.HaltedNs);
                Halted = true;
                Volatile.Write(ref _beatAt, 0);
                WaitHandle.WaitAny(_waits, 10);
                if (!Watch(ref beat, ref beatAt)) return null;
                LastRunWall = TimeSpan.Zero;
                return null;
            }
            Halted = false;
            if (busy || spins++ < SpinLimit)
            {
                Thread.SpinWait(1);
                if ((spins & 1023) == 0 && !Watch(ref beat, ref beatAt)) return null;
                continue;
            }
            _m.ExchangeU32(CosimLayout.World.WorldSleeping, 1);
            if (_m.ReadU64(CosimLayout.CallBlock.ReqSeq) == _lastCall && _m.ReadU64(CosimLayout.Micro.DoneSeq) != _runSeq)
                WaitHandle.WaitAny(_waits, 100);
            _m.WriteU32(CosimLayout.World.WorldSleeping, 0);
            spins = 0;
            if (!Watch(ref beat, ref beatAt)) return null;
        }
        Volatile.Write(ref _beatAt, 0);
        _callsLastRun = hadCalls;
        LastRunWall = Stopwatch.GetElapsedTime(start) - Stopwatch.GetElapsedTime(0, inCalls);
        ulong reached = _m.ReadU64(CosimLayout.Micro.ReachedNs);
        bool cut = _m.ReadU32(CosimLayout.Micro.EndReason) == 1;
        if (cut ? reached < _from || reached >= _target : reached < _target || reached >= _target + GranularityNs)
            return Invalid($"terminó la corrida en {reached} ns con objetivo {_target} ({(cut ? "corte" : "normal")})");
        if (_m.ReadU32(CosimLayout.Micro.EndReason) > 1) return Invalid("endReason desconocido");
        ReachedNs = reached;
        DoneRuns = _runSeq;

        return new McuRunEnd(reached, cut);
    }

    /// <summary>Proceso vivo, sin error propio y con latido; si no, el fallo queda puesto.</summary>
    private bool Watch(ref ulong beat, ref long beatAt)
    {
        if (_process.Exited.WaitOne(0))
        {
            Fault = new McuFault(McuFaultKind.Closed, _process.ExitCode is int code ? $"El micro {Reference} se cerró (código {code})" : $"El micro {Reference} se cerró",
                Tail());
            return false;
        }
        var state = (CosimLayout.MicroState)_m.ReadU32(CosimLayout.Micro.State);
        if (state == CosimLayout.MicroState.Error)
        {
            uint code = _m.ReadU32(CosimLayout.Micro.ErrorCode);
            string cause = code switch
            {
                1 => "un registro de entrada malformado",
                2 => "la pista analógica no cubre la corrida",
                3 => "un objetivo inválido",
                _ => $"error {code}",
            };
            Fault = new McuFault(McuFaultKind.Error, $"El micro {Reference} se detuvo: rechazó {cause}", Tail());
            _process.Kill();
            return false;
        }
        ulong now = _m.ReadU64(CosimLayout.Micro.Heartbeat);
        if (now != beat)
        {
            (beat, beatAt) = (now, Stopwatch.GetTimestamp());
            Volatile.Write(ref _beatAt, beatAt);
            return true;
        }
        // Parado por el depurador (F3) no es un cuelgue: el mundo espera congelado.
        if (state == CosimLayout.MicroState.Debugger || Stopwatch.GetElapsedTime(beatAt) < _hungTimeout) return true;
        Fault = new McuFault(McuFaultKind.Hung, $"El micro {Reference} no responde", $"Sin latido en {_hungTimeout.TotalSeconds:0.#} s con la corrida suelta.");
        _process.Kill();
        return false;
    }

    private bool Serve(IMcuCallHandler calls, ulong seq)
    {
        if (seq != _lastCall + 1)
        {
            Invalid($"llamada {seq} tras la {_lastCall}");
            return false;
        }
        ulong t = _m.ReadU64(CosimLayout.CallBlock.ReqT);
        if (t < _from || t > _target)
        {
            Invalid($"llamada con sello {t} fuera de la corrida [{_from}, {_target}]");
            return false;
        }
        var (status, value) = calls.OnCall(t, _m.ReadU32(CosimLayout.CallBlock.ReqKind), _m.ReadU32(CosimLayout.CallBlock.ReqA), _m.ReadU32(CosimLayout.CallBlock.ReqB));
        _m.WriteU32(CosimLayout.CallBlock.RspStatus, status);
        _m.WriteU32(CosimLayout.CallBlock.RspValue, value);
        _m.ExchangeU64(CosimLayout.CallBlock.RspSeq, seq);
        _lastCall = seq;
        if (_m.ReadU32(CosimLayout.Micro.MicroSleeping) != 0) _microEvent.Set();
        return true;
    }

    public bool ReadOutputs(IMcuOutputSink sink)
    {
        ArgumentNullException.ThrowIfNull(sink);
        if (Fault is not null) return false;
        try
        {
            _m2w.Refresh();
            Span<byte> head = stackalloc byte[14];
            while (_m2w.TryRead(out var r, out var payload, _from, ReachedNs))
            {
                if (_trace is { } trace)
                {
                    System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(head, r.T);
                    System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(head[8..], (ushort)r.Kind);
                    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(head[10..], r.A);
                    trace.AppendData(head);
                    trace.AppendData(payload);
                }
                switch (r.Kind)
                {
                    case RecordKind.PinState:
                        var state = new PinState(r.A);
                        if (!state.IsValid) throw new CosimProtocolException($"PIN_STATE 0x{r.A:X8} con bits fuera de rango");
                        sink.OnPinState(r.T, state);
                        break;
                    case RecordKind.Pwm:
                        var pwm = CosimRecords.ReadPwm(r.A, payload);
                        if (!CosimLayout.Exists(pwm.Gpio)) throw new CosimProtocolException($"PWM en el GPIO {pwm.Gpio}");
                        sink.OnPwm(r.T, pwm);
                        break;
                    case RecordKind.UartTx:
                        var (uart, n) = CosimRecords.Uart(r.A);
                        if (uart > 2 || n is 0 or > CosimRecords.MaxUartTx || CosimRecords.UartTxHeader + n > payload.Length)
                            throw new CosimProtocolException($"UART_TX de {n} bytes en la UART {uart}");
                        sink.OnUartTx(r.T, uart, System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(payload),
                            System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(payload[4..]), payload.Slice(CosimRecords.UartTxHeader, n));
                        break;
                    case RecordKind.AdcConv:
                        int row = (int)(r.A & 0xFF);
                        if (row >= CosimLayout.AnalogPins || payload.Length < CosimRecords.AdcPayload) throw new CosimProtocolException($"ADC_CONV de la fila {row}");
                        sink.OnAdcConversion(r.T, row, (int)((r.A >> 8) & 3), (int)((r.A >> 16) & 0xFFF), System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(payload));
                        break;
                    case RecordKind.Reset:
                        if (r.A is 0 or > 4) throw new CosimProtocolException($"RESET con motivo {r.A}");
                        sink.OnReset(r.T, (int)r.A);
                        break;
                    case RecordKind.Notice:
                        sink.OnNotice(r.T, (int)r.A, CosimRecords.ReadNotice(payload));
                        break;
                    case RecordKind.NetTx:
                        sink.OnNetTx(r.T, CosimRecords.ReadNetFrame(payload));
                        break;
                    default:
                        if (!_unknownWarned) sink.OnUnknown(r.T, (ushort)r.Kind);
                        _unknownWarned = true;
                        break;
                }
            }
            _m2w.Commit();
            return true;
        }
        catch (CosimProtocolException e)
        {
            Invalid(e.Message);
            return false;
        }
    }

    private McuRunEnd? Invalid(string cause)
    {
        Fault ??= new McuFault(McuFaultKind.InvalidData, $"El micro {Reference} mandó datos inválidos", cause);
        _process.Kill();
        return null;
    }

    private string? Tail() => string.IsNullOrWhiteSpace(_process.ErrorTail) ? null : _process.ErrorTail.Trim();

    /// <summary>El proceso y la región los cierra quien los abrió (el cliente del módulo); aquí solo se deja de usar.</summary>
    public void Dispose()
    {
        Fault ??= new McuFault(McuFaultKind.Closed, $"El micro {Reference} se cerró");
        _traceDone = TraceHash;
        _trace?.Dispose();
        _trace = null;
    }
}
