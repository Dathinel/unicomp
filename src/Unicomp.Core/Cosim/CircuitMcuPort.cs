using System.Globalization;
using Unicomp.Core.Simulation;
using Unicomp.Core.Sync;

namespace Unicomp.Core.Cosim;

/// <summary>
/// La frontera de pines de un ESP32 emulado contra el MNA (§2.4.7). Las salidas del firmware reestampan su <see cref="McuPins"/>;
/// las entradas pasan de tensión a nivel con histéresis (sube por encima de 0,75·VDD, baja por debajo de 0,25·VDD) y cada cambio
/// sale como flanco con el sello del cruce interpolado en el paso, o con el del dispositivo que lo conmutó si el nodo no tiene
/// condensadores (el comparador del KY-024). La pista analógica son las tensiones de las 18 entradas del ADC respecto a la masa
/// del micro. Las llamadas de bus van al <see cref="I2cBus"/>. Los avisos de la frontera quedan en <see cref="Warnings"/>.
/// </summary>
public sealed class CircuitMcuPort : IMcuPort
{
    private static readonly CultureInfo Es = Unicomp.Core.Mechanics.SpanishNumbers.Culture;
    private const double VihRatio = 0.75, VilRatio = 0.25;
    /// <summary>Detector de caída del IDF por omisión (nivel 0). (Verificar con el núcleo 3.3.12.)</summary>
    public const double BrownoutVolts = 2.43;

    private readonly Simulator _sim;
    private readonly Devices.DeviceBank _devices;
    private readonly McuPins _pins;
    private readonly string _reference;
    private readonly int _gnd, _vdd, _en;
    private readonly int[] _index = new int[CosimLayout.Gpios];
    private readonly bool[] _level = new bool[CosimLayout.Gpios + 1];
    private readonly bool[] _sent = new bool[CosimLayout.Gpios + 1];
    private readonly double[] _prev = new double[CosimLayout.Gpios + 1];
    private readonly bool[] _floating = new bool[CosimLayout.Gpios];
    private readonly ulong?[] _pendingEnable = new ulong?[CosimLayout.Gpios];
    // Un aviso por causa (la clave no lleva cifras): una alimentación que oscila actualiza su texto en vez de sumar avisos.
    private readonly List<(string Key, string Text)> _warnings = [];
    private Dictionary<int, (List<ITimedSwitch> Devices, bool Capacitive)>? _timed;
    private readonly Dictionary<int, (double Seconds, int Age)> _deviceSwitch = [];
    private bool _primed;

    public CircuitMcuPort(CircuitSimulation simulation, string reference, I2cBus? i2c = null, string board = "ESP32")
    {
        ArgumentNullException.ThrowIfNull(simulation);
        ArgumentException.ThrowIfNullOrEmpty(reference);
        if (!simulation.Elements.TryGetValue(reference, out var e) || e is not McuPins pins)
            throw new ArgumentException($"{reference} no está emulado en esta simulación.", nameof(reference));
        (_sim, _pins, _reference, I2c, Board, _devices) = (simulation.Simulator, pins, reference, i2c, board, simulation.Devices);
        (_gnd, _vdd, _en) = (pins.Nodes[0], pins.Nodes[1], pins.Nodes[2]);
        Array.Fill(_index, -1);
        for (int i = 0; i < pins.Gpios.Count; i++) _index[pins.Gpios[i]] = i;
        var touched = new Dictionary<int, int>();
        foreach (var el in _sim.Elements)
        {
            if (el == pins) continue;
            foreach (int n in el.Nodes.Distinct()) touched[n] = touched.GetValueOrDefault(n) + 1;
        }
        for (int g = 0; g < CosimLayout.Gpios; g++)
            _floating[g] = _index[g] < 0 || (pins.Nodes[3 + _index[g]] != 0 && !touched.ContainsKey(pins.Nodes[3 + _index[g]]));
        foreach (var (pin, gpio) in new[] { ("TX", 1), ("RX", 3) })
            if (_index[gpio] >= 0 && !_floating[gpio])
                Warn($"{pin} (G{gpio}) de {reference} va al puente USB de la placa (UART0): conectarlo a otra cosa choca con el monitor serie");
        foreach (string flash in new[] { "CLK", "SD0", "SD1", "SD2", "SD3", "CMD" })
            if (simulation.Nodes.TryNode(new Circuit.PinRef(reference, flash), out int n) && touched.ContainsKey(n))
                Warn($"{flash} de {reference} es de la flash (G6–G11): no es del montaje y conectarlo deja al ESP32 sin arrancar");
        // La holgura de lazo rápido (§2.4.4) la declara el modelo que cuelga del GPIO; con varios, la más estricta.
        foreach (var d in _devices.Entries)
        {
            if (d.Model.Info.SlackMicros is not double slack) continue;
            foreach (var p in d.Model.Info.Pins)
                for (int i = 0; i < pins.Gpios.Count; i++)
                    if (pins.Nodes[3 + i] == d.Node(p) && pins.Nodes[3 + i] != 0)
                        Slack[pins.Gpios[i]] = Math.Min(Slack.GetValueOrDefault(pins.Gpios[i], slack), slack);
        }
    }

    public string Board { get; }

    /// <summary>El micro del montaje (U1).</summary>
    public string Reference => _reference;

    public I2cBus? I2c { get; }

    /// <summary>Holguras de lazos rápidos por GPIO (µs): las ponen los modelos con 1-Wire o DHT (F4) o la red (por omisión 20 µs).</summary>
    public Dictionary<int, double> Slack { get; } = [];

    public IReadOnlyList<string> Warnings => [.. _warnings.Select(w => w.Text)];

    /// <summary>Lo que el micro escribió por UART, en orden (uart, bytes) con el instante del mundo.</summary>
    public event Action<ulong, int, uint, ReadOnlyMemory<byte>>? Serial;

    private void Warn(string text) => Warn(text, text);

    private void Warn(string key, string text)
    {
        int i = _warnings.FindIndex(w => w.Key == key);
        if (i >= 0) _warnings[i] = (key, text);
        else _warnings.Add((key, text));
    }

    private double Vdd => _sim.Voltage(_vdd) - _sim.Voltage(_gnd);

    /// <summary>RX0 (G3) sin nada del montaje lo lleva el puente USB de la placa, en reposo alto: no está al aire.</summary>
    private bool UsbRx(int gpio) => gpio == 3 && _floating[3];

    private double PinVolts(int gpio) => _sim.Voltage(_pins.Nodes[3 + _index[gpio]]) - _sim.Voltage(_gnd);

    private void Prime()
    {
        if (_primed) return;
        _primed = true;
        double vdd = Vdd;
        for (int g = 0; g < CosimLayout.Gpios; g++)
        {
            if (_index[g] < 0) continue;
            double v = PinVolts(g);
            (_prev[g], _level[g]) = (v, v >= 0.5 * vdd || UsbRx(g));
            _sent[g] = _level[g];
        }
        double en = _sim.Voltage(_en) - _sim.Voltage(_gnd);
        (_prev[CosimLayout.Gpios], _level[CosimLayout.Gpios]) = (en, en >= 0.5 * vdd);
        _sent[CosimLayout.Gpios] = _level[CosimLayout.Gpios];
    }

    public bool Level(int gpio)
    {
        Prime();
        return gpio == McuEdge.En ? _level[CosimLayout.Gpios] : gpio is >= 0 and < CosimLayout.Gpios && _index[gpio] >= 0 && _level[gpio];
    }

    public void ApplyPinState(ulong worldNs, PinState state)
    {
        int g = state.Gpio, i = _index[g];
        if (i < 0) return;
        var before = _pins.State(i);
        _pins.SetState(i, state);
        if ((state.PullUp || state.PullDown) && CosimLayout.IsInputOnly(g))
            Warn($"G34–G39 no tienen pull-up ni pull-down internos: el de G{g} de {_reference} no hace nada");
        if (state.Mode is PinMode.GpioOutput or PinMode.PeripheralOutput && CosimLayout.IsInputOnly(g))
            Warn($"G{g} de {_reference} es solo de entrada (G34–G39): el programa la pone como salida y en la placa real no saca nada");
        // En salida el micro lee su propio nivel; el mundo solo dice algo si el pin real no lo sigue.
        if (state.Mode is PinMode.GpioOutput or PinMode.PeripheralOutput) _sent[g] = state.Level;
        // Los modelos que escuchan este pin ven el flanco con su instante, aunque el pulso sea más corto que el paso del MNA.
        if (state.Mode == PinMode.GpioOutput && !(state.OpenDrain && state.Level)) _devices.DeliverDrive(_pins.Nodes[3 + i], worldNs * 1e-9, state.Level);
        if (state.InputEnabled && !before.InputEnabled) _pendingEnable[g] = worldNs;
        if (state.InputEnabled && _floating[g] && !UsbRx(g) && !state.PullUp && !state.PullDown && state.Mode == PinMode.Input)
            Warn($"G{g} de {_reference} está al aire: lee 0");
    }

    public void ApplyPwm(ulong worldNs, in PwmDescriptor pwm)
    {
        int i = pwm.Gpio is >= 0 and < CosimLayout.Gpios ? _index[pwm.Gpio] : -1;
        if (i < 0) return;
        _pins.SetPwm(i, pwm.Active ? pwm.Duty : null, pwm.PeriodPs * 1e-12, pwm.HighPs * 1e-12);
        _devices.DeliverPwm(_pins.Nodes[3 + i], worldNs * 1e-9, pwm);
    }

    public void UartTx(ulong worldNs, int uart, uint baud, uint frameNs, ReadOnlySpan<byte> bytes) => Serial?.Invoke(worldNs, uart, baud, bytes.ToArray());

    public void Reset(ulong worldNs, int reason) { }

    public void Notice(ulong worldNs, int code, string text) => Warn($"{_reference}: {text}");

    public void CollectEdges(ulong fromNs, ulong toNs, List<McuEdge> into)
    {
        ArgumentNullException.ThrowIfNull(into);
        Prime();
        _timed ??= TimedNodes();
        foreach (var (node, (devices, _)) in _timed)
            foreach (var d in devices)
                if (d.TryGetSwitch(node, out double sec)) _deviceSwitch[node] = (sec, 0);
        double vdd = Vdd;
        if (vdd < 3.0 && vdd > 0.5) Warn("vdd", string.Create(Es, $"{_reference} funciona con {vdd:0.00} V: por debajo de 3,0 V queda fuera de la hoja del ESP32"));
        int start = into.Count;
        for (int g = 0; g < CosimLayout.Gpios; g++)
        {
            int i = _index[g];
            if (i < 0 || UsbRx(g)) continue;
            Edge(g, _pins.Nodes[3 + i], PinVolts(g), vdd, fromNs, toNs, _pins.State(i).InputEnabled, into);
        }
        // EN: su nivel lógico, y la caída de tensión lo baja como el detector del IDF.
        double en = _sim.Voltage(_en) - _sim.Voltage(_gnd);
        if (vdd < BrownoutVolts) en = 0;
        Edge(CosimLayout.Gpios, _en, en, Math.Max(vdd, BrownoutVolts), fromNs, toNs, true, into);
        // El cambio del dispositivo se ve en la tensión un paso después; pasado eso, ya no es de ningún flanco.
        if (_deviceSwitch.Count > 0)
            foreach (int key in _deviceSwitch.Keys.ToArray())
            {
                var (sec, age) = _deviceSwitch[key];
                if (age >= 2) _deviceSwitch.Remove(key);
                else _deviceSwitch[key] = (sec, age + 1);
            }
        into.Sort(start, into.Count - start, Comparer<McuEdge>.Create((a, b) => a.WorldNs.CompareTo(b.WorldNs)));
    }


    private void Edge(int g, int node, double v, double vdd, ulong from, ulong to, bool inputEnabled, List<McuEdge> into)
    {
        double before = _prev[g];
        _prev[g] = v;
        bool level = v > VihRatio * vdd || (v >= VilRatio * vdd && _level[g]);
        ulong at = from;
        if (level != _level[g])
        {
            _level[g] = level;
            double threshold = (level ? VihRatio : VilRatio) * vdd;
            double f = v != before ? Math.Clamp((threshold - before) / (v - before), 0, 1) : 1;
            at = from + (ulong)Math.Floor(f * (to - from));
            if (_timed is { } t && t.TryGetValue(node, out var dev) && !dev.Capacitive && _deviceSwitch.Remove(node, out var sw))
                at = (ulong)Math.Max(0, Math.Floor(sw.Seconds * 1e9));
        }
        else if (g < CosimLayout.Gpios && _pendingEnable[g] is ulong enabled) at = Math.Max(from, enabled);
        if (g < CosimLayout.Gpios) _pendingEnable[g] = null;
        if (!inputEnabled || _sent[g] == _level[g]) return;
        _sent[g] = _level[g];
        into.Add(new McuEdge(Math.Min(at, to - 1), g == CosimLayout.Gpios ? McuEdge.En : g, _level[g]));
    }

    /// <summary>Los nodos de pines con un dispositivo de salida temporizada y si además cuelga un condensador.</summary>
    private Dictionary<int, (List<ITimedSwitch>, bool)> TimedNodes()
    {
        var all = Flatten(_sim.Elements).ToList();
        var map = new Dictionary<int, (List<ITimedSwitch>, bool)>();
        var nodes = _pins.Nodes.Skip(2).Where(n => n != 0).ToHashSet();
        foreach (int node in nodes)
        {
            var devices = all.OfType<ITimedSwitch>().Where(d => ((Element)d).Nodes.Contains(node)).ToList();
            if (devices.Count == 0) continue;
            map[node] = (devices, all.Any(e => e is Capacitor && e.Nodes.Contains(node)));
        }
        return map;
    }

    private static IEnumerable<Element> Flatten(IEnumerable<Element> elements)
    {
        foreach (var e in elements)
        {
            if (e is Composite c)
                foreach (var p in Flatten(c.Parts)) yield return p;
            else yield return e;
        }
    }

    public void SampleAnalog(Span<int> microvolts)
    {
        for (int row = 0; row < CosimLayout.AnalogPins; row++)
        {
            int g = CosimLayout.AnalogGpios[row];
            int i = _index[g];
            if (i < 0 || (_floating[g] && !_pins.State(i).PullUp && !_pins.State(i).PullDown))
            {
                microvolts[row] = int.MinValue;
                continue;
            }
            microvolts[row] = (int)Math.Clamp(Math.Round(PinVolts(g) * 1e6), int.MinValue + 1, int.MaxValue);
        }
    }

    public double? SlackMicros(int gpio) => Slack.TryGetValue(gpio, out double h) ? h : null;

    public (uint Status, uint Value) ServeCall(ulong worldNs, uint kind, uint a, uint b) =>
        kind == 1 && I2c is not null ? (0u, I2c.Event(worldNs, a, b)) : (1u, 0u);

    public void Detach() => _pins.ResetAll();
}
