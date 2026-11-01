using System.Diagnostics;
using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Simulation;
using Unicomp.Core.Sync;

namespace Unicomp.Core.Editor;

public enum LedState { Off, On, Overload }

/// <summary>Estado de un LED: encendido a partir del 5 % de su corriente máxima; Brightness 0..1 respecto a esa máxima.</summary>
public readonly record struct LedStatus(LedState State, float Brightness);

/// <summary>Instantánea inmutable de un paso: tensión por nodo, corriente por componente y estado de cada LED.</summary>
public sealed record SimulationSnapshot(double Time, bool Converged, CircuitNodes Nodes, IReadOnlyList<double> NodeVoltages,
    IReadOnlyDictionary<string, double> Currents, IReadOnlyDictionary<string, LedStatus> Leds)
{
    public double Voltage(int node) => node == 0 ? 0 : NodeVoltages[node];
    public double? Voltage(PinRef pin) => Nodes.TryNode(pin, out int n) ? Voltage(n) : null;
    public double Current(string reference) => Currents.GetValueOrDefault(reference);
}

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

/// <summary>Simulación en vivo: reconstruye el Simulator cuando cambia el Circuit y avanza con paso fijo en un hilo aparte; la UI lee <see cref="Snapshot"/>.</summary>
public sealed class LiveSimulation(ComponentCatalog catalog) : IDisposable
{
    public const double StepSeconds = 1e-4;
    private const double ChunkSeconds = 0.05;
    private readonly object _gate = new();
    private Circuit.Circuit _circuit = new();
    private CircuitSimulation? _sim;
    private Thread? _thread;
    private volatile bool _running;
    private volatile SimulationSnapshot? _snapshot;

    public bool Running => _running;
    public SimulationSnapshot? Snapshot => _snapshot;

    /// <summary>El Circuit cambió: la próxima vez se simula desde cero con una copia, para que las ediciones no toquen lo que lee el hilo.</summary>
    public void Set(Circuit.Circuit circuit)
    {
        ArgumentNullException.ThrowIfNull(circuit);
        var copy = circuit.Copy();
        lock (_gate) { _circuit = copy; _sim = null; _snapshot = null; }
    }

    public void Reset() => Set(_circuit);

    public void Run()
    {
        if (_running) return;
        _running = true;
        _thread = new Thread(Loop) { IsBackground = true, Name = "Simulación" };
        _thread.Start();
    }

    public void Pause()
    {
        _running = false;
        _thread?.Join();
        _thread = null;
    }

    /// <summary>Avanza de forma síncrona (pruebas y autoprueba) y devuelve la instantánea.</summary>
    public SimulationSnapshot Advance(double seconds)
    {
        lock (_gate)
        {
            var sim = Ensure();
            int steps = Math.Max(1, (int)Math.Round(seconds / StepSeconds));
            bool converged = true;
            for (int i = 0; i < steps; i++) { sim.Simulator.Step(StepSeconds); converged &= sim.Simulator.Converged; }
            return _snapshot = Capture(sim, converged);
        }
    }

    public int? Node(PinRef pin)
    {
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
            double? volts = _snapshot is { } s ? s.Voltage(a) - s.Voltage(b) : null;
            double? ohms = _running ? null : sim.Simulator.MeasureResistance(a, b);
            return new Measurement(volts, branches == 1 ? amps : null, ohms, branches > 1);
        }
    }

    public void Dispose() => Pause();

    private CircuitSimulation Ensure() => _sim ??= CircuitAnalysis.Simulation(_circuit, catalog);

    private static SimulationSnapshot Capture(CircuitSimulation sim, bool converged)
    {
        var volts = new double[sim.Nodes.Count];
        for (int n = 1; n < volts.Length; n++) volts[n] = sim.Simulator.Voltage(n);
        var currents = new Dictionary<string, double>();
        var leds = new Dictionary<string, LedStatus>();
        foreach (var (reference, e) in sim.Elements)
        {
            currents[reference] = e.Current;
            if (e is Diode { MaxAmps: > 0 } d)
            {
                float brightness = (float)Math.Clamp(d.Current / d.MaxAmps, 0, 1);
                leds[reference] = new(d.Overloaded ? LedState.Overload : brightness >= 0.05f ? LedState.On : LedState.Off, brightness);
            }
        }
        return new SimulationSnapshot(sim.Simulator.Time, converged, sim.Nodes, volts, currents, leds);
    }

    private void Loop()
    {
        var clock = Stopwatch.StartNew();
        double origin = _snapshot?.Time ?? 0;
        while (_running)
        {
            double have = _snapshot?.Time ?? 0, due = origin + clock.Elapsed.TotalSeconds;
            // Tras reconstruir (o si no da abasto) el reloj vuelve a la hora simulada en vez de intentar recuperar.
            if (due - have > 0.5 || due < have) { origin = have; clock.Restart(); due = have; }
            if (due - have < 0.005) { Thread.Sleep(5); continue; }
            Advance(Math.Min(due - have, ChunkSeconds));
        }
    }
}
