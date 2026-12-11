// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Diagnostics;
using System.Text;

namespace Unicomp.Core.Cosim;

/// <summary>El mundo que el coordinador avanza: el MNA (y, desde F5, la física) a pasos de <see cref="StepNs"/> como mucho.</summary>
public interface ICosimWorld
{
    ulong NowNs { get; }

    /// <summary>El paso propio del mundo (100 µs con el MNA de fábrica).</summary>
    ulong StepNs { get; }

    void Advance(ulong dtNs);
}

/// <summary>Un cambio de nivel lógico en la entrada de un pin (o en EN, con <see cref="Gpio"/> = −1), en ns del mundo.</summary>
public readonly record struct McuEdge(ulong WorldNs, int Gpio, bool Level, bool Brownout = false)
{
    public const int En = -1;
}

/// <summary>
/// La cara del mundo de un micro (§2.4.7): aplica sus salidas al circuito, dice qué ven sus entradas (flancos con sello y la
/// pista analógica) y atiende sus llamadas de bus. Los instantes son del mundo; el coordinador traduce a los del micro.
/// </summary>
public interface IMcuPort
{
    /// <summary>La placa, para el consejo de la barra («ESP32»).</summary>
    string Board { get; }

    /// <summary>El nivel lógico que ve ahora la entrada del GPIO (o de EN con −1): lo que va en la corrida 1 con t = 0.</summary>
    bool Level(int gpio);

    /// <summary>El nivel de partida de la corrida 1 (t = 0): el del circuito y, en el ESP32, los pines de la flash (G6–G11) altos.</summary>
    bool InitialLevel(int gpio) => CosimLayout.IsFlash(gpio) || Level(gpio);

    /// <summary>Cuántos números de pin tiene el micro (40 en el ESP32, 70 en el ATmega2560).</summary>
    int PinCount => CosimLayout.Gpios;

    /// <summary>El número es un pin del micro (para los niveles de la corrida 1).</summary>
    bool HasPin(int gpio) => CosimLayout.Exists(gpio);

    /// <summary>Cuántas UART tiene el micro (las del ESP32 por omisión).</summary>
    int Uarts => 3;

    void ApplyPinState(ulong worldNs, PinState state);

    void ApplyPwm(ulong worldNs, in PwmDescriptor pwm);

    void UartTx(ulong worldNs, int uart, uint baud, uint frameNs, ReadOnlySpan<byte> bytes);

    void Reset(ulong worldNs, int reason);

    void Notice(ulong worldNs, int code, string text);

    /// <summary>Tras un paso del mundo de <paramref name="fromNs"/> a <paramref name="toNs"/>: los flancos de [from, to), en orden.</summary>
    void CollectEdges(ulong fromNs, ulong toNs, List<McuEdge> into);

    /// <summary>Las 18 filas de la pista analógica ahora mismo (µV respecto a la masa del micro; <see cref="int.MinValue"/> al aire).</summary>
    void SampleAnalog(Span<int> microvolts);

    /// <summary>La holgura (µs) de un lazo rápido en la red del GPIO, o null si no lo hay (§2.4.4).</summary>
    double? SlackMicros(int gpio);

    /// <summary>Una llamada de bus en el instante <paramref name="worldNs"/> (el del micro, ya en ns del mundo).</summary>
    (uint Status, uint Value) ServeCall(ulong worldNs, uint kind, uint a, uint b);

    /// <summary>El micro dejó de correr: sus pines quedan en alta impedancia.</summary>
    void Detach();

    /// <summary>Los GPIO con un dispositivo de 1-Wire en su red (un bit por GPIO).</summary>
    ulong OneWireMask => 0;

    /// <summary>Los pines con 1-Wire, hasta el número 127.</summary>
    UInt128 OneWirePins => OneWireMask;

    /// <summary>Los GPIO que hacen de CS de un dispositivo SPI.</summary>
    ulong SpiCsMask => 0;

    /// <summary>Los CS de SPI, hasta el número 127.</summary>
    UInt128 SpiCsPins => SpiCsMask;

    /// <summary>El micro atiende el 1-Wire y el SPI por llamadas (layout 1.2): las redes de 1-Wire ya no piden modo fino.</summary>
    void UseBusCalls() { }

    /// <summary>El micro habla de radio (layout 1.3): su Wi-Fi entra en el concentrador del montaje.</summary>
    void UseNet() { }

    /// <summary>Lo que los dispositivos mandaron a la RX de cada UART del micro desde la última vez.</summary>
    IReadOnlyList<(int Uart, byte[] Bytes)> TakeSerialIn() => [];

    /// <summary>El micro mandó una trama de radio: <paramref name="emittedNs"/> es el instante del mundo en que la dio a la antena (sin el retraso L de las salidas).</summary>
    void NetTx(ulong emittedNs, ReadOnlySpan<byte> frame) { }

    /// <summary>Las tramas de radio que ya llegaron al micro, para pasárselas con su sello (<see cref="IMcuEngine.PostNetRx"/>).</summary>
    void CollectNet(List<Radio.McuNetFrame> into) { }
}

/// <summary>
/// El coordinador de la cosimulación (§2.4.2): el mundo va una corrida por delante con las salidas del micro ya recibidas y
/// el micro detrás con sus entradas sabidas. Corrida k: fase W (el mundo hasta <c>T_w</c>, flancos con sello y pista
/// analógica a W2M), fase M (cada micro hasta <c>T_w</c>, sus llamadas atendidas en el acto) y vuelta a W, donde cada salida con
/// sello s se agenda en s + L, con L = T_w − T_m0. Si un micro corta antes por M2W lleno, se le suelta una corrida de resto hasta
/// el mismo <c>T_w</c> sin que el mundo avance. Un micro que falla se suelta (pines al aire) y el mundo sigue sin él.
/// </summary>
public sealed class CosimCoordinator : IDisposable
{
    private readonly ICosimWorld _world;
    private readonly int _processors;
    private readonly List<Slot> _slots = [];
    private readonly List<McuEdge> _edges = [];
    private readonly CosimSpeedMeter _meter = new();
    private readonly List<McuFault> _faults = [];
    private readonly List<string> _warnings = [];
    private TimeSpan[] _microWall = [];
    private ulong[] _microIdle = [];

    public CosimCoordinator(ICosimWorld world, int? processors = null)
    {
        ArgumentNullException.ThrowIfNull(world);
        _world = world;
        _processors = processors ?? Environment.ProcessorCount;
    }

    public ulong WorldNs => _world.NowNs;

    /// <summary>Los micros que fallaron, en orden; cada uno una vez.</summary>
    public IReadOnlyList<McuFault> Faults => _faults;

    /// <summary>Avisos de la frontera (modo fino sin núcleo libre, registros desconocidos, NOTICE del micro), cada uno una vez.</summary>
    public IReadOnlyList<string> Warnings => _warnings;

    public CosimSpeed Speed => _meter.Read();

    /// <summary>
    /// La tarjeta de cada micro (§2.4.5): velocidad propia y CPU ocupada en la ventana del medidor; las instrucciones por segundo de
    /// pared, entre esta lectura y la anterior (por eso lo lee una sola vez por tramo quien publica: la simulación).
    /// </summary>
    public IReadOnlyList<McuStatus> Status()
    {
        var micros = _meter.Micros();
        long now = Stopwatch.GetTimestamp();
        var list = new List<McuStatus>(_slots.Count);
        for (int i = 0; i < _slots.Count; i++)
        {
            var s = _slots[i];
            ulong instructions = s.Live ? s.Engine.Counters.Instructions : s.LastInstructions;
            double seconds = s.LastRead == 0 ? 0 : Stopwatch.GetElapsedTime(s.LastRead, now).TotalSeconds;
            double ips = seconds > 0 && instructions >= s.LastInstructions ? (instructions - s.LastInstructions) / seconds : 0;
            (s.LastInstructions, s.LastRead) = (instructions, now);
            var fault = s.Live ? null : _faults.FirstOrDefault(f => f.Reference == s.Engine.Reference);
            var (speed, busy) = i < micros.Length ? micros[i] : (double.NaN, double.NaN);
            list.Add(new McuStatus(s.Engine.Reference, s.Port.Board, s.Live, fault?.Message, s.Live && s.Engine.Halted, speed, busy, ips));
        }
        return list;
    }

    /// <summary>Un cuanto fijo en lugar de la escalera (para medir la barrera); null, el de §2.4.4.</summary>
    public CosimQuantum? FixedQuantum { get; set; }

    /// <summary>El cuanto de la última corrida.</summary>
    public CosimQuantum LastQuantum { get; private set; } = CosimQuanta.Normal;

    /// <summary>Corridas soltadas (con las de resto).</summary>
    public long Runs { get; private set; }

    /// <summary>Corridas de resto tras un corte anticipado.</summary>
    public long RestRuns { get; private set; }

    /// <summary>Los micros en marcha o caídos, en el orden en que se unieron.</summary>
    public IEnumerable<(IMcuEngine Engine, IMcuPort Port, bool Live)> Micros => _slots.Select(s => (s.Engine, s.Port, s.Live));

    /// <summary>Lo que escribió el micro por la UART <paramref name="uart"/> (en orden de llegada al mundo; los últimos <see cref="SerialKeep"/> caracteres).</summary>
    public string Serial(string reference, int uart = 0) => _slots.FirstOrDefault(s => s.Engine.Reference == reference)?.Serial(uart) ?? "";

    /// <summary>El texto de la UART con la marca de tiempo virtual de cada línea (el monitor serie de F2.7).</summary>
    public SerialText SerialLines(string reference, int uart = 0) => _slots.FirstOrDefault(s => s.Engine.Reference == reference)?.SerialSnapshot(uart) ?? SerialText.Empty;

    /// <summary>La velocidad a la que el micro escribió por última vez en esa UART; 0 si no está.</summary>
    public uint SerialBaud(string reference, int uart = 0) => _slots.FirstOrDefault(s => s.Engine.Reference == reference)?.Baud(uart) ?? 0;

    /// <summary>
    /// Los bytes que el micro escribe por una UART al llegar al mundo (referencia, UART, bytes; en el hilo de la simulación): el
    /// puente TCP del monitor (§3.5) los reenvía. Se pasan sin copiar: quien los guarde, que los copie.
    /// </summary>
    public event UartBytes? UartOutput;

    private void RaiseUart(string reference, int uart, ReadOnlySpan<byte> bytes) => UartOutput?.Invoke(reference, uart, bytes);

    /// <summary>Cuántos caracteres llegaron por las UART de todos los micros: cambia cuando hay algo nuevo que enseñar.</summary>
    public long SerialVersion => _slots.Sum(s => s.SerialCount);

    /// <summary>Cuánto texto de cada UART se guarda: lo que el monitor enseña.</summary>
    public const int SerialKeep = 48 * 1024;

    /// <summary>UART que lleva cada micro hacia el monitor: las tres del ESP32 y las cuatro de la Mega 2560.</summary>
    public const int Uarts = 4;

    /// <summary>
    /// Cortes seguidos sin avanzar que se admiten: el módulo guarda hasta 1 MiB que no cupo en M2W (de 64 KiB como poco) y lo
    /// vacía en corridas de resto, que pueden no avanzar mientras tanto (16 como mucho).
    /// </summary>
    public const int MaxStalledRests = 64;

    /// <summary>Avisos del coordinador (los de los micros y los del modo fino) que se guardan en total.</summary>
    public const int MaxWarnings = 128;

    /// <summary>Avisos NOTICE distintos que se guardan por micro (los manda un proceso que no es de confianza).</summary>
    public const int MaxNotices = 32;

    /// <summary>Y de un mismo código: el 1 (ADC al aire) sale una vez por cada una de las 18 filas del ADC.</summary>
    public const int MaxNoticesPerCode = CosimLayout.AnalogPins;

    /// <summary>
    /// Bytes para la entrada de la UART del micro (el monitor serie): entran al principio de la corrida siguiente, a la velocidad de la
    /// línea (la de lo último que el micro escribió por esa UART, 115 200 baudios si aún no escribió nada). False si el micro no corre.
    /// </summary>
    public bool SendSerial(string reference, int uart, ReadOnlySpan<byte> bytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(uart);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(uart, Uarts - 1);
        if (_slots.FirstOrDefault(s => s.Engine.Reference == reference) is not { Live: true } slot || uart >= slot.Port.Uarts) return false;
        slot.QueueRx(uart, bytes);
        return true;
    }

    /// <summary>Pone el micro en marcha desde ahora: su origen de tiempos es la hora actual del mundo.</summary>
    public void Attach(IMcuEngine engine, IMcuPort port)
    {
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentNullException.ThrowIfNull(port);
        if (_world.NowNs % engine.GranularityNs != 0) throw new InvalidOperationException("El mundo no está en un instante alineado a la granularidad del micro.");
        if (_run is not null) throw new InvalidOperationException("Un micro se une entre corridas, no a mitad de la fase W de una.");
        var slot = new Slot(this, engine, port, _world.NowNs);
        foreach (var target in engine.I2cTargets) target.TimeOriginNs = _world.NowNs;
        port.SampleAnalog(slot.LastSample);
        _slots.Add(slot);
        _meter.SetMicros([.. _slots.Select(s => (s.Engine.Reference, s.Port.Board))]);
        _microWall = new TimeSpan[_slots.Count];
        _microIdle = new ulong[_slots.Count];
        if (engine.Fault is { } fault) Drop(slot, fault);
    }

    /// <summary>
    /// Avanza mundo y micros hasta <paramref name="untilNs"/> (ns del mundo) como mínimo, corrida a corrida. Las corridas no dependen
    /// de <paramref name="untilNs"/> (§2.4.2, determinismo): cada una dura lo que dice su cuanto desde donde acabó la anterior, y si el
    /// tramo pedido acaba antes, el mundo se queda a mitad de su fase W y la sigue en la próxima llamada. El mundo puede pasar de
    /// <paramref name="untilNs"/> en menos de un paso, porque los pasos de una corrida son iguales.
    /// </summary>
    public void Advance(ulong untilNs)
    {
        // Un micro parado por el depurador congela el mundo: no se avanza hasta que siga (la fase M se retoma donde quedó).
        if (_pendingM is { } pending && !ContinueM(pending)) return;
        while (_world.NowNs < untilNs)
        {
            bool any = false;
            foreach (var s in _slots) any |= s.Live;
            if (!any)
            {
                _run = null;
                ulong dt = Math.Min(_world.StepNs, untilNs - _world.NowNs);
                _world.Advance(dt);
                continue;
            }
            _run ??= BeginRun();
            if (PhaseW(_run, untilNs))
            {
                var run = _run;
                _run = null;
                if (!ContinueM(StartM(run))) return;
            }
        }
    }

    /// <summary>
    /// El micro parado por el depurador (F3) y dónde: su instante y el del mundo (que va como mucho una corrida por delante y no
    /// avanza mientras tanto); null si ninguno está parado.
    /// </summary>
    public McuHalt? Halt => _pendingM is { Halted: { } slot } ? new McuHalt(slot.Engine.Reference, slot.Engine.HaltedNs, slot.Engine.HaltedNs + slot.Offset) : null;

    /// <summary>
    /// Los puntos de parada por pin del micro (un bit por GPIO, de bajada y de subida): van al micro al principio de su próxima
    /// corrida y paran en el instante exacto del flanco, de entrada o de salida. False si el micro no corre o no tiene depurador.
    /// </summary>
    public bool SetPinBreaks(string reference, UInt128 fall, UInt128 rise)
    {
        if (_slots.FirstOrDefault(s => s.Engine.Reference == reference) is not { Live: true } slot || !slot.Engine.SupportsDebug) return false;
        slot.PinBreaks = (fall, rise);
        return true;
    }

    /// <summary>Pausa el micro (y con él el mundo) al principio de su próxima corrida, como un punto de parada en ese instante.</summary>
    public bool RequestBreak(string reference)
    {
        if (_slots.FirstOrDefault(s => s.Engine.Reference == reference) is not { Live: true } slot || !slot.Engine.SupportsDebug) return false;
        slot.BreakRequested = true;
        return true;
    }

    /// <summary>La corrida en su fase W: de <see cref="From"/> a <see cref="Target"/> a pasos de <see cref="Step"/>.</summary>
    private sealed class PendingRun(ulong from, ulong target, ulong step, CosimQuantum quantum)
    {
        public ulong From { get; } = from;
        public ulong Target { get; set; } = target;
        public ulong Step { get; } = step;
        public CosimQuantum Quantum { get; } = quantum;
        public TimeSpan WallW { get; set; }
    }

    private PendingRun? _run;

    private PendingRun BeginRun()
    {
        ulong from = _world.NowNs;
        var q = Quantum();
        LastQuantum = q;
        if (q.Warning is { } w) Warn(w);
        ulong step = Math.Min(_world.StepNs, q.Ns);
        // La pista lleva como mucho analogMaxSamples muestras: con un paso del MNA muy fino la corrida se acorta.
        ulong span = Math.Min(q.Ns, step * (CosimLayout.AnalogMaxSamples - 1));
        // Pasos iguales (la pista va a paso constante): la corrida es un múltiplo del paso, o un solo paso si el cuanto es menor.
        ulong target = span >= step ? from + span / step * step : from + span;
        if (span < step) step = span;
        foreach (var s in _slots) if (s.Live) s.BeginW(from);
        return new PendingRun(from, target, step, q);
    }

    /// <summary>Fase W hasta el final de la corrida o hasta <paramref name="untilNs"/>; true si la corrida llegó a su <c>T_w</c>.</summary>
    private bool PhaseW(PendingRun run, ulong untilNs)
    {
        long started = Stopwatch.GetTimestamp();
        while (_world.NowNs < run.Target && _world.NowNs < untilNs)
        {
            bool room = true;
            foreach (var s in _slots) room &= !s.Live || s.Engine.HasRoom(CosimLayout.Gpios);
            if (!room && _world.NowNs > run.From)
            {
                run.Target = _world.NowNs;
                break;
            }
            ulong now = _world.NowNs, end = Math.Min(now + run.Step, run.Target);
            foreach (var s in _slots) if (s.Live) s.ApplyDue(end);
            _world.Advance(end - now);
            foreach (var s in _slots) if (s.Live) s.AfterStep(now, end, _edges);
        }
        run.WallW += Stopwatch.GetElapsedTime(started);
        return _world.NowNs >= run.Target;
    }

    /// <summary>La fase M en curso: los micros ya sueltos y por cuál va la espera (se retoma si el depurador para uno).</summary>
    private sealed class PendingM(PendingRun run, ulong tw, CosimLayout.WorldBits flags)
    {
        public PendingRun Run { get; } = run;
        public ulong Tw { get; } = tw;
        public CosimLayout.WorldBits Flags { get; } = flags;
        public int Next { get; set; }
        public TimeSpan WallW { get; set; } = run.WallW;
        public TimeSpan Active { get; set; }
        public ulong Idle0 { get; set; } = ulong.MaxValue;
        public Slot? Halted { get; set; }
    }

    private PendingM? _pendingM;

    private PendingM StartM(PendingRun run)
    {
        ulong tw = _world.NowNs;
        // Fase M: todos sueltos a la vez (cada proceso corre en paralelo); se esperan en orden.
        var flags = run.Quantum.Spin ? CosimLayout.WorldBits.Spin : CosimLayout.WorldBits.None;
        foreach (var s in _slots) if (s.Live) s.Release(tw, flags);
        Runs++;
        Array.Clear(_microWall);
        Array.Clear(_microIdle);
        return _pendingM = new PendingM(run, tw, flags);
    }

    /// <summary>Espera los micros desde donde quedó; false si uno está parado por el depurador (el mundo queda congelado).</summary>
    private bool ContinueM(PendingM m)
    {
        long started = Stopwatch.GetTimestamp();
        for (; m.Next < _slots.Count; m.Next++)
        {
            int i = m.Next;
            var s = _slots[i];
            if (!s.Live) continue;
            if (m.Idle0 == ulong.MaxValue) m.Idle0 = s.Engine.IdleVirtualNs;
            long m0 = Stopwatch.GetTimestamp();
            bool done = s.AwaitAll(m.Tw, m.Flags);
            TimeSpan whole = done || !s.Engine.Halted ? Stopwatch.GetElapsedTime(m0) : TimeSpan.Zero;
            _microWall[i] += s.MicroWall;
            m.WallW += whole - s.MicroWall;
            if (!done)
            {
                m.Halted = s;
                m.Active += Stopwatch.GetElapsedTime(started) - Stopwatch.GetElapsedTime(m0);
                return false;
            }
            _microIdle[i] = s.Engine.IdleVirtualNs - m.Idle0;
            m.Idle0 = ulong.MaxValue;
        }
        m.Halted = null;
        _pendingM = null;
        m.Active += Stopwatch.GetElapsedTime(started);
        // El tiempo parado por el depurador no cuenta para la velocidad.
        _meter.Add(m.Run.WallW + m.Active, m.Tw - m.Run.From, m.WallW, _microWall, _microIdle);
        return true;
    }

    /// <summary>
    /// Una excepción en la ruta de los micros (un error de Unicomp, no del firmware): se sueltan todos los micros vivos en rojo
    /// («Error interno del micro U1: …»), se cierran sus procesos y el mundo sigue sin ellos.
    /// </summary>
    public void Abort(Exception error)
    {
        ArgumentNullException.ThrowIfNull(error);
        _run = null;
        _pendingM = null;
        foreach (var s in _slots)
        {
            if (!s.Live) continue;
            Drop(s, InternalError(s.Engine.Reference, error));
            s.Close();
        }
    }

    /// <summary>
    /// Un micro que no se pudo unir por un error de Unicomp (al abrirlo o al armar su frontera): queda en rojo con la causa y, si
    /// llegó a abrirse, se cierra.
    /// </summary>
    public void Reject(string reference, Exception error, IMcuEngine? engine = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(reference);
        ArgumentNullException.ThrowIfNull(error);
        _faults.Add(InternalError(reference, error) with { Reference = reference });
        engine?.Dispose();
    }

    private static McuFault InternalError(string reference, Exception error) =>
        new(McuFaultKind.Error, $"Error interno del micro {reference}", $"{error.GetType().Name}: {error.Message}");

    private CosimQuantum Quantum()
    {
        if (FixedQuantum is { } fixedQ) return fixedQ;
        double? slack = null;
        ulong now = _world.NowNs;
        int live = 0;
        foreach (var s in _slots)
        {
            if (!s.Live) continue;
            live++;
            if (s.FineUntil > now && (slack is null || s.FineSlack < slack)) slack = s.FineSlack;
        }
        return slack is double h ? CosimQuanta.Fine(h, CosimQuanta.FreeCore(_processors, live)) : CosimQuanta.Normal;
    }

    private void Warn(string text)
    {
        if (_warnings.Count < MaxWarnings && !_warnings.Contains(text)) _warnings.Add(text);
    }

    private void Drop(Slot slot, McuFault fault)
    {
        if (!slot.Live) return;
        slot.Live = false;
        slot.Port.Detach();
        _faults.Add(fault with { Reference = slot.Engine.Reference });
    }

    public void Dispose()
    {
        foreach (var s in _slots) s.Close();
        _slots.Clear();
    }

    /// <summary>Un micro con su cola de salidas hacia el mundo (agendadas en s + L, sin desordenarse nunca).</summary>
    private sealed class Slot(CosimCoordinator owner, IMcuEngine engine, IMcuPort port, ulong offset) : IMcuOutputSink, IMcuCallHandler
    {
        private enum OutKind : byte { Pin, Pwm, Uart, Reset, Notice, Net }

        private readonly record struct Out(ulong T, OutKind Kind, uint Raw, PwmDescriptor Pwm, int UartStart, int UartLength, uint Baud, uint Frame, string? Text, byte[]? Net = null, ulong Emitted = 0);
        private readonly List<Radio.McuNetFrame> _netIn = [];
        private readonly Queue<Radio.McuNetFrame> _netWait = new();

        private readonly Queue<Out> _queue = new();
        private readonly List<byte> _uartBytes = [];
        private readonly SerialLog[] _serial = [new(SerialKeep), new(SerialKeep), new(SerialKeep), new(SerialKeep)];
        private readonly HashSet<(int, string)> _notices = [];
        private readonly char[] _chars = new char[CosimRecords.MaxUartTx + 4];
        private readonly Decoder[] _decoders = [Encoding.UTF8.GetDecoder(), Encoding.UTF8.GetDecoder(), Encoding.UTF8.GetDecoder(), Encoding.UTF8.GetDecoder()];
        private readonly int[] _track = new int[CosimLayout.AnalogPins * CosimLayout.AnalogMaxSamples];
        private readonly Queue<byte>[] _rx = [new(), new(), new(), new()];
        private readonly uint[] _baud = [115_200, 115_200, 115_200, 115_200];
        private readonly ulong[] _rxFree = new ulong[Uarts];
        private ulong _lastScheduled, _lastPosted, _delay, _runFrom;
        private int _samples;
        private bool _first = true;

        public IMcuEngine Engine { get; } = engine;
        public IMcuPort Port { get; } = port;
        public ulong Offset => offset;
        public (UInt128 Fall, UInt128 Rise)? PinBreaks { get; set; }
        public ulong LastInstructions { get; set; }
        public long LastRead { get; set; }
        public bool BreakRequested { get; set; }
        public bool Live { get; set; } = true;
        public ulong FineUntil { get; private set; }
        public double FineSlack { get; private set; }
        public int[] LastSample { get; } = new int[CosimLayout.AnalogPins];
        public TimeSpan MicroWall { get; private set; }

        public string Serial(int uart) => uart is >= 0 and < Uarts ? _serial[uart].ToString() : "";

        public SerialText SerialSnapshot(int uart) => uart is >= 0 and < Uarts ? _serial[uart].Snapshot() : SerialText.Empty;

        public uint Baud(int uart) => uart is >= 0 and < Uarts ? _baud[uart] : 0;

        private bool _closed;

        /// <summary>Cierra el motor una sola vez (al soltarlo por un error o al desechar el coordinador).</summary>
        public void Close()
        {
            if (_closed) return;
            _closed = true;
            Engine.Dispose();
        }

        public long SerialCount { get; private set; }

        public void QueueRx(int uart, ReadOnlySpan<byte> bytes)
        {
            foreach (byte b in bytes) _rx[uart].Enqueue(b);
        }

        /// <summary>Lo pendiente del monitor, en un registro por UART cuando su línea quedó libre, con el sello del inicio de la corrida.</summary>
        private void PostRx(ulong from)
        {
            ulong start = Math.Max(Micro(from), Engine.ReachedNs);
            Span<byte> chunk = stackalloc byte[MaxRxChunk];
            for (int u = 0; u < Uarts; u++)
            {
                if (_rx[u].Count == 0 || _rxFree[u] > start) continue;
                int n = Math.Min(_rx[u].Count, MaxRxChunk);
                for (int i = 0; i < n; i++) chunk[i] = _rx[u].Dequeue();
                if (!Engine.PostUartRx(start, u, chunk[..n])) { Fail("W2M lleno"); return; }
                _rxFree[u] = start + (ulong)n * CosimRecords.FrameNs(_baud[u]);
            }
        }

        private const int MaxRxChunk = 256;

        private ulong Micro(ulong world) => world - offset;

        /// <summary>Empieza la fase W: la pista arranca con la última muestra (la de <c>T_m0</c>) y, en la corrida 1, los niveles con t = 0.</summary>
        public void BeginW(ulong from)
        {
            _runFrom = from;
            for (int row = 0; row < CosimLayout.AnalogPins; row++) _track[row * CosimLayout.AnalogMaxSamples] = LastSample[row];
            _samples = 1;
            if (_first)
            {
                _first = false;
                for (int g = 0; g < Port.PinCount; g++)
                    if (Port.HasPin(g) && !Engine.PostPinLevel(0, g, Port.InitialLevel(g))) Fail("W2M lleno en la corrida 1");
                // El nivel de partida de EN: el reinicio va en su flanco de subida, así que el módulo lo tiene que saber desde t = 0.
                if (!Engine.PostEnLevel(0, Port.Level(McuEdge.En))) Fail("W2M lleno en la corrida 1");
                // Layout 1.2: el 1-Wire y el SPI van por llamadas en los pines que lo necesitan.
                if (Engine.SupportsBusCalls)
                {
                    Port.UseBusCalls();
                    if (Port.OneWirePins != 0 && !Engine.PostBusPinsWide(0, CosimRecords.BusOneWire, Port.OneWirePins)) Fail("W2M lleno en la corrida 1");
                    if (Port.SpiCsPins != 0 && !Engine.PostBusPinsWide(0, CosimRecords.BusSpiCs, Port.SpiCsPins)) Fail("W2M lleno en la corrida 1");
                }
                // Layout 1.3: el Wi-Fi del micro entra en el concentrador de radio del montaje.
                if (Engine.SupportsNet) Port.UseNet();
            }
            foreach (var (uart, bytes) in Port.TakeSerialIn()) QueueRx(uart, bytes);
            // Depurador (F3): puntos de parada por pin y pausa, con el sello del principio de la corrida.
            ulong start = Math.Max(Micro(from), Engine.ReachedNs);
            if (PinBreaks is var (fall, rise))
            {
                PinBreaks = null;
                if (!Engine.PostPinBreaksWide(start, fall, rise)) Fail("W2M lleno");
            }
            if (BreakRequested)
            {
                BreakRequested = false;
                if (!Engine.PostDebugBreak(start)) Fail("W2M lleno");
            }
            PostRx(from);

        }

        public void ApplyDue(ulong end)
        {
            while (_queue.TryPeek(out var o) && o.T < end)
            {
                _queue.Dequeue();
                switch (o.Kind)
                {
                    case OutKind.Pin: Port.ApplyPinState(o.T, new PinState(o.Raw)); break;
                    case OutKind.Pwm: Port.ApplyPwm(o.T, o.Pwm); break;
                    case OutKind.Uart:
                        var bytes = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_uartBytes).Slice(o.UartStart, o.UartLength);
                        Port.UartTx(o.T, (int)o.Raw, o.Baud, o.Frame, bytes);
                        int n = _decoders[o.Raw].GetChars(bytes, _chars, flush: false);
                        _serial[o.Raw].Append(o.T, o.Frame, _chars.AsSpan(0, n));
                        owner.RaiseUart(Engine.Reference, (int)o.Raw, bytes);
                        SerialCount += n;
                        break;
                    case OutKind.Reset: Port.Reset(o.T, (int)o.Raw); break;
                    case OutKind.Notice: Port.Notice(o.T, (int)o.Raw, o.Text!); break;
                    case OutKind.Net: Port.NetTx(o.Emitted, o.Net!); break;
                }
            }
            if (_queue.Count == 0) _uartBytes.Clear();
        }

        public void AfterStep(ulong from, ulong to, List<McuEdge> edges)
        {
            edges.Clear();
            Port.CollectEdges(from, to, edges);
            foreach (var e in edges) Post(e);
            _netIn.Clear();
            Port.CollectNet(_netIn);
            foreach (var f in _netIn) _netWait.Enqueue(f);
            // Una trama puede ocupar ~1,5 KB en W2M, más de lo que el corte de cuanto reserva por paso: las que no caben esperan al paso siguiente
            // (o a la próxima corrida, cuando el micro ha vaciado el anillo) en lugar de dejar al micro en rojo.
            while (_netWait.TryPeek(out var next) && Engine.HasNetRoom(next.Frame.Length))
            {
                _netWait.Dequeue();
                PostNet(next);
            }
            Port.SampleAnalog(LastSample);
            for (int row = 0; row < CosimLayout.AnalogPins; row++) _track[row * CosimLayout.AnalogMaxSamples + _samples] = LastSample[row];
            _samples++;
        }

        /// <summary>
        /// Un flanco a W2M con su sello del micro, dentro de [T_m0, T_w) y sin retroceder. El puerto da sellos dentro del paso
        /// (antes de su final); el de un dispositivo que conmutó en el paso anterior se adelanta al inicio de la corrida.
        /// </summary>
        private void Post(McuEdge e)
        {
            ulong t = Math.Min(Math.Max(Math.Max(e.WorldNs, _runFrom), _lastPosted), owner._world.NowNs - 1);
            _lastPosted = t;
            // El micro para hasta 3 ns después de T_w (icount corta por instrucciones): lo que cae antes de donde quedó va en T_m0.
            ulong mt = Math.Max(Micro(t), Engine.ReachedNs);
            bool ok = e.Gpio == McuEdge.En ? Engine.PostResetLevel(mt, e.Level, e.Brownout) : Engine.PostPinLevel(mt, e.Gpio, e.Level);
            if (!ok) Fail("W2M lleno");
        }

        /// <summary>Una trama de radio que llega al micro: con su sello dentro de la corrida y sin retroceder, como un flanco.</summary>
        private void PostNet(Radio.McuNetFrame f)
        {
            ulong t = Math.Min(Math.Max(Math.Max(f.WorldNs, _runFrom), _lastPosted), owner._world.NowNs - 1);
            _lastPosted = t;
            if (!Engine.PostNetRx(Math.Max(Micro(t), Engine.ReachedNs), f.RssiDbm, f.Frame)) Fail("W2M lleno");
        }

        public void Release(ulong tw, CosimLayout.WorldBits flags)
        {
            ulong tm0 = Engine.ReachedNs;
            _delay = Micro(tw) - tm0;
            // La pista del tramo [T_m0, T_w] a paso constante.
            ulong dt = (tw - _runFrom) / (ulong)(_samples - 1);
            var rows = new Span<int>(_track);
            if (_samples < CosimLayout.AnalogMaxSamples)
                for (int row = 1; row < CosimLayout.AnalogPins; row++) rows.Slice(row * CosimLayout.AnalogMaxSamples, _samples).CopyTo(rows.Slice(row * _samples));
            Engine.WriteAnalog(Micro(_runFrom), (uint)dt, _samples, rows[..(CosimLayout.AnalogPins * _samples)]);
            // La copia compacta deja las filas pisadas: se rehacen desde la última muestra en la próxima fase W.
            Engine.Release(Micro(tw), flags);
        }

        /// <summary>Espera la corrida, lee sus salidas y, tras un corte, suelta las de resto hasta llegar a T_w.</summary>
        public bool AwaitAll(ulong tw, CosimLayout.WorldBits flags)
        {
            MicroWall = TimeSpan.Zero;
            int stalled = 0;
            while (true)
            {
                ulong before = Engine.ReachedNs;
                var end = Engine.Await(this);
                MicroWall += Engine.LastRunWall;
                if (end is null && Engine.Fault is null && Engine.Halted) return false;
                if (end is null || !Engine.ReadOutputs(this))
                {
                    owner.Drop(this, Engine.Fault ?? new McuFault(McuFaultKind.InvalidData, $"El micro {Engine.Reference} mandó datos inválidos"));
                    return true;
                }
                if (!end.Value.CutEarly) return true;
                // Un corte sin avanzar es legítimo mientras el módulo vacía lo que no cupo en M2W; sin fin, es un módulo roto.
                stalled = end.Value.ReachedNs > before ? 0 : stalled + 1;
                if (stalled > MaxStalledRests)
                {
                    owner.Drop(this, new McuFault(McuFaultKind.InvalidData, $"El micro {Engine.Reference} mandó datos inválidos",
                        $"cortó {stalled} corridas seguidas sin avanzar de {before} ns"));
                    Close();
                    return true;
                }
                // Corrida de resto: el mundo no avanza; L = T_w − T'.
                owner.RestRuns++;
                owner.Runs++;
                _delay = Micro(tw) - end.Value.ReachedNs;
                Engine.Release(Micro(tw), flags);
            }
        }

        private void Fail(string cause) =>
            owner.Drop(this, Engine.Fault ?? new McuFault(McuFaultKind.InvalidData, $"El micro {Engine.Reference} no pudo recibir sus entradas", cause));

        private ulong Schedule(ulong t)
        {
            ulong at = Math.Max(t + offset + _delay, _lastScheduled);
            _lastScheduled = at;
            return at;
        }

        public void OnPinState(ulong t, PinState state)
        {
            ulong at = Schedule(t);
            _queue.Enqueue(new Out(at, OutKind.Pin, state.Raw, default, 0, 0, 0, 0, null));
            if (Port.SlackMicros(state.Gpio) is double h)
            {
                FineUntil = at + CosimQuanta.FineHoldNs;
                FineSlack = h;
            }
        }

        public void OnNetTx(ulong t, ReadOnlySpan<byte> frame) =>
            _queue.Enqueue(new Out(Schedule(t), OutKind.Net, 0, default, 0, 0, 0, 0, null, frame.ToArray(), t + offset));

        public void OnPwm(ulong t, in PwmDescriptor pwm) => _queue.Enqueue(new Out(Schedule(t), OutKind.Pwm, 0, pwm, 0, 0, 0, 0, null));

        public void OnUartTx(ulong t, int uart, uint baud, uint frameNs, ReadOnlySpan<byte> bytes)
        {
            if (baud > 0 && uart is >= 0 and < Uarts) _baud[uart] = baud;
            int start = _uartBytes.Count;
            foreach (byte b in bytes) _uartBytes.Add(b);
            _queue.Enqueue(new Out(Schedule(t), OutKind.Uart, (uint)uart, default, start, bytes.Length, baud, frameNs, null));
        }

        public void OnAdcConversion(ulong t, int row, int atten, int count, int microvolts) { }

        public void OnReset(ulong t, int reason) => _queue.Enqueue(new Out(Schedule(t), OutKind.Reset, (uint)reason, default, 0, 0, 0, 0, null));

        public void OnNotice(ulong t, int code, string text)
        {
            if (_notices.Count >= MaxNotices || _notices.Count(n => n.Item1 == code) >= MaxNoticesPerCode || !_notices.Add((code, text))) return;
            _queue.Enqueue(new Out(Schedule(t), OutKind.Notice, (uint)code, default, 0, 0, 0, 0, text));
            owner.Warn($"{Engine.Reference}: {text}");
        }

        public void OnUnknown(ulong t, ushort kind) => owner.Warn($"{Engine.Reference} mandó registros de un tipo que esta versión no conoce (0x{kind:X4}); se saltan");

        public (uint Status, uint Value) OnCall(ulong t, uint kind, uint a, uint b) => Port.ServeCall(t + offset, kind, a, b);
    }
}
