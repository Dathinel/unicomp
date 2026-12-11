// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Simulation;
using Unicomp.Core.Sync;
using Unicomp.Core.Warnings;

namespace Unicomp.Core.Editor;

/// <summary>
/// Corto que detuvo la simulación (D-013): el texto para el alumno, los pines por los que pasa la corriente en orden (de donde sale de la
/// fuente a donde vuelve), la pieza o el cable que lo cierra, la corriente que habría (null si no tiene límite: dos fuentes ideales
/// enfrentadas o una fuente con sus dos bornes en la misma red) y el instante simulado en que se detuvo.
/// </summary>
public sealed record ShortCircuit(string Message, IReadOnlyList<PinRef> Path, string Culprit, double? Amps, double Time);

/// <summary>
/// Vigila las salidas de alimentación (fuentes, pines 3V3/5V de un micro, reguladores y buck) en cada paso y detiene la simulación cuando
/// hay un corto: (1) al armar, una fuente con + y − en la misma red o dos fuentes ideales sobre las mismas redes (la matriz no tiene
/// solución); (2) en marcha, un camino sin carga (cables, contactos, transistores, bobinas) por el que pasan 100 mA o más durante tres
/// pasos, o una salida por encima de su límite 20 ms seguidos (10 veces el límite: 2 ms, lo justo para que antes se queme un LED).
/// </summary>
internal sealed class ShortGuard
{
    /// <summary>Lo que da una fuente de laboratorio o una pila sin dato en el catálogo.</summary>
    // shortcut: el catálogo no trae la corriente de cortocircuito de las pilas; 3 A para todas hasta que la traiga electrico.json.
    public const double DefaultSupplyAmps = 3;
    public const double PathAmps = 0.1;
    public const int PathSteps = 3;
    public const double OverloadSeconds = 0.02;
    public const double HardOverloadSeconds = 0.002;

    private sealed class Output(Element element, int @out, int back, double limit, PinRef pin)
    {
        public Element Element => element;
        public int Out => @out;
        public int Back => back;
        public double Limit => limit;
        public PinRef Pin => pin;
        public double Over, Hard;
        public int Path;
    }

    private readonly Circuit.Circuit _circuit;
    private readonly CircuitSimulation _sim;
    private readonly Output[] _outputs;
    private readonly Dictionary<Element, string> _references = [];

    public ShortGuard(Circuit.Circuit circuit, ComponentCatalog catalog, CircuitSimulation sim)
    {
        _circuit = circuit;
        _sim = sim;
        foreach (var (reference, e) in sim.Elements) _references[e] = reference;
        var outputs = new List<Output>();
        foreach (var (pin, source) in sim.Outputs)
        {
            var def = catalog.Get(circuit.Component(pin.Component).DefinitionId);
            double limit = def.Pin(pin.Pin).MaxCurrent ?? (def.Electrical.Model == ElectricalModel.Supply && def.Electrical.MaxCurrent > 0 ? def.Electrical.MaxCurrent : DefaultSupplyAmps);
            outputs.Add(new Output(source, 0, 1, limit, pin));
        }
        foreach (var (reference, e) in sim.Elements)
        {
            if (e is not (Ldo or Buck) || !sim.Terminals.TryGetValue(e, out var at)) continue;
            var def = catalog.Get(circuit.Component(reference).DefinitionId);
            outputs.Add(new Output(e, 2, e is Ldo ? 1 : 3, def.Electrical.MaxCurrent > 0 ? def.Electrical.MaxCurrent : DefaultSupplyAmps, at[2]));
        }
        _outputs = [.. outputs];
    }

    /// <summary>Cortos que se ven sin simular: una fuente con sus bornes en la misma red (por qué cables) o dos fuentes ideales sobre las mismas dos redes.</summary>
    public static ShortCircuit? Structural(Circuit.Circuit circuit, ComponentCatalog catalog, CircuitSimulation sim)
    {
        var sources = sim.Outputs.Select(o => o.Source).Distinct().ToList();
        foreach (var source in sources)
        {
            if (source.Nodes[0] != source.Nodes[1] || !sim.Terminals.TryGetValue(source, out var at)) continue;
            var (path, closers) = Wiring(circuit, catalog, at[0], at[1]);
            string culprit = closers.LastOrDefault() ?? at[0].Component;
            return new ShortCircuit(
                $"Corto: {at[0]} ({Volts(source)}) y {at[1]} (0 V) están en la misma red{By(closers, circuit)}, sin nada que limite la corriente. Quita ese cable o pon la carga entre los dos.",
                path, culprit, null, 0);
        }
        for (int i = 0; i < sources.Count; i++)
            for (int j = i + 1; j < sources.Count; j++)
            {
                var (a, b) = (sources[i], sources[j]);
                bool same = a.Nodes[0] == b.Nodes[0] && a.Nodes[1] == b.Nodes[1], crossed = a.Nodes[0] == b.Nodes[1] && a.Nodes[1] == b.Nodes[0];
                if (!same && !crossed || !sim.Terminals.TryGetValue(a, out var ta) || !sim.Terminals.TryGetValue(b, out var tb)) continue;
                var (path, closers) = Wiring(circuit, catalog, ta[0], same ? tb[0] : tb[1]);
                string culprit = closers.LastOrDefault() ?? tb[0].Component;
                return new ShortCircuit(
                    $"Dos fuentes ideales en paralelo: {ta[0]} ({Volts(a)}) y {tb[0]} ({Volts(b)}) quedan unidas{By(closers, circuit)}; entre ellas la corriente no tendría límite. Alimenta el circuito desde una sola.",
                    [.. path, ta[1], tb[1]], culprit, null, 0);
            }
        return null;
    }

    private static string Volts(VoltageSource source) => Measurement.Format(source.Waveform.Value(0), "V");

    private static string By(List<string> closers, Circuit.Circuit circuit)
    {
        if (closers.Count == 0) return "";
        var wires = closers.Select(id => circuit.Wires.FirstOrDefault(w => w.Id == id) is { } w ? $"el cable {w.Id} ({w.A}–{w.B})" : id);
        return " por " + string.Join(" y ", wires);
    }

    /// <summary>Los pines y cables (o piezas conductoras) que unen a con b dentro de su red, por el camino más corto.</summary>
    private static (List<PinRef> Path, List<string> Closers) Wiring(Circuit.Circuit circuit, ComponentCatalog catalog, PinRef a, PinRef b)
    {
        var identity = new PinIdentity(circuit, catalog);
        var links = new Dictionary<PinRef, List<(PinRef To, string? By)>>();
        void Link(PinRef x, PinRef y, string? by)
        {
            (x, y) = (identity.Of(x), identity.Of(y));
            (links.TryGetValue(x, out var lx) ? lx : links[x] = []).Add((y, by));
            (links.TryGetValue(y, out var ly) ? ly : links[y] = []).Add((x, by));
        }
        foreach (var w in circuit.Wires) Link(w.A, w.B, w.Id);
        foreach (var c in circuit.Components)
        {
            if (catalog.Find(c.DefinitionId) is not { } def) continue;
            foreach (var bond in def.Bonds ?? []) foreach (string name in bond.Skip(1)) Link(new(c.Reference, bond[0]), new(c.Reference, name), null);
            if (def.Electrical.Model == ElectricalModel.Wire) foreach (var p in def.Pins.Skip(1)) Link(new(c.Reference, def.Pins[0].Name), new(c.Reference, p.Name), c.Reference);
        }
        (a, b) = (identity.Of(a), identity.Of(b));
        var from = new Dictionary<PinRef, (PinRef Pin, string? By)> { [a] = (a, null) };
        var queue = new Queue<PinRef>([a]);
        while (queue.Count > 0 && !from.ContainsKey(b))
        {
            var pin = queue.Dequeue();
            foreach (var (to, by) in links.GetValueOrDefault(pin) ?? [])
                if (from.TryAdd(to, (pin, by))) queue.Enqueue(to);
        }
        var path = new List<PinRef>();
        var closers = new List<string>();
        if (!from.ContainsKey(b)) return ([a, b], closers);
        for (var pin = b; ; pin = from[pin].Pin)
        {
            path.Insert(0, pin);
            if (from[pin].By is { } by) closers.Insert(0, by);
            if (pin == a) break;
        }
        return (path, closers);
    }

    /// <summary>Tras un paso aceptado: el corto si alguna salida lo confirma en este paso.</summary>
    public ShortCircuit? Check(double dt)
    {
        foreach (var o in _outputs)
        {
            double amps = Delivered(o);
            bool over = Math.Abs(amps) > o.Limit * 1.001 || o.Element is Ldo { AtLimit: true } or Buck { AtLimit: true };
            o.Over = over ? o.Over + dt : 0;
            o.Hard = Math.Abs(amps) > 10 * o.Limit ? o.Hard + dt : 0;
            var loop = Math.Abs(amps) >= PathAmps ? Loop(o, amps) : null;
            o.Path = loop is { Unloaded: true } ? o.Path + 1 : 0;
            bool overloaded = o.Over >= OverloadSeconds * (1 - 1e-9) || o.Hard >= HardOverloadSeconds * (1 - 1e-9);
            if (o.Path >= PathSteps || overloaded) return Report(o, amps, loop ?? Loop(o, amps), unloaded: o.Path >= PathSteps);
        }
        return null;
    }

    private static double Delivered(Output o) => o.Element.TerminalCurrents() is var t && t.Length > o.Out && t[o.Out] is double i ? -i : 0;

    private sealed record Hop(Element Element, PinRef In, PinRef Out, double Ohms, double Amps);

    private sealed record Route(List<Hop> Hops, bool Unloaded);

    /// <summary>Camino de menor resistencia (|ΔV|/I de cada pieza en este paso) por el que la corriente vuelve a la salida, siguiendo su sentido; null si no hay.</summary>
    private Route? Loop(Output o, double amps)
    {
        int start = o.Element.Nodes[amps >= 0 ? o.Out : o.Back], goal = o.Element.Nodes[amps >= 0 ? o.Back : o.Out];
        var edges = new Dictionary<int, List<(int To, Hop Hop)>>();
        foreach (var (e, at) in _sim.Terminals)
        {
            if (e == o.Element) continue;
            var t = e.TerminalCurrents();
            if (t.Length != at.Length) continue;
            for (int i = 0; i < t.Length; i++)
                for (int j = 0; j < t.Length; j++)
                {
                    if (t[i] is not double ii || t[j] is not double ij || ii <= 1e-3 || ij >= -1e-3 || e.Nodes[i] == e.Nodes[j]) continue;
                    double flow = Math.Min(ii, -ij);
                    double ohms = Math.Abs(_sim.Simulator.Voltage(e.Nodes[i]) - _sim.Simulator.Voltage(e.Nodes[j])) / flow;
                    (edges.TryGetValue(e.Nodes[i], out var list) ? list : edges[e.Nodes[i]] = []).Add((e.Nodes[j], new Hop(e, at[i], at[j], ohms, flow)));
                }
        }
        var best = new Dictionary<int, (double Ohms, int From, Hop? Hop)> { [start] = (0, -1, null) };
        var queue = new PriorityQueue<int, double>();
        queue.Enqueue(start, 0);
        while (queue.TryDequeue(out int node, out double ohms))
        {
            if (ohms > best[node].Ohms) continue;
            if (node == goal) break;
            foreach (var (to, hop) in edges.GetValueOrDefault(node) ?? [])
            {
                double next = ohms + hop.Ohms;
                if (best.TryGetValue(to, out var known) && known.Ohms <= next) continue;
                best[to] = (next, node, hop);
                queue.Enqueue(to, next);
            }
        }
        if (!best.ContainsKey(goal) || goal == start) return null;
        var hops = new List<Hop>();
        for (int node = goal; best[node].Hop is { } hop; node = best[node].From) hops.Insert(0, hop);
        return new Route(hops, hops.All(h => Conductor(h)) && hops.Min(h => h.Amps) >= PathAmps);
    }

    /// <summary>Lo que no es carga: cables, contactos, fusibles, bobinas, el canal de un transistor y otra fuente.</summary>
    private static bool Conductor(Hop hop) => hop.Element switch
    {
        Simulation.Switch or ChangeoverSwitch or Fuse or Inductor or Bjt or Mosfet or VoltageSource => true,
        Relay => !hop.In.Pin.Contains("IN", StringComparison.Ordinal) && !hop.Out.Pin.Contains("IN", StringComparison.Ordinal),
        _ => false,
    };

    private ShortCircuit Report(Output o, double amps, Route? route, bool unloaded)
    {
        var hops = route?.Hops ?? [];
        PinRef from = amps >= 0 ? o.Pin : Back(o), to = amps >= 0 ? Back(o) : o.Pin;
        var path = new List<PinRef> { from };
        foreach (var h in hops) { path.Add(h.In); path.Add(h.Out); }
        path.Add(to);
        string Name(Hop h) => _references.GetValueOrDefault(h.Element) ?? h.In.Component;
        var closer = hops.OrderBy(h => h.Element switch { Simulation.Switch or ChangeoverSwitch or Relay => 0, Bjt or Mosfet => 1, Fuse or Inductor => 2, _ => 3 })
            .ThenBy(h => h.Ohms).FirstOrDefault();
        string culprit = closer is null ? o.Pin.Component : Name(closer);
        string route0 = string.Join(" → ", [from.ToString(), .. hops.Select(h => $"{Name(h)} ({h.In.Pin} → {h.Out.Pin})"), to.ToString()]);
        double vFrom = _sim.Simulator.Voltage(_sim.Nodes.Node(from)), vTo = _sim.Simulator.Voltage(_sim.Nodes.Node(to));
        string time = Measurement.Format(_sim.Simulator.Time, "s");
        string message = unloaded
            ? $"Corto entre {from} ({Measurement.Format(vFrom, "V")}) y {to} ({Measurement.Format(vTo, "V")}): pasan {Measurement.Format(Math.Abs(amps), "A")} por {route0}, sin ninguna carga, y {o.Pin} da como mucho {Measurement.Format(o.Limit, "A")}. Lo cierra {culprit}. La simulación se detuvo a los {time}."
            : $"Sobrecarga de {o.Pin}: " + (Math.Abs(amps) > o.Limit * 1.001
                ? $"el circuito le pide {Measurement.Format(Math.Abs(amps), "A")} y da como mucho {Measurement.Format(o.Limit, "A")}"
                : $"está en su límite de {Measurement.Format(o.Limit, "A")} y el circuito le pide más") + $". La corriente va por {route0}, el camino que menos resiste; lo cierra {culprit}. La simulación se detuvo a los {time}.";
        return new ShortCircuit(message, path, culprit, Math.Abs(amps), _sim.Simulator.Time);
    }

    private PinRef Back(Output o) => _sim.Terminals.TryGetValue(o.Element, out var at) && at.Length > o.Back ? at[o.Back] : o.Pin;
}

/// <summary>
/// Piezas que en marcha pasan de un límite del catálogo, con la causa probable en una frase para un estudiante: tensión inversa de un LED o
/// de un electrolítico, tensión de un condensador, Vgs de un MOSFET, corriente de un transistor o de un pin de un micro, potencia de una
/// resistencia y corriente de un zener. El LED quemado tiene su propio texto (<see cref="LedBurn"/>).
/// </summary>
public static class PartFailures
{
    // shortcut: el catálogo no trae la inversa del LED ni la del electrolítico ni la Vgs; valores típicos de hoja hasta que los traiga electrico.json.
    public const double LedReverseVolts = 5;
    public const double ElectrolyticReverseVolts = 1;
    public const double GateVolts = 20;

    public static IEnumerable<CircuitWarning> Check(Circuit.Circuit circuit, ComponentCatalog catalog, CircuitSimulation sim, IReadOnlyDictionary<PinRef, double> pinCurrents)
    {
        ArgumentNullException.ThrowIfNull(circuit);
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(sim);
        ArgumentNullException.ThrowIfNull(pinCurrents);
        var supplied = sim.Outputs.Select(o => sim.Nodes.Node(o.Pin)).ToHashSet();
        foreach (var c in circuit.Components)
        {
            if (catalog.Find(c.DefinitionId) is not { } def) continue;
            string r = c.Reference;
            var spec = def.Electrical;
            double V(PinDefinition? p) => p is null ? 0 : sim.Simulator.Voltage(sim.Nodes.Node(new(r, p.Name)));
            PinDefinition? Role(PinRole role) => def.Pins.FirstOrDefault(p => p.Role == role);
            PinDefinition? Named(string name) => def.Pins.FirstOrDefault(p => p.Matches(name));
            var element = sim.Elements.GetValueOrDefault(r);
            switch (spec.Model)
            {
                case ElectricalModel.Led when Role(PinRole.Anode) is { } a && Role(PinRole.Cathode) is { } k && V(k) - V(a) > LedReverseVolts + 0.05:
                    yield return Failure("LED_INVERSA", r, $"{r} recibe {Volt(V(k) - V(a))} en inversa y un LED aguanta unos {Volt(LedReverseVolts)}: está al revés; el ánodo (pata larga) va hacia el positivo.");
                    break;
                case ElectricalModel.Capacitor:
                    var plus = Role(PinRole.Positive) ?? def.Pins[0];
                    var minus = Role(PinRole.Negative) ?? def.Pins[^1];
                    double v = V(plus) - V(minus);
                    if (spec.Polarized && -v > ElectrolyticReverseVolts)
                        yield return Failure("ELECTROLITICO_INVERSA", r, $"{r} está al revés: recibe {Volt(-v)} en inversa y un electrolítico aguanta como mucho {Volt(ElectrolyticReverseVolts)}; se hincha y puede reventar. Su pata − (la de la franja) va hacia GND.");
                    else if (spec.MaxVoltage > 0 && Math.Abs(v) > spec.MaxVoltage * 1.001)
                        yield return Failure("SOBRETENSION_CONDENSADOR", r, $"{r} recibe {Volt(Math.Abs(v))} y aguanta {Volt(spec.MaxVoltage)}: usa uno de más tensión.");
                    break;
                case ElectricalModel.Mosfet:
                    double vgs = V(Named("G")) - V(Named("S"));
                    double gate = spec.Param("vgsMax", GateVolts);
                    if (Math.Abs(vgs) > gate)
                        yield return Failure("VGS_MOSFET", r, $"{r} recibe {Volt(Math.Abs(vgs))} entre puerta y fuente y aguanta ±{Volt(gate)}: se perfora el óxido de la puerta. Baja la tensión de puerta con un divisor o un zener.");
                    if (element is not null && spec.MaxCurrent > 0 && Math.Abs(element.Current) > spec.MaxCurrent)
                        yield return Transistor(r, "drenador", Math.Abs(element.Current), spec.MaxCurrent, Named("D") is { } d && supplied.Contains(sim.Nodes.Node(new(r, d.Name))));
                    break;
                case ElectricalModel.Bjt when element is not null && spec.MaxCurrent > 0 && Math.Abs(element.Current) > spec.MaxCurrent:
                    var load = spec.Pnp ? Named("E") : Named("C");
                    yield return Transistor(r, "colector", Math.Abs(element.Current), spec.MaxCurrent, load is not null && supplied.Contains(sim.Nodes.Node(new(r, load.Name))));
                    break;
                case ElectricalModel.Resistor when element is Resistor { Overloaded: true } res:
                    double volts = Math.Abs(res.Current) * res.Ohms;
                    yield return Failure("POTENCIA_RESISTENCIA", r, $"{r} disipa {Measurement.Format(res.Power, "W")} y es de {Measurement.Format(res.MaxWatts, "W")}: se calienta hasta quemarse. Con {Volt(volts)} encima necesita al menos {UnitValue.Format(WarningFixes.MinimumSeriesOhms(volts * volts / res.MaxWatts, 0, 1), "Ω")} o una de más vatios.");
                    break;
                case ElectricalModel.Diode when element is Zener { Overloaded: true } z:
                    yield return Failure("ZENER_SOBRECORRIENTE", r, $"{r} lleva {Measurement.Format(Math.Abs(z.Current), "A")} en inversa con un máximo de {Measurement.Format(z.MaxAmps, "A")}: le falta la resistencia en serie que limita su corriente.");
                    break;
                case ElectricalModel.Microcontroller when spec.MaxCurrent > 0:
                    foreach (var p in def.Pins.Where(p => p.Role is PinRole.Input or PinRole.Output or PinRole.Bidirectional))
                    {
                        if (!pinCurrents.TryGetValue(new(r, p.Name), out double amps) || Math.Abs(amps) <= spec.MaxCurrent * 1.001) continue;
                        double ohms = WarningFixes.MinimumSeriesOhms(spec.Value > 0 ? spec.Value : 3.3, 0, spec.MaxCurrent);
                        yield return Failure("SOBRECORRIENTE_PIN", r, $"El pin {p.Name} de {r} lleva {Measurement.Format(Math.Abs(amps), "A")} y da como mucho {Measurement.Format(spec.MaxCurrent, "A")}: se quema el pin. Pon una resistencia en serie de al menos {UnitValue.Format(ohms, "Ω")} o mueve la carga con un transistor.", p.Name);
                    }
                    break;
                default:
                    break;
            }
        }
    }

    private static CircuitWarning Transistor(string reference, string terminal, double amps, double max, bool unloaded) =>
        Failure("SOBRECORRIENTE_PIEZA", reference, $"{reference} lleva {Measurement.Format(amps, "A")} por el {terminal} y aguanta {Measurement.Format(max, "A")}: " + (unloaded
            ? $"el {terminal} va directo a la alimentación, sin carga que limite la corriente. Pon la carga entre el {terminal} y el positivo."
            : "la carga pide más de lo que aguanta. Usa un transistor de más corriente o reduce la carga."));

    private static CircuitWarning Failure(string code, string reference, string message, string? pin = null) => new(code, reference, message, Severity.Error, pin);

    /// <summary>Tensión con una cifra decimal: «5,0 V».</summary>
    private static string Volt(double volts) => volts.ToString("0.0", CultureInfo.InvariantCulture).Replace('.', ',') + " V";
}
