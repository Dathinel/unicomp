// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Buffers.Binary;
using System.Text;

namespace Unicomp.Core.Cosim;

/// <summary>
/// El firmware de un <see cref="FakeMicro"/>: código C# que reacciona a las entradas con sello y agenda sus propios tiempos con
/// <see cref="FakeMicro.At"/>. Todo corre en el hilo del micro, en tiempo virtual y en un orden fijo: dos corridas con las mismas
/// entradas dan la misma traza.
/// </summary>
public abstract class FakeFirmware
{
    /// <summary>Al arrancar (y tras cada reinicio por EN).</summary>
    public virtual void Start(FakeMicro mcu) { }

    /// <summary>Cambió el nivel que ve la entrada del pin (la «interrupción»): <see cref="FakeMicro.Now"/> es el sello del flanco.</summary>
    public virtual void OnPinLevel(FakeMicro mcu, int gpio, bool level) { }

    public virtual void OnUartRx(FakeMicro mcu, int uart, byte value) { }

    /// <summary>El firmware duerme entre eventos (<c>delay</c> en <c>loop</c>): cuenta como tiempo ocioso en <c>idleVirtualNs</c>.</summary>
    public virtual bool Sleeps => true;
}

/// <summary>
/// Micro falso en proceso que implementa el lado del módulo del protocolo de la región (§2.4.6) sobre la misma memoria, con su
/// propio hilo (el de la «vCPU»): barrera breve y evento o activa con <c>SPIN</c>, lectura y validación de W2M, pista analógica
/// interpolada, llamadas síncronas, PIN_STATE con su sello, corte anticipado si M2W se llena y latido cada 100 ms. Sirve para
/// las pruebas de la frontera sin QEMU (§2.4.6, «Reparto de las pruebas de conformidad») y para el módulo falso de la App.
/// </summary>
public sealed class FakeMicro : IMcuProcess, IDisposable
{
    private readonly CosimMemory _m;
    private readonly EventWaitHandle _microEvent, _worldEvent;
    private readonly FakeFirmware _firmware;
    private readonly RingConsumer _w2m;
    private readonly RingProducer _m2w;
    private readonly ManualResetEvent _exited = new(false);
    private readonly PinState[] _pins = new PinState[CosimLayout.Gpios];
    private readonly bool[] _inputs = new bool[CosimLayout.Gpios];
    private readonly PriorityQueue<(ulong Seq, Action<FakeMicro> Action), (ulong T, ulong Seq)> _timers = new();
    private readonly List<(ulong T, RecordKind Kind, uint A, byte[]? Payload)> _pending = [];
    private readonly HashSet<int> _floatingWarned = [];
    private Thread? _thread;
    private Timer? _heartbeat;
    private volatile bool _close, _killed, _hang;
    private ulong _timerSeq, _reached, _target, _callSeq;
    private ulong _instructions, _runs, _calls, _adc, _idle, _waitWall, _fullEnds, _unknown;
    private bool _spin, _traceAdc;
    private int? _exitCode;

    public FakeMicro(CosimMemory memory, EventWaitHandle microEvent, EventWaitHandle worldEvent, FakeFirmware firmware, uint granularityNs = 4)
    {
        ArgumentNullException.ThrowIfNull(memory);
        ArgumentNullException.ThrowIfNull(microEvent);
        ArgumentNullException.ThrowIfNull(worldEvent);
        ArgumentNullException.ThrowIfNull(firmware);
        (_m, _microEvent, _worldEvent, _firmware, GranularityNs) = (memory, microEvent, worldEvent, firmware, granularityNs);
        _w2m = CosimRings.W2mConsumer(memory);
        _m2w = CosimRings.M2wProducer(memory);
        for (int g = 0; g < CosimLayout.Gpios; g++) _pins[g] = PinState.Reset(g);
    }

    public uint GranularityNs { get; }

    /// <summary>Vueltas de espera activa antes de dormir en el evento (0 duerme enseguida, para medir el evento).</summary>
    public int SpinLimit { get; set; } = SharedMemoryMcu.Spins;

    /// <summary>Instante virtual del micro (ns).</summary>
    public ulong Now { get; private set; }

    public WaitHandle Exited => _exited;

    public int? ExitCode => _exitCode;

    public string ErrorTail { get; private set; } = "";

    /// <summary>Valida la cabecera y deja el micro en la barrera 0, como el <c>open</c> del módulo; después corre en su hilo.</summary>
    public void Start()
    {
        if (CosimLayout.ValidateHeader(_m.Bytes) is { } bad) throw new InvalidOperationException("layout-incompatible: " + bad);
        _m.WriteU64(CosimLayout.Micro.ReachedNs, 0);
        _m.WriteU32(CosimLayout.Micro.State, (uint)CosimLayout.MicroState.AtBarrier);
        _m.ExchangeU64(CosimLayout.Micro.DoneSeq, 0);
        _heartbeat = new Timer(_ => { if (!_hang) _m.WriteU64(CosimLayout.Micro.Heartbeat, _m.ReadU64(CosimLayout.Micro.Heartbeat) + 1); }, null, 100, 100);
        _thread = new Thread(Run) { IsBackground = true, Name = "Micro falso" };
        _thread.Start();
    }

    /// <summary>Se queda colgado sin latido (para probar «no responde»).</summary>
    public void Hang() => _hang = true;

    /// <summary>Cierre pedido (<c>shutdown</c>): sale con 0 en la barrera.</summary>
    public void Close()
    {
        _close = true;
        _m.WriteU32(CosimLayout.Micro.State, (uint)CosimLayout.MicroState.Closing);
        _microEvent.Set();
    }

    /// <summary>Como matar el proceso: el hilo termina sin publicar nada más y la salida se ve con el código −1.</summary>
    public void Kill()
    {
        _killed = true;
        _microEvent.Set();
        if (_thread is null || !_thread.IsAlive) Exit(-1);
    }

    public void Dispose()
    {
        if (!_exited.WaitOne(0)) Kill();
        _thread?.Join(2000);
        _heartbeat?.Dispose();
        _exited.Dispose();
        _resume.Dispose();
    }

    // ---------------------------------------------------------------- API del firmware

    /// <summary>Agenda <paramref name="action"/> en el instante <paramref name="t"/> (ns del micro, redondeado a la granularidad).</summary>
    public void At(ulong t, Action<FakeMicro> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        t = Math.Max(Align(t), Now);
        _timers.Enqueue((++_timerSeq, action), (t, _timerSeq));
    }

    public void After(ulong ns, Action<FakeMicro> action) => At(Now + ns, action);

    /// <summary>Cambia el estado eléctrico de un pin; si cambia algo, sale un PIN_STATE con el sello de ahora.</summary>
    public void SetPin(PinState state)
    {
        if (_pins[state.Gpio] == state) return;
        var before = _pins[state.Gpio];
        _pins[state.Gpio] = state;
        Emit(Now, RecordKind.PinState, state.Raw);
        static bool Drives(PinState s) => s.Mode is PinMode.GpioOutput or PinMode.PeripheralOutput;
        if (Drives(before) && Drives(state) && before.Level != state.Level) PinBreak(state.Gpio, state.Level);
    }

    public PinState Pin(int gpio) => _pins[gpio];

    /// <summary>Lo que lee <c>digitalRead</c>: el propio nivel si el pin es salida, el de la entrada si no.</summary>
    public bool DigitalRead(int gpio) => _pins[gpio].Mode is PinMode.GpioOutput or PinMode.PeripheralOutput ? _pins[gpio].Level : _inputs[gpio];

    /// <summary>La tensión del pin (mV) interpolada en la pista analógica en este instante; NaN si está al aire o no es del ADC.</summary>
    public double ReadMillivolts(int gpio)
    {
        int row = CosimLayout.AnalogRow(gpio);
        if (row < 0) return double.NaN;
        ulong t0 = _m.ReadU64(CosimLayout.Analog.T0Ns);
        uint dt = _m.ReadU32(CosimLayout.Analog.DtNs), count = _m.ReadU32(CosimLayout.Analog.Count);
        double x = (double)(Now - t0) / dt;
        int i = Math.Min((int)Math.Floor(x), (int)count - 2);
        double f = x - i;
        int a = Sample(row, i), b = Sample(row, i + 1);
        _adc++;
        if (a == int.MinValue || b == int.MinValue)
        {
            if (_floatingWarned.Add(gpio)) Notice(1, $"ADC en G{gpio} al aire");
            return double.NaN;
        }
        double uv = a + f * (b - a);
        if (_traceAdc) Emit(Now, RecordKind.AdcConv, CosimRecords.AdcA(row, 3, (int)Math.Clamp(uv / 1e6 / 3.3 * 4095, 0, 4095)), AdcPayload((int)uv));
        return uv / 1000;
    }

    /// <summary>Un evento de I²C como lo entrega lcgamboa (§2.4.6, «Llamadas síncronas»): espera la respuesta del mundo.</summary>
    public uint I2c(int bus, int address, int qemuEvent, int data = 0) =>
        Call(1, (uint)bus | (uint)address << 8 | (uint)qemuEvent << 16, (uint)data);

    public uint Call(uint kind, uint a, uint b)
    {
        _calls++;
        ulong n = ++_callSeq;
        _m.WriteU64(CosimLayout.CallBlock.ReqT, Now);
        _m.WriteU32(CosimLayout.CallBlock.ReqKind, kind);
        _m.WriteU32(CosimLayout.CallBlock.ReqA, a);
        _m.WriteU32(CosimLayout.CallBlock.ReqB, b);
        _m.ExchangeU64(CosimLayout.CallBlock.ReqSeq, n);
        if (_m.ReadU32(CosimLayout.World.WorldSleeping) != 0) _worldEvent.Set();
        WaitUntil(() => _m.ReadU64(CosimLayout.CallBlock.RspSeq) == n);
        return _m.ReadU32(CosimLayout.CallBlock.RspValue);
    }

    /// <summary>Escribe por la UART (a 115 200 baudios), como <c>Serial.print</c>.</summary>
    public void Print(string text, int uart = 0, uint baud = 115200)
    {
        ArgumentNullException.ThrowIfNull(text);
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        uint frame = CosimRecords.FrameNs(baud);
        for (int start = 0; start < bytes.Length; start += CosimRecords.MaxUartTx)
        {
            int n = Math.Min(CosimRecords.MaxUartTx, bytes.Length - start);
            var payload = new byte[CosimRecords.UartTxHeader + n];
            CosimRecords.WriteUartTxHeader(payload, baud, frame);
            bytes.AsSpan(start, n).CopyTo(payload.AsSpan(CosimRecords.UartTxHeader));
            Emit(Now + (ulong)start * frame, RecordKind.UartTx, CosimRecords.UartA(uart, n), payload);
        }
    }

    public void Pwm(in PwmDescriptor d)
    {
        var payload = new byte[CosimRecords.PwmPayload];
        CosimRecords.WritePwm(payload, d);
        Emit(Now, RecordKind.Pwm, CosimRecords.PwmA(d.Gpio, d.Channel, d.LowSpeed), payload);
    }

    public void Notice(int code, string text)
    {
        var payload = new byte[CosimRecords.MaxNoticeBytes];
        CosimRecords.WriteNotice(payload, text, out int n);
        Emit(Now, RecordKind.Notice, (uint)code, payload.AsSpan(0, n).ToArray());
    }

    /// <summary>Un registro de un tipo que el mundo no conoce (para la prueba de «se salta y se cuenta»).</summary>
    public void EmitRaw(ushort kind, uint a, byte[]? payload = null) => Emit(Now, (RecordKind)kind, a, payload);

    // ---------------------------------------------------------------- la «vCPU»

    private ulong Align(ulong t) => (t + GranularityNs - 1) / GranularityNs * GranularityNs;

    private int Sample(int row, int i) => _m.ReadI32(CosimLayout.Analog.Samples + 4 * (row * CosimLayout.AnalogMaxSamples + i));

    private static byte[] AdcPayload(int uv)
    {
        var p = new byte[CosimRecords.AdcPayload];
        BinaryPrimitives.WriteInt32LittleEndian(p, uv);
        return p;
    }

    private void Emit(ulong t, RecordKind kind, uint a, byte[]? payload = null) => _pending.Add((t, kind, a, payload));

    private void Run()
    {
        int code = 0;
        try
        {
            ulong k = 0;
            bool started = false;
            while (true)
            {
                ulong next = k + 1;
                WaitUntil(() => _m.ReadU64(CosimLayout.World.RunSeq) == next || _close);
                if (_close || _killed) break;
                if (_hang)
                {
                    while (!_killed) Thread.Sleep(10);
                    break;
                }
                _m.WriteU32(CosimLayout.Micro.State, (uint)CosimLayout.MicroState.Running);
                if (!BeginRun(k == 0)) { code = 3; break; }
                if (!started)
                {
                    // Los niveles con t = 0 son el arranque: el firmware ya los ve en su primera instrucción.
                    while (_inputIndex < _inputQueue.Count && _inputQueue[_inputIndex].T == 0) Apply(_inputQueue[_inputIndex++]);
                    started = true;
                    _firmware.Start(this);
                }
                bool cut = Advance();
                Finish(next, cut);
                k = next;
            }
        }
        catch (ThreadInterruptedException)
        {
            code = -1;
        }
        Exit(_killed ? -1 : code);
    }

    private void Exit(int code)
    {
        if (_exited.WaitOne(0)) return;
        _exitCode = code;
        _exited.Set();
    }

    /// <summary>Lee el objetivo, las entradas y la pista; false (con <c>state</c> = 5) si algo no vale.</summary>
    private bool BeginRun(bool first)
    {
        _target = _m.ReadU64(CosimLayout.World.TargetNs);
        var flags = (CosimLayout.WorldBits)_m.ReadU32(CosimLayout.World.Flags);
        (_spin, _traceAdc) = ((flags & CosimLayout.WorldBits.Spin) != 0, (flags & CosimLayout.WorldBits.TraceAdc) != 0);
        if (_target <= _reached || _target % GranularityNs != 0) return Fail(3, $"objetivo {_target} con el micro en {_reached}");
        // Tras un corte, las entradas que quedaron por aplicar siguen para la corrida de resto.
        _inputQueue.RemoveRange(0, _inputIndex);
        _inputIndex = 0;
        var initial = new HashSet<int>();
        try
        {
            _w2m.Refresh();
            while (_w2m.TryRead(out var r, out var payload, _reached, _target - 1))
            {
                switch (r.Kind)
                {
                    case RecordKind.PinLevel:
                        var (gpio, _) = CosimRecords.PinLevel(r.A);
                        if (!CosimLayout.Exists(gpio) || (r.A & ~0x1FFu) != 0) throw new CosimProtocolException($"PIN_LEVEL del GPIO {gpio}");
                        if (r.T == 0) initial.Add(gpio);
                        _inputQueue.Add((r.T, r.Kind, r.A, null));
                        break;
                    case RecordKind.UartRx:
                        var (uart, n) = CosimRecords.Uart(r.A);
                        if (uart > 2 || n is 0 or > CosimRecords.MaxUartRx || n > payload.Length) throw new CosimProtocolException($"UART_RX de {n} bytes");
                        _inputQueue.Add((r.T, r.Kind, r.A, payload[..n].ToArray()));
                        break;
                    case RecordKind.EnLevel:
                        if (r.A > 1) throw new CosimProtocolException("EN_LEVEL fuera de rango");
                        _inputQueue.Add((r.T, r.Kind, r.A, null));
                        break;
                    case RecordKind.Debug:
                        if (r.A is not (CosimRecords.DebugBreak or CosimRecords.DebugPinMasks) || (r.A == CosimRecords.DebugPinMasks && payload.Length < 16))
                            throw new CosimProtocolException("DEBUG incoherente");
                        _inputQueue.Add((r.T, r.Kind, r.A, r.A == CosimRecords.DebugPinMasks ? payload[..16].ToArray() : null));
                        break;
                    default:
                        _unknown++;
                        break;
                }
            }
            _w2m.Commit();
        }
        catch (CosimProtocolException e)
        {
            return Fail(1, e.Message);
        }
        if (first)
            for (int g = 0; g < CosimLayout.Gpios; g++)
                if (CosimLayout.Exists(g) && !initial.Contains(g)) return Fail(1, $"la corrida 1 no trae el nivel inicial de G{g}");
        ulong t0 = _m.ReadU64(CosimLayout.Analog.T0Ns);
        uint dt = _m.ReadU32(CosimLayout.Analog.DtNs), count = _m.ReadU32(CosimLayout.Analog.Count);
        if (dt == 0 || count < 2 || count > CosimLayout.AnalogMaxSamples || t0 > _reached || t0 + (count - 1) * (ulong)dt < _target)
            return Fail(2, $"pista analógica [{t0}, +{count}×{dt}] para la corrida [{_reached}, {_target}]");
        return true;
    }

    private readonly List<(ulong T, RecordKind Kind, uint A, byte[]? Payload)> _inputQueue = [];
    private int _inputIndex;

    private bool Fail(uint code, string cause)
    {
        ErrorTail = cause;
        _m.WriteU32(CosimLayout.Micro.ErrorCode, code);
        _m.WriteU32(CosimLayout.Micro.State, (uint)CosimLayout.MicroState.Error);
        if (_m.ReadU32(CosimLayout.World.WorldSleeping) != 0) _worldEvent.Set();
        return false;
    }

    /// <summary>Procesa entradas y tiempos del firmware hasta el objetivo; true si cortó antes por M2W lleno.</summary>
    private bool Advance()
    {
        ulong from = _reached;
        Now = from;
        ulong events = 0;
        while (true)
        {
            ulong ti = _inputIndex < _inputQueue.Count ? Align(_inputQueue[_inputIndex].T) : ulong.MaxValue;
            ulong tt = _timers.TryPeek(out _, out var key) ? key.T : ulong.MaxValue;
            ulong t = Math.Min(ti, tt);
            if (t >= _target) break;
            if (!Flush() && Now > from)
            {
                _fullEnds++;
                _reached = Now;
                return true;
            }
            Now = Math.Max(t, Now);
            events++;
            if (ti <= tt) Apply(_inputQueue[_inputIndex++]);
            else
            {
                var (_, action) = _timers.Dequeue();
                action(this);
            }
        }
        if (!Flush())
        {
            _fullEnds++;
            _reached = Now;
            return true;
        }
        _instructions += events * 100;
        if (_firmware.Sleeps) _idle += _target - from;
        Now = _target;
        _reached = _target;
        return false;
    }

    /// <summary>Pasa a M2W lo emitido; false si no cupo todo (lo que no cupo sigue pendiente).</summary>
    private bool Flush()
    {
        int done = 0;
        foreach (var (t, kind, a, payload) in _pending)
        {
            if (!_m2w.Fits((payload?.Length ?? 0) + CosimLayout.RecordReserve)) break;
            _m2w.TryWrite(t, kind, a, payload);
            done++;
        }
        _pending.RemoveRange(0, done);
        return _pending.Count == 0;
    }

    private void Apply((ulong T, RecordKind Kind, uint A, byte[]? Payload) input)
    {
        switch (input.Kind)
        {
            case RecordKind.PinLevel:
                var (gpio, level) = CosimRecords.PinLevel(input.A);
                if (_inputs[gpio] == level && input.T != 0) return;
                _inputs[gpio] = level;
                if (input.T != 0) PinBreak(gpio, level);
                if (input.T != 0) _firmware.OnPinLevel(this, gpio, level);
                break;
            case RecordKind.Debug:
                if (input.A == CosimRecords.DebugBreak) Halt();
                else (_breakFall, _breakRise) = (System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(input.Payload!), System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(input.Payload!.AsSpan(8)));
                break;
            case RecordKind.UartRx:
                var (uart, _) = CosimRecords.Uart(input.A);
                uint frame = CosimRecords.FrameNs(115200);
                for (int i = 0; i < input.Payload!.Length; i++)
                {
                    byte value = input.Payload[i];
                    At(input.T + (ulong)i * frame, m => m._firmware.OnUartRx(m, uart, value));
                }
                break;
            case RecordKind.EnLevel:
                // Como el módulo: reinicia en el flanco de subida; el primero (t = 0) solo dice el nivel de partida.
                if (input.A == 1 && _en == 0) Restart();
                _en = (int)input.A;
                break;
        }
    }

    private int _en = -1;
    private ulong _breakFall, _breakRise;
    private readonly ManualResetEventSlim _resume = new(true);

    /// <summary>Parado por un punto de parada (como el módulo con gdb: <c>state</c> = 3 y <c>haltedNs</c>) hasta <see cref="Resume"/>.</summary>
    public bool Halted => !_resume.IsSet;

    /// <summary>Sigue tras un punto de parada.</summary>
    public void Resume() => _resume.Set();

    private void PinBreak(int gpio, bool level)
    {
        if ((((level ? _breakRise : _breakFall) >> gpio) & 1) != 0) Halt();
    }

    /// <summary>Para aquí mismo (en el instante <see cref="Now"/>), como gdb con la VM, y espera a <see cref="Resume"/>.</summary>
    private void Halt()
    {
        _resume.Reset();
        _m.WriteU64(CosimLayout.Micro.HaltedNs, Now);
        _m.ExchangeU32(CosimLayout.Micro.State, (uint)CosimLayout.MicroState.Debugger);
        if (_m.ReadU32(CosimLayout.World.WorldSleeping) != 0) _worldEvent.Set();
        while (!_resume.Wait(50) && !_killed && !_close) { }
        _m.ExchangeU32(CosimLayout.Micro.State, (uint)CosimLayout.MicroState.Running);
    }

    private void Restart()
    {
        _timers.Clear();
        Emit(Now, RecordKind.Reset, 2);
        for (int g = 0; g < CosimLayout.Gpios; g++)
        {
            if (!CosimLayout.Exists(g)) continue;
            _pins[g] = PinState.Reset(g);
            Emit(Now, RecordKind.PinState, _pins[g].Raw);
        }
        _firmware.Start(this);
    }

    private void Finish(ulong k, bool cut)
    {
        // Lo que no cupo en un corte sale en la corrida de resto; al llegar al objetivo todo tiene que haber salido.
        _m2w.Publish();
        _runs++;
        _m.WriteU64(CosimLayout.Stats.Instructions, _instructions);
        _m.WriteU64(CosimLayout.Stats.Runs, _runs);
        _m.WriteU64(CosimLayout.Stats.Calls, _calls);
        _m.WriteU64(CosimLayout.Stats.AdcConversions, _adc);
        _m.WriteU64(CosimLayout.Stats.M2wFullEnds, _fullEnds);
        _m.WriteU64(CosimLayout.Stats.UnknownRecords, _unknown);
        _m.WriteU64(CosimLayout.Stats.WaitWallNs, _waitWall);
        _m.WriteU64(CosimLayout.Stats.IdleVirtualNs, _idle);
        for (int g = 0; g < CosimLayout.Gpios; g++)
            _m.WriteU32(CosimLayout.OffPins + 4 * g, CosimLayout.IsBoundary(g) ? _pins[g].Raw : 0xFFFFFFFF);
        _m.WriteU64(CosimLayout.Micro.ReachedNs, _reached);
        _m.WriteU32(CosimLayout.Micro.EndReason, cut ? 1u : 0);
        _m.WriteU32(CosimLayout.Micro.State, (uint)CosimLayout.MicroState.AtBarrier);
        _m.ExchangeU64(CosimLayout.Micro.DoneSeq, k);
        if (_m.ReadU32(CosimLayout.World.WorldSleeping) != 0) _worldEvent.Set();
    }

    /// <summary>Espera breve y después evento (o activa con <c>SPIN</c>), con <c>microSleeping</c> como en §2.4.6.</summary>
    private void WaitUntil(Func<bool> condition)
    {
        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        for (int spins = 0; !condition() && !_killed; spins++)
        {
            if (_spin || spins < SpinLimit)
            {
                Thread.SpinWait(1);
                continue;
            }
            _m.ExchangeU32(CosimLayout.Micro.MicroSleeping, 1);
            if (!condition() && !_killed) _microEvent.WaitOne(100);
            _m.WriteU32(CosimLayout.Micro.MicroSleeping, 0);
            spins = 0;
        }
        _waitWall += (ulong)System.Diagnostics.Stopwatch.GetElapsedTime(start).Ticks * 100;
    }
}

/// <summary>
/// Un micro falso con su región y sus eventos, visto como motor: lo que abre un <see cref="IMcuHost"/> de pruebas (o la
/// autoprueba sin el módulo). Al desecharlo se cierra el micro y se sueltan los eventos.
/// </summary>
public sealed class FakeMicroEngine : IMcuEngine
{
    private readonly SharedMemoryMcu _engine;
    private readonly AutoResetEvent _microEvent = new(false), _worldEvent = new(false);

    public FakeMicroEngine(string reference, FakeFirmware firmware, TimeSpan? hungTimeout = null)
    {
        Memory = new ArrayCosimMemory();
        CosimLayout.WriteHeader(Memory.Bytes);
        Micro = new FakeMicro(Memory, _microEvent, _worldEvent, firmware);
        Micro.Start();
        _engine = new SharedMemoryMcu(reference, Memory, _microEvent, _worldEvent, Micro, Micro.GranularityNs, hungTimeout) { SupportsDebug = true };
    }

    public ArrayCosimMemory Memory { get; }

    public FakeMicro Micro { get; }

    public string Reference => _engine.Reference;
    public uint GranularityNs => _engine.GranularityNs;
    public ulong ReachedNs => _engine.ReachedNs;
    public ulong DoneRuns => _engine.DoneRuns;
    public McuFault? Fault => _engine.Fault;
    public McuCounters Counters => _engine.Counters;
    public ulong IdleVirtualNs => _engine.IdleVirtualNs;
    public TimeSpan LastRunWall => _engine.LastRunWall;
    public bool SupportsDebug => _engine.SupportsDebug;
    public bool Halted => _engine.Halted;
    public ulong HaltedNs => _engine.HaltedNs;
    public bool PostDebugBreak(ulong t) => _engine.PostDebugBreak(t);
    public bool PostPinBreaks(ulong t, ulong fall, ulong rise) => _engine.PostPinBreaks(t, fall, rise);

    public bool HasRoom(int records) => _engine.HasRoom(records);
    public bool PostPinLevel(ulong t, int gpio, bool level) => _engine.PostPinLevel(t, gpio, level);
    public bool PostEnLevel(ulong t, bool level) => _engine.PostEnLevel(t, level);
    public bool PostUartRx(ulong t, int uart, ReadOnlySpan<byte> bytes) => _engine.PostUartRx(t, uart, bytes);
    public void WriteAnalog(ulong t0Ns, uint dtNs, int count, ReadOnlySpan<int> microvolts) => _engine.WriteAnalog(t0Ns, dtNs, count, microvolts);
    public void Release(ulong targetNs, CosimLayout.WorldBits flags) => _engine.Release(targetNs, flags);
    public McuRunEnd? Await(IMcuCallHandler calls) => _engine.Await(calls);
    public bool ReadOutputs(IMcuOutputSink sink) => _engine.ReadOutputs(sink);

    public void Dispose()
    {
        _engine.Dispose();
        Micro.Close();
        Micro.Dispose();
        _microEvent.Dispose();
        _worldEvent.Dispose();
    }
}