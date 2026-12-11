// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Diagnostics;
using Unicomp.Core.Audio;
using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Cosim;
using Unicomp.Core.Radio;
using Unicomp.Core.Simulation;
using Unicomp.Core.Sync;
using Unicomp.Core.Warnings;

namespace Unicomp.Core.Editor;

public enum LedState { Off, On, Overload, Burnt }

/// <summary>Estado de un LED: encendido a partir del 5 % de su corriente máxima; Brightness 0..1 respecto a esa máxima. Burnt: pasó de la máxima más de <see cref="Diode.BurnSeconds"/> y queda abierto hasta Reiniciar.</summary>
public readonly record struct LedStatus(LedState State, float Brightness);

/// <summary>Cifras de un LED quemado: corriente y tensión al quemarse, la resistencia mínima que le faltaba (además de SeriesOhms, la que ya tenía en serie) y la corriente que habría llevado con ella (0 si no se sabe).</summary>
public sealed record LedBurn(double Amps, double MaxAmps, double Volts, double MinOhms)
{
    public double SeriesOhms { get; init; }
    public double WouldAmps { get; init; }

    /// <summary>«D1 se quemó: 45,00 mA con un máximo de 20,00 mA; le falta la resistencia en serie (con 180 Ω serían 17,78 mA)».</summary>
    public string Message(string reference)
    {
        string with = WouldAmps > 0 ? $"con {UnitValue.Format(MinOhms, "Ω")}{(SeriesOhms > 0 ? " más" : "")} serían {Measurement.Format(WouldAmps, "A")}" : $"pon al menos {UnitValue.Format(MinOhms, "Ω")}";
        string cause = SeriesOhms > 0 ? $"su resistencia en serie de {UnitValue.Format(SeriesOhms, "Ω")} es poca" : "le falta la resistencia en serie";
        return $"{reference} se quemó: {(Amps > 1 ? "más de 1 A" : Measurement.Format(Amps, "A"))} con un máximo de {Measurement.Format(MaxAmps, "A")}; {cause} ({with})";
    }
}

/// <summary>Instantánea inmutable de un paso: tensión por nodo, corriente por componente, estado de cada LED, LED quemados y piezas al rojo (resistencias por encima de su potencia, zeners por encima de su corriente).</summary>
public sealed record SimulationSnapshot(double Time, bool Converged, CircuitNodes Nodes, IReadOnlyList<double> NodeVoltages,
    IReadOnlyDictionary<string, double> Currents, IReadOnlyDictionary<string, LedStatus> Leds, IReadOnlyDictionary<string, LedBurn> Burns, IReadOnlySet<string> Overheated)
{
    /// <summary>Avisos que solo se ven en marcha (un pin que pasa de su máximo al conmutar); quedan hasta Reiniciar.</summary>
    public IReadOnlyList<CircuitWarning> Warnings { get; init; } = [];

    public double Voltage(int node) => node == 0 ? 0 : NodeVoltages[node];
    public double? Voltage(PinRef pin) => Nodes.TryNode(pin, out int n) ? Voltage(n) : null;
    public double Current(string reference) => Currents.GetValueOrDefault(reference);

    /// <summary>Corto que detuvo la simulación (D-013); null mientras sigue. La instantánea es la última buena, de antes del corto.</summary>
    public ShortCircuit? Fault { get; init; }

    /// <summary>Corriente (A) que entra a cada componente por cada pin (<see cref="BranchCurrents.Pins"/>); un pin sin dato no aparece.</summary>
    public IReadOnlyDictionary<PinRef, double> PinCurrents { get; init; } = new Dictionary<PinRef, double>();

    /// <summary>Corriente (A) que entra al componente por el pin; null si no se conoce.</summary>
    public double? PinCurrent(PinRef pin) => PinCurrents.TryGetValue(pin, out double amps) ? amps : null;

    /// <summary>Las placas emuladas con su LED de la placa encendido (el 3D lo pinta en su sitio del modelo).</summary>
    public IReadOnlySet<string> BoardLeds { get; init; } = new HashSet<string>();

    /// <summary>Un micro parado por el depurador (F3): el mundo está congelado en ese instante; null si ninguno.</summary>
    public DebugHalt? Halt { get; init; }
}

/// <summary>
/// El mundo congelado por un punto de parada: el micro, el instante (s del circuito) y cuántas muestras del osciloscopio y del
/// multímetro calculó ya el mundo más allá de él (va una corrida por delante): las vistas las dejan fuera.
/// </summary>
public sealed record DebugHalt(string Reference, double Seconds, ulong MicroNs, int SamplesAhead);

/// <summary>Lectura del multímetro: Ω solo con la simulación parada; A solo si las puntas abrazan un único componente de dos terminales.</summary>
public sealed record Measurement(double? Volts, double? Amps, double? Ohms, bool SeveralBranches = false)
{
    public string Text
    {
        get
        {
            var parts = new List<string>();
            if (Volts is double v) parts.Add(Format(v, "V"));
            if (Amps is double a) parts.Add(Format(a, "A"));
            else if (SeveralBranches) parts.Add("varias ramas");
            if (Ohms is double r) parts.Add(double.IsFinite(r) ? Format(r, "Ω") : "∞ Ω");
            return string.Join(" · ", parts);
        }
    }

    /// <summary>Con prefijo (µ, m, k) y coma decimal: 4,98 V, 10,2 mA.</summary>
    public static string Format(double value, string unit)
    {
        double a = Math.Abs(value);
        var (scale, prefix) = a >= 1000 ? (1e-3, "k") : a >= 1 || a == 0 ? (1.0, "") : a >= 1e-3 ? (1e3, "m") : (1e6, "µ");
        return (value * scale).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture).Replace('.', ',') + " " + prefix + unit;
    }
}

public enum MeterFunction { VoltsDc, VoltsAc, Amps, Ohms, Continuity, Frequency }

/// <summary>
/// Lectura del multímetro en un modo: el valor en unidades base (V, A, Ω, Hz; null si no hay lectura) y el texto de la pantalla, con
/// cuatro dígitos y prefijo como un multímetro real («4,980 V», «10,20 mA», «OL» en abierto) o el motivo por el que no se puede medir.
/// Beep: el pitido de continuidad, como dato.
/// </summary>
public sealed record MeterReading(MeterFunction Function, double? Value, string Text, bool Beep = false)
{
    public const string NoReading = "—";
    public const string Overload = "OL";

    public static MeterReading Of(MeterFunction function, double? value, string unit, bool beep = false) =>
        new(function, value, value is double v ? Format(v, unit) : NoReading, beep);

    /// <summary>Cuatro dígitos significativos con prefijo (n, µ, m, k, M, G) y coma decimal: 4,980 V · 10,20 mA · 999,9 Ω · 1,000 kΩ · 113,7 Hz.</summary>
    public static string Format(double value, string unit)
    {
        if (!double.IsFinite(value)) return Overload;
        // Por debajo de 1 n no hay lectura que dar: es el residuo del cálculo (un cero negativo, microvoltios de alterna sobre una continua).
        if (Math.Abs(value) < 1e-9) value = 0;
        // Primero a cuatro cifras: 999,96 Ω es 1,000 kΩ, no 1000,0 Ω.
        if (value != 0)
        {
            double digit = Math.Pow(10, 4 - Math.Ceiling(Math.Log10(Math.Abs(value))));
            value = Math.Round(value * digit) / digit;
        }
        double a = Math.Abs(value);
        var (scale, prefix) = a >= 1e9 ? (1e-9, "G") : a >= 1e6 ? (1e-6, "M") : a >= 1e3 ? (1e-3, "k") : a >= 1 || a == 0 ? (1.0, "")
            : a >= 1e-3 ? (1e3, "m") : a >= 1e-6 ? (1e6, "µ") : (1e9, "n");
        double shown = value * scale;
        int decimals = Math.Abs(shown) >= 100 ? 1 : Math.Abs(shown) >= 10 ? 2 : 3;
        return shown.ToString("F" + decimals, System.Globalization.CultureInfo.InvariantCulture).Replace('.', ',') + " " + prefix + unit;
    }
}

/// <summary>Simulación en vivo: reconstruye el Simulator cuando cambia el Circuit y avanza con paso fijo en un hilo aparte; la UI lee <see cref="Snapshot"/>. Pulsadores, interruptores y potenciómetros se tocan en caliente con <see cref="SetClosed"/> y <see cref="SetPosition"/>, sin rearmar (C3).</summary>
public sealed class LiveSimulation(ComponentCatalog catalog) : IDisposable
{
    public const double StepSeconds = 1e-4;
    private const double ChunkSeconds = 0.05;
    private const double SlowMilliseconds = 16;
    private readonly object _gate = new();
    private Circuit.Circuit _circuit = new();
    private CircuitSimulation? _sim;
    private Thread? _thread;
    private volatile bool _running;
    private volatile bool _slow;
    private volatile SimulationSnapshot? _snapshot;
    private PinWatch[] _watches = [];
    // Salidas de operacional que en marcha llegaron a su corriente de cortocircuito; como los PinWatch, hasta rearmar.
    private readonly HashSet<(string Reference, string Pin)> _limited = [];
    // Piezas que pasaron de un límite (PartFailures), la primera frase de cada una hasta rearmar; y el corto que detuvo la marcha.
    private readonly Dictionary<(string Code, string Reference, string? Pin), CircuitWarning> _failures = [];
    private ShortGuard? _guard;
    private ShortCircuit? _short;
    // Micros emulados (F1): el coordinador lleva el paso cuando el montaje tiene alguno.
    private CosimCoordinator? _cosim;
    private Physics.PhysicsClock? _physics;

    /// <summary>
    /// La física del montaje (F5), con el reloj virtual de la cosimulación: sus pasos de 1 ms van antes de los del MNA de ese
    /// milisegundo, con micros o sin ellos. Rearmar la simulación la vuelve a su estado de partida.
    /// </summary>
    public Physics.PhysicsClock? Physics
    {
        get { lock (_gate) return _physics; }
        set
        {
            lock (_gate)
            {
                if (!ReferenceEquals(_physics, value)) _physics?.Detach();
                _physics = value;
            }
        }
    }
    private readonly List<CircuitMcuPort> _ports = [];

    private AudioEngine? _audio;
    private ISoundEmitter[] _emitters = [];
    private readonly Dictionary<ISoundEmitter, string> _emitterOwners = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<string, IAudioSource> _audioSources = [];

    /// <summary>
    /// El motor de audio (F6): sintetiza lo que suena en el montaje (zumbadores activos y pasivos) en tiempo virtual y lo entrega a su
    /// <see cref="IAudioSink"/>. null: no se sintetiza nada (el valor por omisión; el ajuste Sonido de la App lo activa).
    /// </summary>
    public AudioEngine? Audio
    {
        get { lock (_gate) return _audio; }
        set
        {
            lock (_gate)
            {
                _audio = value;
                if (value is not null) value.VolumeOf = EmitterVolume;
            }
        }
    }

    /// <summary>El sonido que oye un micrófono del montaje (<c>IAudioInput</c>: el MAX4466); null vuelve a su tono de estímulo. Vale también tras rearmar.</summary>
    public void SetAudioSource(string reference, IAudioSource? source)
    {
        lock (_gate)
        {
            if (source is null) _audioSources.Remove(reference);
            else _audioSources[reference] = source;
            if (_sim?.Elements.GetValueOrDefault(reference) is IAudioInput input) input.Source = source;
        }
    }

    /// <summary>El activo suena según lo que le circula (a 15 mA, el máximo de la hoja); el pasivo, a su PWM, siempre al máximo.</summary>
    private double EmitterVolume(ISoundEmitter emitter) =>
        _sim is { } sim && _emitterOwners.TryGetValue(emitter, out string? reference) && _circuit.Components.Find(c => c.Reference == reference) is { } c
            && emitter is Devices.BuiltIn.Buzzer { IsActive: true } && catalog.Find(c.DefinitionId) is { IsBuzzer: true } && sim.Elements.GetValueOrDefault(reference) is { } element
            ? Math.Clamp(Math.Abs(element.Current) / 0.015, 0, 1) : 1;

    private RadioConfig _radioConfig = new();
    private bool _radioRecord;
    private RadioHub? _radioHub;
    private readonly Lock _radioLock = new();
    private readonly Dictionary<string, System.Numerics.Vector3> _radioPositions = new(StringComparer.Ordinal);

    /// <summary>
    /// Cómo es el aire del montaje (§2.5): pérdida por distancia, latencia y semilla de las pérdidas. Se aplica también a la simulación en
    /// marcha. Tiene su propio candado: la interfaz lo toca sin esperar al hilo de la simulación.
    /// </summary>
    public RadioConfig RadioConfig
    {
        get { lock (_radioLock) return _radioConfig; }
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            lock (_radioLock) { _radioConfig = value; if (_radioHub is { } hub) hub.Config = value; }
        }
    }

    /// <summary>Dónde está la antena de una pieza (m): sale de la pieza colocada en el 3D o del cuerpo de la mecánica que la sujeta. Sin posición, la pieza está en el origen.</summary>
    public void SetRadioPosition(string reference, System.Numerics.Vector3 meters)
    {
        ArgumentException.ThrowIfNullOrEmpty(reference);
        lock (_radioLock) { _radioPositions[reference] = meters; _radioHub?.SetPosition(reference, meters); }
    }

    /// <summary>Con true, el concentrador apunta cada trama (para medir latencias y pérdidas).</summary>
    public bool RadioRecord
    {
        get { lock (_radioLock) return _radioRecord; }
        set { lock (_radioLock) { _radioRecord = value; if (_radioHub is { } hub) hub.Record = value; } }
    }

    /// <summary>El concentrador de radio de la simulación armada (para sus contadores y eventos); null sin armar.</summary>
    public RadioHub? Radio
    {
        get { lock (_radioLock) return _radioHub; }
    }

    private void ApplyRadio(RadioHub hub)
    {
        lock (_radioLock)
        {
            hub.Config = _radioConfig;
            hub.Record = _radioRecord;
            foreach (var (reference, position) in _radioPositions) hub.SetPosition(reference, position);
            _radioHub = hub;
        }
    }

    /// <summary>Quien abre los micros con firmware (la App, con el módulo del ESP32); null, ningún micro se emula.</summary>
    public IMcuHost? Micros { get; set; }

    /// <summary>La velocidad de la cosimulación para la barra («×0,15», quién limita); null sin micros emulados.</summary>
    public CosimSpeed? CosimSpeed => _speed;

    /// <summary>
    /// Lo que el micro escribió por su UART0 desde el último rearmado (los últimos <see cref="CosimCoordinator.SerialKeep"/>
    /// caracteres), tal como quedó al final del último tramo: se lee sin esperar al hilo de la simulación.
    /// </summary>
    public string Serial(string reference, int uart = 0) => _serial.GetValueOrDefault((reference, uart)) ?? "";

    /// <summary>Cambia cada vez que llega texto nuevo por alguna UART (el monitor solo se repinta entonces).</summary>
    public long SerialVersion => Interlocked.Read(ref _serialVersion);

    /// <summary>
    /// Manda texto a la UART del micro emulado (el monitor serie): entra al principio de la próxima corrida, a la velocidad de la
    /// línea. No espera al hilo de la simulación. False si <paramref name="reference"/> no se está emulando.
    /// </summary>
    public bool SendSerial(string reference, string text, int uart = 0)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (!Accepts(reference, uart)) return false;
        _toMicro.Enqueue((reference, uart, System.Text.Encoding.UTF8.GetBytes(text)));
        return true;
    }

    private volatile CosimSpeed? _speed;
    private volatile IReadOnlyList<McuStatus> _status = [];

    /// <summary>La tarjeta de cada micro emulado tras el último tramo (velocidad propia, CPU ocupada, instrucciones por segundo).</summary>
    public IReadOnlyList<McuStatus> McuStatus => _status;
    private volatile IReadOnlyDictionary<(string, int), string> _serial = new Dictionary<(string, int), string>();
    private volatile IReadOnlyDictionary<(string, int), SerialText> _serialLines = new Dictionary<(string, int), SerialText>();
    private volatile IReadOnlyDictionary<(string, int), uint> _serialBauds = new Dictionary<(string, int), uint>();

    /// <summary>El texto de la UART con la marca virtual de cada línea (monitor y trazador de F2.7), como quedó tras el último tramo.</summary>
    public SerialText SerialLines(string reference, int uart = 0) => _serialLines.GetValueOrDefault((reference, uart)) ?? SerialText.Empty;

    /// <summary>La velocidad a la que escribe el micro por esa UART (0 si no se emula): el monitor avisa si no es la suya.</summary>
    public uint SerialBaud(string reference, int uart = 0) => _serialBauds.GetValueOrDefault((reference, uart));

    /// <summary>
    /// Los bytes que escribe cada micro por sus UART, al llegar (en el hilo de la simulación): el puente TCP del monitor
    /// (diseno-micros-fisica.md §3.5). Referencia, UART y bytes.
    /// </summary>
    public event UartBytes? UartOutput;

    /// <summary>Manda bytes tal cual a la UART del micro (el puente TCP y el envío en hexadecimal del monitor).</summary>
    public bool SendSerial(string reference, byte[] bytes, int uart = 0)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        if (!Accepts(reference, uart)) return false;
        _toMicro.Enqueue((reference, uart, bytes));
        return true;
    }
    // Los micros emulados con cuántas UART tiene cada uno (una el Uno, cuatro la Mega, tres el ESP32).
    private volatile Dictionary<string, int> _emulated = new();

    private bool Accepts(string reference, int uart) => _emulated.TryGetValue(reference, out int uarts) && uart >= 0 && uart < uarts;

    private int UartsOf(string reference) =>
        _circuit.Components.FirstOrDefault(c => c.Reference == reference) is { } c && catalog.Find(c.DefinitionId) is { } board && McuFamily.Of(board) is { } family
            ? family.Uarts : CosimCoordinator.Uarts;
    private long _serialVersion, _cosimSerialSeen = -1;
    private readonly System.Collections.Concurrent.ConcurrentQueue<(string Reference, int Uart, byte[] Bytes)> _toMicro = new();

    /// <summary>Tras cada tramo: la velocidad y el texto de las UART para leerlos sin el candado.</summary>
    private void PublishMicros(CosimCoordinator cosim)
    {
        _speed = cosim.Speed;
        _status = cosim.Status();
        long version = cosim.SerialVersion;
        if (version == _cosimSerialSeen) return;
        _cosimSerialSeen = version;
        var serial = new Dictionary<(string, int), string>();
        var lines = new Dictionary<(string, int), SerialText>();
        var bauds = new Dictionary<(string, int), uint>();
        foreach (var (engine, _, _) in cosim.Micros)
            for (int u = 0; u < CosimCoordinator.Uarts; u++)
            {
                bauds[(engine.Reference, u)] = cosim.SerialBaud(engine.Reference, u);
                if (cosim.SerialLines(engine.Reference, u) is not { Text.Length: > 0 } text) continue;
                serial[(engine.Reference, u)] = text.Text;
                lines[(engine.Reference, u)] = text;
            }

        _serial = serial;
        _serialLines = lines;
        _serialBauds = bauds;
        Interlocked.Increment(ref _serialVersion);
    }

    /// <summary>Cambia una magnitud de un dispositivo de bus emulado (la temperatura, la humedad o la presión del AHT20+BMP280).</summary>
    public bool SetQuantity(string reference, string name, double value)
    {
        lock (_gate)
        {
            bool any = false;
            foreach (var d in _sim?.Devices.For(reference) ?? [])
            {
                if (!d.Host.Quantities.ContainsKey(name)) continue;
                d.Host.Quantities[name] = value;
                any = true;
            }
            return any;
        }
    }

    /// <summary>
    /// Lo que la sección Comportamiento enseña de los modelos de una pieza (§4.4), copiado bajo el cerrojo: mapa de registros,
    /// registro de transacciones, magnitudes y fallo. Vacío si la pieza no tiene modelos o la simulación no está armada.
    /// </summary>
    public IReadOnlyList<Devices.DeviceInspection> Inspect(string reference)
    {
        lock (_gate)
        {
            if (_sim is not { } sim) return [];
            return [.. sim.Devices.For(reference).Select(Devices.DeviceInspection.Of)];
        }
    }

    private IReadOnlyList<(string Component, string Device, Devices.DeviceVisual Visual)> _visuals = [];

    /// <summary>
    /// Lo que el 3D pinta de los modelos (el ángulo del servo, la pantalla del LCD), copiado bajo el cerrojo. Si el hilo de la
    /// simulación lo tiene, devuelve la copia anterior sin esperar: se pide en cada cuadro.
    /// </summary>
    public IReadOnlyList<(string Component, string Device, Devices.DeviceVisual Visual)> DeviceVisuals()
    {
        if (!_running && ReplayVisuals is { } replayed) return replayed;
        if (!Monitor.TryEnter(_gate)) return _visuals;
        try
        {
            if (_sim is not { } sim) return _visuals = [];
            var list = new List<(string, string, Devices.DeviceVisual)>();
            foreach (var e in sim.Devices.Entries)
            {
                if (e.Fault is not null) continue;
                Devices.DeviceVisual v;
                try
                {
                    v = e.Model.Visual;
                }
                catch (Exception ex) when (ex is InvalidOperationException or InvalidDataException or ArgumentException or ArithmeticException)
                {
                    continue;
                }
                if (v.Values.Count > 0 || v.Text is not null || v.Framebuffer is not null) list.Add((e.Component, e.Model.Info.Id, v));
            }
            return _visuals = list;
        }
        finally
        {
            Monitor.Exit(_gate);
        }
    }

    /// <summary>El bus I²C del micro emulado (su registro de transacciones y sus dispositivos); null si no se emula.</summary>
    public I2cBus? Bus(string micro)
    {
        lock (_gate) return _ports.FirstOrDefault(p => p.Reference == micro)?.I2c;
    }

    /// <summary>Pin con tensión máxima: Run cuenta los pasos seguidos por encima (tres para no saltar con un pico numérico) y Peak queda retenido.</summary>
    private sealed class PinWatch(PinRef pin, int node, int ground, double max)
    {
        public PinRef Pin => pin;
        public double Max => max;
        public double? Peak;
        private int _run;

        public void Check(Simulator sim)
        {
            double v = sim.Voltage(node) - sim.Voltage(ground);
            if (v <= max + 0.1) { _run = 0; return; }
            if (++_run >= 3) Peak = Math.Max(Peak ?? v, v);
        }
    }

    public bool Running => _running;
    /// <summary>Detenida por corto (D-013): no avanza ni arranca hasta una edición o Reintentar (<see cref="Reset"/>).</summary>
    public ShortCircuit? Fault => _short;
    public SimulationSnapshot? Snapshot => !_running && Replay is { } replay ? replay : _snapshot;

    /// <summary>
    /// El estado de una toma grabada que se está reproduciendo (A2, <see cref="Animation.SimulationTake"/>): con la simulación parada, las
    /// vistas (LED, puntos de corriente, esquema, inspector) pintan esto en vez de la última instantánea; correr la simulación manda sobre él.
    /// </summary>
    public SimulationSnapshot? Replay { get; set; }

    /// <summary>Lo que pintaban los dispositivos en el instante de la toma (servos, pantallas): con la simulación parada, <see cref="DeviceVisuals"/> lo devuelve.</summary>
    public IReadOnlyList<(string Component, string Device, Devices.DeviceVisual Visual)>? ReplayVisuals { get; set; }

    private bool Replaying => !_running && Replay is not null;
    /// <summary>Paso del integrador en segundos (Preferencias › Simulación).</summary>
    public double Step { get; set; } = StepSeconds;
    /// <summary>Cuanto fijo para ensayos reproducibles, aplicado al armar; null conserva la selección adaptativa.</summary>
    public CosimQuantum? FixedMicroQuantum { get; set; }
    /// <summary>Segundos simulados por segundo real: 1 tiempo real, 0,1 lento, 0 lo más rápido posible.</summary>
    public double Speed { get; set; } = 1;
    /// <summary>El último tramo del hilo tardó más de 16 ms de reloj: la barra de estado lo dice en color de aviso.</summary>
    public bool Slow => _slow;
    /// <summary>Con true, tras armar (Set, Reset, una edición) la marcha arranca en su punto de operación de continua: condensadores ya cargados y cada nodo en su reposo, como «Initial DC solution» de Proteus. De fábrica arranca de cero, como al enchufar la fuente: se ve cargar el condensador y un astable de transistores arranca solo (desde su punto de operación, que es un equilibrio exacto, no oscilaría nunca).</summary>
    public bool StartAtOperatingPoint { get; set; }
    /// <summary>Veces que se armó un Simulator: la prueba de C3 exige que pulsar o girar no lo suba.</summary>
    public int Rebuilds { get; private set; }

    /// <summary>Cierra o abre un interruptor en caliente: el elemento vivo cambia su sello y el circuito guardado queda igual para el próximo rearmado.</summary>
    public void SetClosed(string reference, bool closed) => Touch(reference, c => c with { Closed = closed }, e =>
    {
        if (e is Simulation.Switch s) s.Closed = closed;
        else if (e is ChangeoverSwitch spdt) spdt.Closed = closed;
    });

    /// <summary>Mueve el cursor del potenciómetro (0..1) en caliente, sin rearmar.</summary>
    public void SetPosition(string reference, double position) => Touch(reference, c => c with { Position = position }, e =>
    {
        if (e is Potentiometer p) p.Position = position;
        else if (e is HallModule module) module.Position = position;
    });

    /// <summary>Cambia en caliente la magnitud de un sensor (°C de un NTC, lx de una LDR, km/h del KY-024…), en la unidad de su <c>electrical.sensor</c> y sin rearmar ni volver a t = 0. Una pieza que no es un sensor no cambia.</summary>
    public void SetStimulus(string reference, double value)
    {
        lock (_gate)
        {
            int i = _circuit.Components.FindIndex(c => c.Reference == reference);
            if (i < 0 || catalog.Find(_circuit.Components[i].DefinitionId) is not { Electrical.Sensor: not null } def) return;
            _circuit.Components[i] = _circuit.Components[i] with { Stimulus = value };
            if (_sim is { } sim && sim.Elements.TryGetValue(reference, out var e)) SensorModels.Apply(def, e, SensorModels.Stimulus(def, _circuit.Components[i]), _circuit.Components[i].Value);
        }
    }

    /// <summary>Lo que leería el firmware en esa entrada analógica de un micro (mV y cuentas) con la tensión de la última instantánea; null si no se ha simulado o el pin no es una entrada analógica.</summary>
    public AdcReading? Adc(PinRef pin)
    {
        // Sin el candado (la interfaz lo pide en cada refresco): la instantánea es inmutable y del circuito solo se lee qué pieza
        // es cada referencia, que en caliente no cambia (Touch sustituye la instancia, con la misma pieza).
        if (Snapshot is not { } snap || snap.Voltage(pin) is not double v) return null;
        if (Volatile.Read(ref _circuit).Components.Find(c => c.Reference == pin.Component) is not { } c || catalog.Find(c.DefinitionId) is not { } def) return null;
        double ground = def.Pins.FirstOrDefault(p => p.Role == PinRole.Ground) is { } g ? snap.Voltage(new PinRef(pin.Component, g.Name)) ?? 0 : 0;
        return McuAdc.Read(def, pin.Pin, v - ground);
    }

    /// <summary>
    /// Cambia en caliente la señal de una fuente (generador de señales): forma, amplitud, offset o frecuencia, sin rearmar ni volver a
    /// t = 0. La onda nueva arranca en el instante del cambio (un archivo se reproduce desde ahí y una periódica empieza su ciclo); la
    /// copia del circuito que simula conserva la señal tal cual para Reiniciar, pero no el montaje: para que se guarde y se pueda
    /// deshacer, <see cref="EditorSession.SetSignal"/>.
    /// </summary>
    public void SetSignal(string reference, SignalSpec signal)
    {
        ArgumentNullException.ThrowIfNull(signal);
        lock (_gate)
        {
            var waveform = (signal with { Delay = signal.Delay + (_sim?.Simulator.Time ?? 0) }).ToWaveform();
            Touch(reference, c => c with { Signal = signal }, e => { if (e is VoltageSource v) v.Waveform = waveform; });
        }
    }

    private void Touch(string reference, Func<ComponentInstance, ComponentInstance> change, Action<Element> live)
    {
        lock (_gate)
        {
            int i = _circuit.Components.FindIndex(c => c.Reference == reference);
            if (i >= 0) _circuit.Components[i] = change(_circuit.Components[i]);
            if (_sim is { } sim && sim.Elements.TryGetValue(reference, out var e)) live(e);
        }
    }

    /// <summary>El Circuit cambió: la próxima vez se simula desde cero con una copia, para que las ediciones no toquen lo que lee el hilo.</summary>
    public void Set(Circuit.Circuit circuit)
    {
        ArgumentNullException.ThrowIfNull(circuit);
        var copy = circuit.Copy();
        // Los índices de sonda apuntan al circuito viejo: soltarlos evita grabar (o lanzar por) el nodo equivocado; la vista los repone al notar el cambio de versión.
        // Otro circuito: la toma que se estaba enseñando ya no es de él (la ventana la vuelve a poner si encaja).
        Replay = null;
        ReplayVisuals = null;
        lock (_gate) { Failure = null; _circuit = copy; _sim = null; _short = null; _snapshot = null; Array.Clear(_scopeNodes); Scope.Clear(); _meter = null; Meter.Clear(); CloseMicros(); _physics?.Restart(); }
    }

    /// <summary>Suelta los micros (el anfitrión cierra sus procesos): un rearmado los vuelve a abrir desde su arranque.</summary>
    private void CloseMicros()
    {
        _cosim?.Dispose();
        _cosim = null;
        _stepVolts = null;
        _speed = null;
        _status = [];
        _serial = new Dictionary<(string, int), string>();
        _emulated = new Dictionary<string, int>();
        _toMicro.Clear();
        _cosimSerialSeen = -1;
        Interlocked.Increment(ref _serialVersion);
        _ports.Clear();
    }

    public void Reset() => Set(_circuit);

    /// <summary>Cambia las definiciones conservando los dispositivos y las preferencias de la sesión.</summary>
    public void SetCatalog(ComponentCatalog value)
    {
        ArgumentNullException.ThrowIfNull(value);
        Pause();
        lock (_gate)
        {
            catalog = value;
            Reset();
        }
    }

    public const int ScopeChannels = 4;

    /// <summary>Osciloscopio (D2): hasta 4 canales que graban la tensión de los nodos sondeados en cada paso del integrador.</summary>
    public ScopeBuffer Scope { get; } = new(ScopeChannels, 20_000);
    private readonly int?[] _scopeNodes = new int?[ScopeChannels];

    /// <summary>Asigna los nodos que graba cada canal del osciloscopio, en orden (canal 1, 2…); null o no darlo apaga el canal. Cambiar sondas limpia la traza.</summary>
    public void SetScopeNodes(params int?[] nodes)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(nodes.Length, ScopeChannels, nameof(nodes));
        lock (_gate)
        {
            Array.Clear(_scopeNodes);
            nodes.CopyTo(_scopeNodes, 0);
            Scope.Clear();
        }
    }

    /// <summary>Canales del osciloscopio con sonda (0 = canal 1): las columnas del CSV.</summary>
    public IReadOnlyList<int> ActiveScopeChannels
    {
        get { lock (_gate) return [.. Enumerable.Range(0, ScopeChannels).Where(i => _scopeNodes[i] is not null)]; }
    }

    /// <summary>La traza de todos los canales con sonda en CSV (t y una columna por canal).</summary>
    public string ScopeCsv() => ScopeTrace.Csv(Scope, Step, ActiveScopeChannels);

    public void Run()
    {
        if (_running || _short is not null) return;
        _running = true;
        _thread = new Thread(Loop) { IsBackground = true, Name = "Simulación" };
        _thread.Start();
    }

    public void Pause()
    {
        _running = false;
        _thread?.Join();
        _thread = null;
        // El bloque de audio a medias llega a la salida al parar (si no, hasta 10 ms quedan retenidos).
        lock (_gate) _audio?.Flush();
    }

    /// <summary>Avanza de forma síncrona (pruebas y autoprueba) y devuelve la instantánea.</summary>
    public SimulationSnapshot Advance(double seconds) => Advance(seconds, null);

    /// <summary>
    /// Lo mismo con tope de tiempo de pared para el candado (la marcha): pasado <paramref name="wallBudget"/> el tramo se corta donde
    /// vaya y el siguiente sigue de ahí. Con un paso diminuto (un valor absurdo en Preferencias) un tramo eran decenas de miles de pasos
    /// con el candado tomado y la interfaz, que lo pide para el osciloscopio, dejaba de atender (modo caos, semilla 101).
    /// </summary>
    public SimulationSnapshot Advance(double seconds, TimeSpan? wallBudget)
    {
        long deadline = wallBudget is { } budget ? Stopwatch.GetTimestamp() + (long)(budget.TotalSeconds * Stopwatch.Frequency) : long.MaxValue;
        WaitMicros();
        lock (_gate)
        {
            var sim = Ensure();
            if (_short is not null) return _snapshot ??= Capture(sim, false) with { Fault = _short };
            // El punto de operación es el primer instante de la marcha: parado y sin haber corrido, el multímetro sigue sin corriente.
            if (StartAtOperatingPoint && sim.Simulator.Time == 0) sim.Simulator.OperatingPoint();
            int steps = Math.Max(1, (int)Math.Round(seconds / Step));
            bool converged = true;
            bool scoped = _scopeNodes.Any(n => n is not null);
            // Si salta un corto se publica lo de antes del tramo: la marcha se para en el último estado bueno.
            var before = _snapshot ?? Capture(sim, true) with { PinCurrents = BranchCurrents.Pins(_circuit, catalog, sim) };
            ShortCircuit? found = null;
            double[] scope = new double[ScopeChannels];
            // Un paso del integrador con sus vigilantes; con micros emulados lo da el coordinador, corrida a corrida.
            Exception? worldError = null;
            McuHalt? haltNow = null;
            void StepOnce(double dt)
            {
                if (found is not null) return;
                try
                {
                    _physics?.BeforeWorldStep((ulong)Math.Round(dt * 1e9), sim);
                    sim.Simulator.Step(dt);
                }
                catch (Exception e)
                {
                    worldError = e;
                    throw;
                }
                if (_guard!.Check(dt) is { } shortFound)
                {
                    found = shortFound;
                    return;
                }
                converged &= sim.Simulator.Converged;
                sim.Devices.Advance(sim.Simulator.Time);
                _audio?.Advance(sim.Simulator.Time, _emitters);
                foreach (var w in _watches) w.Check(sim.Simulator);
                if (scoped)
                {
                    for (int ch = 0; ch < ScopeChannels; ch++) scope[ch] = _scopeNodes[ch] is { } node ? sim.Simulator.Voltage(node) : 0;
                    Scope.Push(scope);
                }
                if (_meter is var (ma, mb)) Meter.Push([sim.Simulator.Voltage(ma, mb)]);
                if (_stepVolts is { } ring) RecordStep(ring, sim.Simulator);
            }
            if (_cosim is { } cosim)
            {
                while (_toMicro.TryDequeue(out var send)) cosim.SendSerial(send.Reference, send.Uart, send.Bytes);
                _world!.Stepper = StepOnce;
                // Lo pedido se acumula desde que se abrieron los micros (el paso de antes de abrirlos cuenta en el primer tramo): el
                // coordinador puede acabar un tramo un poco más allá (sus corridas no dependen del tramo) y lo descuenta del siguiente.
                _cosimUntil += (ulong)steps * _world.StepNs;
                try
                {
                    cosim.Advance(_cosimUntil);
                }
                catch (Exception e) when (!ReferenceEquals(e, worldError))
                {
                    // Un error de Unicomp en la ruta de los micros no tumba la App: los micros quedan en rojo y el circuito sigue.
                    Trace.WriteLine($"Unicomp: error interno en la cosimulación: {e}");
                    cosim.Abort(e);
                    cosim.Advance(_cosimUntil);
                }
                PublishMicros(cosim);
                if (cosim.Halt is { } halt)
                {
                    // Parado por el depurador: lo pedido no se acumula (al seguir, el mundo no corre para alcanzarlo) y la instantánea
                    // es la del instante de la parada, no la del final de la fase W (una corrida por delante).
                    _cosimUntil = _world.NowNs;
                    haltNow = halt;
                }
            }
            else
                for (int i = 0; i < steps && found is null && (i % 64 != 63 || Stopwatch.GetTimestamp() < deadline); i++) StepOnce(Step);
            if (found is not null)
            {
                _short = found;
                _running = false;
                foreach (var w in PartFailures.Check(_circuit, catalog, sim, BranchCurrents.Pins(_circuit, catalog, sim))) _failures.TryAdd((w.Code, w.ComponentId, w.PinId), w);
                return _snapshot = before with { Fault = found, Warnings = [.. before.Warnings, .. _failures.Values.Where(w => !before.Warnings.Contains(w)), .. MicroWarnings()] };
            }
            // shortcut: el límite de corriente del operacional se mira al final de cada tramo (50 ms), no en cada paso; un pico más corto no se avisa.
            foreach (var (reference, e) in sim.Elements)
                if (e is OpAmp opAmp)
                    foreach (string pin in opAmp.LimitedOutputs()) _limited.Add((reference, pin));
            var pins = BranchCurrents.Pins(_circuit, catalog, sim);
            foreach (var w in PartFailures.Check(_circuit, catalog, sim, pins)) _failures.TryAdd((w.Code, w.ComponentId, w.PinId), w);
            var snapshot = Capture(sim, converged) with { PinCurrents = pins, BoardLeds = _ports.Where(p => p.BoardLedOn).Select(p => p.Reference).ToHashSet(), Warnings = [.. _watches.Where(w => w.Peak is not null).Select(w =>
                new CircuitWarning("SOBRETENSION_PIN", w.Pin.Component, $"El pin {w.Pin.Pin} de {w.Pin.Component} admite {w.Max:0.#} V y en marcha recibe {w.Peak:0.#} V: el diodo de protección del pin conduce y lo quema. Baja la tensión con un divisor (por ejemplo 10 kΩ y 20 kΩ) o un conversor de nivel", Severity.Error, w.Pin.Pin)),
                .. _failures.Values,
                .. _limited.Select(l => new CircuitWarning("SOBRECORRIENTE_SALIDA", l.Reference, $"La salida {l.Pin} de {l.Reference} llegó en marcha a su corriente de cortocircuito: el circuito le pide más de lo que da", Severity.Error, l.Pin)),
                .. MicroWarnings()] };
            return _snapshot = haltNow is { } h ? AtHalt(snapshot, h) : snapshot;
        }
    }

    /// <summary>
    /// Lo que dicen los micros emulados: un micro caído en rojo («El micro U1 se cerró (código 3)», con la cola de su salida de
    /// errores) y los avisos de su frontera (pines, bus I²C, modo fino), cada uno una vez.
    /// </summary>
    private IEnumerable<CircuitWarning> MicroWarnings()
    {
        if (_cosim is not { } cosim) yield break;
        foreach (var f in cosim.Faults)
        {
            string text = f.Detail is { Length: > 0 } d ? $"{f.Message}: {d}" : f.Message;
            yield return f.Kind == McuFaultKind.StartFailed
                ? new CircuitWarning("MICRO_SIN_ABRIR", f.Reference ?? "", text, Severity.Error)
                : new CircuitWarning("MICRO_CERRADO", f.Reference ?? "", text, Severity.Error);
        }
        foreach (var p in _ports)
        {
            foreach (string w in p.Warnings) yield return new CircuitWarning("MICRO_FRONTERA", p.Reference, w, Severity.Warning);
            foreach (string w in p.I2c?.Warnings ?? []) yield return new CircuitWarning("MICRO_BUS", p.Reference, w, Severity.Error);
        }
        foreach (string w in cosim.Warnings) yield return new CircuitWarning("MICRO_AVISO", "", w, Severity.Warning);
    }

    /// <summary>El nodo de un pin; con la simulación en marcha sale de la última instantánea, sin esperar al hilo de la simulación.</summary>
    public int? Node(PinRef pin)
    {
        if (_snapshot is { } snap) return snap.Nodes.TryNode(pin, out int node) ? node : null;
        lock (_gate) return Ensure().Nodes.TryNode(pin, out int n) ? n : null;
    }

    public Measurement Measure(int a, int b)
    {
        lock (_gate)
        {
            var sim = Ensure();
            double? amps = null;
            int branches = 0;
            foreach (var e in sim.Simulator.Elements)
            {
                if (e.Nodes.Length != 2 || e.Nodes[0] == e.Nodes[1]) continue;
                if (e.Nodes[0] == a && e.Nodes[1] == b) { amps = e.Current; branches++; }
                else if (e.Nodes[0] == b && e.Nodes[1] == a) { amps = -e.Current; branches++; }
            }
            double? volts = Snapshot is { } s ? s.Voltage(a) - s.Voltage(b) : null;
            double? ohms = _running ? null : sim.Simulator.MeasureResistance(a, b);
            // Reproduciendo una toma, la corriente de la pieza entre las puntas sería la de la simulación parada, no la grabada.
            return new Measurement(volts, branches == 1 && !Replaying ? amps : null, ohms, branches > 1);
        }
    }

    /// <summary>Por debajo de esta resistencia el modo continuidad pita.</summary>
    public const double ContinuityOhms = 50;
    public const string DisconnectPower = "desconecta la alimentación";

    /// <summary>Ventana del multímetro: la tensión entre las puntas en los últimos 2000 pasos (0,2 s con el paso de fábrica), para V~, V⎓ media y Hz.</summary>
    public ScopeBuffer Meter { get; } = new(1, 2000);
    private (int A, int B)? _meter;

    /// <summary>
    /// Multímetro entre dos nodos. V⎓ es la media de la ventana (la instantánea si aún no hay ventana) y V~ el valor eficaz de la parte
    /// alterna; Hz, la frecuencia de esa tensión. Ω y continuidad miden con las fuentes apagadas: en pausa siempre, y corriendo solo si
    /// el tramo no cuelga de ninguna fuente y está sin tensión ni corriente; si no, el texto pide desconectar la alimentación. A es la corriente de la única pieza de
    /// dos patas entre las puntas (para medir en serie con un pin o un cable, <see cref="ReadAmps(PinRef)"/>). La ventana empieza a grabarse con
    /// la primera lectura entre esas puntas.
    /// </summary>
    public MeterReading Read(MeterFunction mode, int a, int b)
    {
        lock (_gate)
        {
            var sim = Ensure();
            if (_meter != (a, b)) { _meter = (a, b); Meter.Clear(); }
            // Con el micro parado por el depurador, la ventana acaba en el instante de la parada.
            // Reproduciendo una toma, el multímetro lee lo grabado en el instante (la ventana es de la simulación parada).
            var window = Replaying ? null : ScopeTrace.Measure(Meter.Snapshot([0], _snapshot?.Halt?.SamplesAhead ?? 0)[0], Step);
            switch (mode)
            {
                case MeterFunction.VoltsDc:
                    return MeterReading.Of(mode, window?.Vmean ?? (Snapshot is { } s ? s.Voltage(a) - s.Voltage(b) : null), "V");
                case MeterFunction.VoltsAc:
                    return MeterReading.Of(mode, window?.VrmsAc, "V");
                case MeterFunction.Frequency:
                    return MeterReading.Of(mode, window?.FrequencyHz, "Hz");
                case MeterFunction.Amps:
                    var legacy = Measure(a, b);
                    return legacy.SeveralBranches ? new MeterReading(mode, null, "varias ramas") : MeterReading.Of(mode, legacy.Amps, "A");
                default:
                    if (_running && Energized(sim, a, b)) return new MeterReading(mode, null, DisconnectPower);
                    double ohms = sim.Simulator.MeasureResistance(a, b);
                    // Una resistencia negativa es una fuente que quedó viva en el tramo: no hay lectura que dar, ni pitido.
                    if (double.IsNaN(ohms) || ohms < 0) return new MeterReading(mode, null, MeterReading.NoReading);
                    // Por encima de 100 MΩ el óhmetro marca abierto, como uno de mano.
                    double? value = ohms > 1e8 ? double.PositiveInfinity : ohms;
                    return MeterReading.Of(mode, value, "Ω", mode == MeterFunction.Continuity && value < ContinuityOhms);
            }
        }
    }

    /// <summary>Amperímetro en serie con un pin: la corriente que entra al componente por él.</summary>
    public MeterReading ReadAmps(PinRef pin) => MeterReading.Of(MeterFunction.Amps, Snapshot?.PinCurrent(pin), "A");

    /// <summary>Amperímetro en serie con un cable lógico del circuito: la corriente que lo recorre de A a B.</summary>
    public MeterReading ReadAmps(string wireId)
    {
        lock (_gate)
        {
            double? amps = Snapshot is { } s && BranchCurrents.Wires(_circuit, catalog, s.PinCurrents).TryGetValue(wireId, out double i) ? i : null;
            return MeterReading.Of(MeterFunction.Amps, amps, "A");
        }
    }

    /// <summary>
    /// El tramo entre a y b tiene tensión, pasa corriente por alguna pieza que toca sus extremos o cuelga, por las piezas que sean, de
    /// una fuente: un óhmetro real daría una lectura falsa. Lo de la fuente no mira el instante: un pulso en su semiperiodo bajo o un
    /// LED que parpadea darían lectura a ratos.
    /// </summary>
    private bool Energized(CircuitSimulation sim, int a, int b)
    {
        if (_snapshot is null) return false;
        if (Math.Abs(sim.Simulator.Voltage(a, b)) > 1e-3) return true;
        var islands = new Nets.UnionFind<int>();
        foreach (var e in sim.Simulator.Elements)
        {
            if (Math.Abs(e.Current) > 1e-6 && (Array.IndexOf(e.Nodes, a) >= 0 || Array.IndexOf(e.Nodes, b) >= 0)) return true;
            foreach (int node in e.Nodes) islands.Union(e.Nodes[0], node);
        }
        return sim.Simulator.Elements.Any(e => e is VoltageSource and not Ammeter or CurrentSource && (islands.Same(e.Nodes[0], a) || islands.Same(e.Nodes[0], b)));
    }

    public void Dispose()
    {
        Pause();
        lock (_gate) CloseMicros();
    }

    private CircuitSimulation Ensure()
    {
        if (_sim is null)
        {
            var emulated = Micros?.Emulated(_circuit, catalog) ?? new HashSet<string>();
            _sim = CircuitAnalysis.Simulation(_circuit, catalog, emulated);
            ApplyRadio(_sim.Devices.Radio);
            Rebuilds++;
            if (emulated.Count > 0) OpenMicros(_sim, emulated);
            _emulated = emulated.ToDictionary(r => r, UartsOf);
            _limited.Clear();
            _failures.Clear();
            _guard = new ShortGuard(_circuit, catalog, _sim);
            _short = ShortGuard.Structural(_circuit, catalog, _sim);
            _emitterOwners.Clear();
            foreach (var entry in _sim.Devices.Entries)
                if (entry.Model is ISoundEmitter emitter) _emitterOwners[emitter] = entry.Component;
            _emitters = [.. _emitterOwners.Keys];
            _audio?.Reset();
            foreach (var (reference, source) in _audioSources)
            {
                source.Rewind();
                if (_sim.Elements.GetValueOrDefault(reference) is IAudioInput input) input.Source = source;
            }
            var nodes = _sim.Nodes;
            _watches = [.. _circuit.Components.SelectMany(c =>
            {
                var def = catalog.Get(c.DefinitionId);
                int ground = def.Pins.FirstOrDefault(p => p.Role == PinRole.Ground) is { } g ? nodes.Node(new(c.Reference, g.Name)) : 0;
                return def.Pins.Where(p => p.MaxVoltage is not null).Select(p => new PinWatch(new(c.Reference, p.Name), nodes.Node(new(c.Reference, p.Name)), ground, p.MaxVoltage!.Value));
            })];
        }
        return _sim;
    }

    private CosimWorldAdapter? _world;
    private ulong _cosimUntil;

    /// <summary>
    /// Espera, sin el candado, a que los micros abiertos estén en su barrera 0: abrir un proceso tarda hasta segundos y la interfaz
    /// no puede quedarse esperando a la simulación mientras tanto.
    /// </summary>
    private void WaitMicros()
    {
        IMcuEngine[] opening;
        lock (_gate)
        {
            Ensure();
            opening = _cosim is { } cosim ? [.. cosim.Micros.Where(m => m.Live).Select(m => m.Engine)] : [];
        }
        foreach (var engine in opening) engine.WaitReady();
    }

    /// <summary>Abre cada micro emulado con su frontera y su bus, en el instante 0 del circuito recién armado (sin esperar a que arranque).</summary>
    private void OpenMicros(CircuitSimulation sim, IReadOnlySet<string> emulated)
    {
        _world = new CosimWorldAdapter((ulong)Math.Round(Step * 1e9));
        _cosim = new CosimCoordinator(_world) { FixedQuantum = FixedMicroQuantum };
        _stepVolts = new StepRing(sim.Nodes.Count);
        _cosim.UartOutput += (reference, uart, bytes) => UartOutput?.Invoke(reference, uart, bytes);
        // El ESP32 lee sus pines de arranque (G0, G2, G4, G5, G12, G15) con la alimentación ya puesta: un paso del MNA antes de abrirlo.
        _physics?.BeforeWorldStep(_world.StepNs, sim);
        sim.Simulator.Step(_world.StepNs * 1e-9);
        _world.NowNs = _world.StepNs;
        _cosimUntil = 0;
        var targets = new List<(string Reference, CircuitMcuPort Port, II2cTarget Target, double MinVdd)>();
        var spiTargets = new List<(CircuitMcuPort Port, ISpiTarget Target)>();
        foreach (var c in _circuit.Components)
        {
            if (!emulated.Contains(c.Reference) || sim.Elements.GetValueOrDefault(c.Reference) is not McuPins) continue;
            IMcuEngine? engine = null;
            try
            {
                var board = catalog.Get(c.DefinitionId);
                engine = Micros!.Open(c.Reference, board);
                var port = new CircuitMcuPort(sim, c.Reference, new I2cBus(sim, _circuit, catalog, c.Reference), mac: engine.Mac, family: McuFamily.Of(board),
                    boardLed: board.Electrical.Mcu?.BuiltinLed, boardLedActiveLow: board.Electrical.Mcu?.BuiltinLedActiveLow ?? false);
                _cosim.Attach(engine, port);
                _ports.Add(port);
                foreach (var target in engine.I2cTargets) targets.Add((c.Reference, port, target, port.Family.MinVdd));
                foreach (var spiTarget in engine.SpiTargets) spiTargets.Add((port, spiTarget));
                // El AVR y el RP2040 maestros esperan a un esclavo que estira SCL; el ESP32 de QEMU, solo con el módulo que lo sabe hacer
                // (parche 0014, «i2cStretch» en su descriptor); el STM32 de Renode no.
                if (port.I2c is { } own)
                {
                    own.MasterWaits = port.Family.I2cMasterWaits;
                    own.MasterCanWait = () => engine.SupportsI2cStretch;
                }
            }
            catch (Exception e)
            {
                // Un descriptor o una frontera que no se puede armar es un error de Unicomp: ese micro queda en rojo y el resto sigue.
                Trace.WriteLine($"Unicomp: no se pudo unir el micro {c.Reference}: {e}");
                _cosim.Reject(c.Reference, e, engine);
            }
        }
        // Los micros que hacen de esclavo I²C (TWAR) están en el bus de los demás: el maestro los encuentra por sus redes de SDA y SCL.
        // Un RP2040 puede ser maestro con un I2C y esclavo con el otro: él mismo está en su bus (un AVR, con una sola TWI, no).
        foreach (var port in _ports)
            if (port.I2c is { } bus)
                bus.Micros = () => targets.Where(t => t.Port != port || t.Port.Family == McuFamily.Rp2040)
                    .Select(t => (t.Reference, t.Port.NodeOf(t.Target.SdaGpio), t.Port.NodeOf(t.Target.SclGpio), t.Port.VddNode, t.Port.GndNode, t.MinVdd, t.Target));
        // SPI entre micros: el maestro avisa de los flancos de los pines que van al CS de un esclavo posible y lo busca en cada byte.
        foreach (var port in _ports)
        {
            port.SpiMicros = () => spiTargets;
            foreach (var (other, target) in spiTargets)
                foreach (int cs in target.CsCandidates) port.AddSpiCsNode(other.NodeOf(cs));
        }
    }

    /// <summary>
    /// Las tensiones de los nodos al final de cada paso de la última corrida (64 pasos como mucho, como la pista analógica): con un
    /// micro parado por el depurador, la instantánea sale del instante de la parada, interpolada entre los dos pasos que lo rodean.
    /// Se rellena sin asignar memoria en el hilo del mundo.
    /// </summary>
    private sealed class StepRing(int nodes)
    {
        public const int Steps = CosimLayout.AnalogMaxSamples;
        public readonly double[] Times = new double[Steps];
        public readonly double[] Volts = new double[Steps * nodes];
        public int Nodes => nodes;
        public int Next, Count;
    }

    private StepRing? _stepVolts;

    private static void RecordStep(StepRing ring, Simulator sim)
    {
        int row = ring.Next;
        ring.Times[row] = sim.Time;
        for (int n = 1; n < ring.Nodes; n++) ring.Volts[row * ring.Nodes + n] = sim.Voltage(n);
        ring.Next = (row + 1) % StepRing.Steps;
        ring.Count = Math.Min(ring.Count + 1, StepRing.Steps);
    }

    /// <summary>La instantánea en el instante de la parada: tensiones interpoladas entre los pasos que lo rodean y el aviso para las vistas.</summary>
    private SimulationSnapshot AtHalt(SimulationSnapshot snapshot, McuHalt halt)
    {
        double at = halt.WorldNs * 1e-9;
        int ahead = (int)Math.Min(int.MaxValue, (_world!.NowNs - Math.Min(halt.WorldNs, _world.NowNs)) / _world.StepNs);
        var info = new DebugHalt(halt.Reference, at, halt.MicroNs, ahead);
        if (_stepVolts is not { Count: > 0 } ring) return snapshot with { Halt = info };
        // Pasos en orden del más viejo al más nuevo; el primero con tiempo ≥ el de la parada y el anterior.
        int oldest = (ring.Next - ring.Count + StepRing.Steps) % StepRing.Steps, after = -1, before = -1;
        for (int i = 0; i < ring.Count; i++)
        {
            int row = (oldest + i) % StepRing.Steps;
            if (ring.Times[row] >= at) { after = row; break; }
            before = row;
        }
        var volts = new double[ring.Nodes];
        if (after < 0) after = before;
        double f = before < 0 || after == before || ring.Times[after] == ring.Times[before] ? 1 : (at - ring.Times[before]) / (ring.Times[after] - ring.Times[before]);
        for (int n = 1; n < ring.Nodes; n++)
        {
            double va = ring.Volts[after * ring.Nodes + n];
            volts[n] = before < 0 ? va : ring.Volts[before * ring.Nodes + n] + f * (va - ring.Volts[before * ring.Nodes + n]);
        }
        return snapshot with { Time = at, NodeVoltages = volts, Halt = info };
    }

    /// <summary>
    /// Los puntos de parada por pin de un micro emulado (bits por GPIO, bajada y subida): paran el micro y el mundo en el instante
    /// del flanco, de entrada o de salida. False si el micro no se emula o su módulo no tiene depurador.
    /// </summary>
    public bool SetPinBreaks(string reference, UInt128 fall, UInt128 rise)
    {
        lock (_gate) return _cosim?.SetPinBreaks(reference, fall, rise) ?? false;
    }

    /// <summary>Pausa el micro emulado (y el mundo) al principio de su próxima corrida, como un punto de parada.</summary>
    public bool RequestBreak(string reference)
    {
        lock (_gate) return _cosim?.RequestBreak(reference) ?? false;
    }

    /// <summary>El micro parado por el depurador según la última instantánea; null si ninguno.</summary>
    public DebugHalt? Halt => _snapshot?.Halt;

    /// <summary>El mundo del coordinador: cada paso lo da <see cref="LiveSimulation.Advance(double)"/> con sus vigilantes (<see cref="Stepper"/>).</summary>
    private sealed class CosimWorldAdapter(ulong stepNs) : ICosimWorld
    {
        public Action<double> Stepper { get; set; } = _ => { };

        public ulong NowNs { get; set; }

        public ulong StepNs => stepNs;

        public void Advance(ulong dtNs)
        {
            Stepper(dtNs * 1e-9);
            NowNs += dtNs;
        }
    }

    private static SimulationSnapshot Capture(CircuitSimulation sim, bool converged)
    {
        var volts = new double[sim.Nodes.Count];
        for (int n = 1; n < volts.Length; n++) volts[n] = sim.Simulator.Voltage(n);
        var currents = new Dictionary<string, double>();
        var leds = new Dictionary<string, LedStatus>();
        var burns = new Dictionary<string, LedBurn>();
        var hot = new HashSet<string>();
        foreach (var (reference, e) in sim.Elements)
        {
            currents[reference] = e.Current;
            if (e is Resistor { Overloaded: true } or Zener { Overloaded: true }) hot.Add(reference);
            if (e is Diode { MaxAmps: > 0 } d)
            {
                float brightness = (float)Math.Clamp(d.Current / d.MaxAmps, 0, 1);
                leds[reference] = new(d.Burnt ? LedState.Burnt : d.Overloaded ? LedState.Overload : brightness >= 0.05f ? LedState.On : LedState.Off, brightness);
                if (d.Burnt) burns[reference] = Burn(sim, d);
            }
            // Los módulos con LEDs dentro (RGB, 7 segmentos, optoacoplador) enseñan el peor de sus diodos.
            else if (e is Composite { Parts.Count: > 0 } comp)
            {
                var ds = comp.Parts.OfType<Diode>().Where(d => d.MaxAmps > 0).ToList();
                if (ds.Count == 0) continue;
                var worst = ds.FirstOrDefault(d => d.Burnt) ?? ds.MaxBy(d => d.Current / d.MaxAmps)!;
                float brightness = (float)Math.Clamp(worst.Current / worst.MaxAmps, 0, 1);
                leds[reference] = new(worst.Burnt ? LedState.Burnt : worst.Overloaded ? LedState.Overload : brightness >= 0.05f ? LedState.On : LedState.Off, brightness);
                if (worst.Burnt) burns[reference] = Burn(sim, worst);
            }
        }
        return new SimulationSnapshot(sim.Simulator.Time, converged, sim.Nodes, volts, currents, leds, burns, hot);
    }

    private static LedBurn Burn(CircuitSimulation sim, Diode diode)
    {
        var parts = Flatten(sim.Simulator.Elements).ToArray();
        var visited = new HashSet<Element> { diode };
        double seriesOhms = 0;
        foreach (int start in diode.Nodes)
        {
            int node = start;
            Element previous = diode;
            while (true)
            {
                var next = parts.Where(e => e != previous && e.Nodes.Contains(node)).ToList();
                if (next.Count != 1 || next[0] is not Resistor resistor || !visited.Add(resistor)) break;
                seriesOhms += Math.Max(resistor.Ohms, 1e-9);
                node = resistor.Nodes[0] == node ? resistor.Nodes[1] : resistor.Nodes[0];
                previous = resistor;
            }
        }
        // Al quemarse: V rama = V LED + I quemado · R serie. La resistencia adicional se redondea después de descontar la existente.
        double branchVolts = diode.BurntVolts + diode.BurntAmps * seriesOhms;
        double more = WarningFixes.MinimumSeriesOhms(branchVolts - diode.MaxAmps * seriesOhms, diode.ForwardVolts, diode.MaxAmps);
        // Con la que falta, la corriente del LED a su Vf.
        double would = (branchVolts - diode.ForwardVolts) / (seriesOhms + more);
        return new LedBurn(diode.BurntAmps, diode.MaxAmps, diode.BurntVolts, more) { SeriesOhms = seriesOhms, WouldAmps = double.IsFinite(would) && would > 0 ? would : 0 };
    }

    private static IEnumerable<Element> Flatten(IEnumerable<Element> elements)
    {
        foreach (var element in elements)
        {
            if (element is Composite composite)
            {
                foreach (var part in Flatten(composite.Parts)) yield return part;
            }
            else yield return element;
        }
    }

    /// <summary>El error que paró el hilo de la simulación (un fallo de Unicomp); null si no hubo. Rearmar lo quita.</summary>
    public Exception? Failure { get; private set; }

    /// <summary>Una excepción en el hilo «Simulación» tumbaría el proceso: se para la simulación y queda el aviso en rojo con la causa.</summary>
    private void Loop()
    {
        try
        {
            LoopCore();
        }
        catch (Exception e)
        {
            Trace.WriteLine($"Unicomp: error interno en la simulación: {e}");
            var warning = new CircuitWarning("SIMULACION_ERROR", "", $"La simulación se paró por un error interno de Unicomp: {e.GetType().Name}: {e.Message}", Severity.Error);
            if (_snapshot is { } snap) _snapshot = snap with { Warnings = [.. snap.Warnings, warning] };
            Failure = e;
            _running = false;
        }
    }

    // Lo que la marcha tiene el candado en cada tramo, como mucho: la interfaz espera eso para leer el osciloscopio.
    private static readonly TimeSpan LoopBudget = TimeSpan.FromMilliseconds(50);

    private void LoopCore()
    {
        var clock = Stopwatch.StartNew();
        double origin = _snapshot?.Time ?? 0;
        while (_running)
        {
            double have = _snapshot?.Time ?? 0, speed = Speed, due = speed > 0 ? origin + clock.Elapsed.TotalSeconds * speed : have + ChunkSeconds;
            // Tras reconstruir (o si no da abasto) el reloj vuelve a la hora simulada en vez de intentar recuperar.
            if (due - have > 0.5 || due < have) { origin = have; clock.Restart(); due = have; }
            if (due - have < 0.005) { Thread.Sleep(5); continue; }
            long started = Stopwatch.GetTimestamp();
            bool cosim = _cosim is not null;
            // Con micros el tramo dura unos 50 ms de pared a la velocidad medida (las corridas no dependen de él): la interfaz espera
            // como mucho eso por el candado, también a ×0,15.
            double chunk = cosim && _speed is { Ratio: > 0 and var ratio } ? Math.Clamp(ratio * ChunkSeconds, Step, ChunkSeconds) : ChunkSeconds;
            Advance(Math.Min(due - have, chunk), LoopBudget);
            // Con micros el hilo va siempre por detrás y volvería a tomar el candado enseguida: la interfaz (estímulos, monitor) no
            // entraría nunca. Un milisegundo entre tramos le deja paso.
            if (cosim) Thread.Sleep(1);
            _slow = Stopwatch.GetElapsedTime(started).TotalMilliseconds > SlowMilliseconds;
        }
    }
}
