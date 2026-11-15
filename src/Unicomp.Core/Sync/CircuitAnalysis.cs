using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Layout3D;
using Unicomp.Core.Nets;
using Unicomp.Core.Simulation;
using Unicomp.Core.Warnings;

namespace Unicomp.Core.Sync;

/// <summary>Nodo de cada pin del Circuit: 0 la tierra (primero la de una fuente; si no hay, el primer Ground), 1.. las demás redes; un pin sin cable es nodo propio.</summary>
public sealed class CircuitNodes
{
    private readonly Dictionary<PinRef, int> _nodes = [];

    public int Count { get; }

    internal CircuitNodes(Circuit.Circuit circuit, ComponentCatalog catalog)
    {
        var uf = new UnionFind<PinRef>();
        PinRef? ground = null;
        PinRef? supplyGround = null;
        foreach (var c in circuit.Components)
        {
            var def = catalog.Get(c.DefinitionId);
            foreach (var p in def.Pins)
            {
                var pin = new PinRef(c.Reference, p.Name);
                uf.Find(pin);
                if (p.Role == PinRole.Ground) ground ??= pin;
                if (p.Role == PinRole.Ground && def.Electrical.Model == ElectricalModel.Supply) supplyGround ??= pin;
                // Los alias (anodo → A) y los conductores de ~0 Ω comparten nodo con su pin.
                foreach (var alias in p.Aliases ?? []) uf.Union(pin, new PinRef(c.Reference, alias));
                if (def.Electrical.Model == ElectricalModel.Wire) uf.Union(pin, new PinRef(c.Reference, def.Pins[0].Name));
            }
            foreach (var bond in def.Bonds ?? [])
                foreach (var name in bond) uf.Union(new PinRef(c.Reference, bond[0]), new PinRef(c.Reference, name));
        }
        foreach (var w in circuit.Wires) uf.Union(w.A, w.B);
        int next = 1;
        var byRoot = new Dictionary<PinRef, int>();
        // La referencia debe estar en el circuito alimentado, aunque antes se haya colocado un módulo al aire.
        if ((supplyGround ?? ground) is { } g) byRoot[uf.Find(g)] = 0;
        foreach (var group in uf.Groups())
        {
            var root = uf.Find(group[0]);
            if (!byRoot.TryGetValue(root, out int n)) byRoot[root] = n = next++;
            foreach (var pin in group) _nodes[pin] = n;
        }
        Count = next; // sin pin Ground el nodo 0 queda sin usar
    }

    public int Node(PinRef pin) => _nodes.TryGetValue(pin, out int n) ? n : throw new KeyNotFoundException($"{pin} no está en el circuito.");

    public bool TryNode(PinRef pin, out int node) => _nodes.TryGetValue(pin, out node);
}

/// <summary>Simulador montado desde un Circuit, con el elemento de cada referencia (R1 → Resistor).</summary>
public sealed record CircuitSimulation(Simulator Simulator, CircuitNodes Nodes, IReadOnlyDictionary<string, Element> Elements);

/// <summary>Del Circuit (D-001) a las reglas de avisos y al simulador: nodos desde las redes, elementos desde el modelo eléctrico del catálogo.</summary>
public static class CircuitAnalysis
{
    public static CircuitNodes Nodes(Circuit.Circuit circuit, ComponentCatalog catalog) => new(circuit, catalog);

    /// <summary>Con el Layout3D, un pin de la huella está metido si cae en un hueco real y un DIP cruza el canal si tiene huecos a los dos lados; sin él, todo se da por bien montado.</summary>
    public static List<CircuitWarning> Warnings(Circuit.Circuit circuit, ComponentCatalog catalog, Layout3D.Layout3D? layout = null)
    {
        var nodes = Nodes(circuit, catalog);
        var board = layout?.NewBoard();
        var placements = circuit.Components.Select(c =>
        {
            var def = catalog.Get(c.DefinitionId);
            Dictionary<string, Hole> holes = layout?.PlacementOf(c.Reference) is { } p ? AutoPlace3D.PinHoles(board, p, def, c.LegSpan).ToDictionary(x => x.Pin, x => x.Hole) : [];
            var pins = def.Pins.Select(p => new PinPlacement(p.Name, nodes.Node(new(c.Reference, p.Name)), !holes.TryGetValue(p.Name, out var h) || board!.IsValid(h))).ToList();
            return new ComponentPlacement(c.Reference, def, pins, c.Closed, holes.Count == 0 || AutoPlace3D.CrossesChannel(holes.Values),
                def.Electrical.Model == ElectricalModel.Supply ? c.Value : c.Value ?? def.Electrical.Value);
        }).ToList();
        var warnings = WarningRules.Check(placements);
        if (layout is null) return warnings;
        // Convención de colores (WireColorPolicy): un cable rojo que acaba en tierra.
        var nets = AutoPlace3D.Nets(circuit, layout, catalog);
        foreach (var w in layout.Wires)
        {
            var roles = nets.PinsOf(w.A).Select(p => catalog.Get(circuit.Component(p.Component).DefinitionId).Pin(p.Pin).Role);
            if (Editor.WireColorPolicy.Mismatch(w.Color, roles) is { } message) warnings.Add(new CircuitWarning(Editor.WireColorPolicy.Code, w.Id, message, Severity.Warning));
        }
        return warnings;
    }

    /// <summary>Componentes sin modelo eléctrico (None, Module, Microcontroller…) solo aportan sus pines de alimentación como fuentes, y solo si alguno de sus PowerIn cuelga de una red con fuente (D-003). La fuente crea una fuente por cada salida con su tierra, y los emisores se resuelven en punto fijo (A8/M2). Un Module con behavior marca igual su salida como alimentada para el punto fijo, pero no recibe la fuente rígida: su propio elemento ya estampa el regulador/driver.</summary>
    public static CircuitSimulation Simulation(Circuit.Circuit circuit, ComponentCatalog catalog)
    {
        var nodes = Nodes(circuit, catalog);
        var sim = new Simulator(nodes.Count);
        var elements = new Dictionary<string, Element>();
        var powered = new HashSet<int>();
        var emitters = new List<(ComponentInstance C, List<PinDefinition> Ins, List<PinDefinition> Outs, PinDefinition Gnd, bool Simulated)>();
        var rigid = new Dictionary<(int, int), (VoltageSource Source, double Volts)>();
        // Mismo par de nodos y misma tensión (bonds, un puente, el riel de una GVS): una sola fuente, porque dos ideales en paralelo dejan la matriz singular. A distinta tensión se ponen las dos: no converge y FUENTES_ENFRENTADAS dice por qué.
        VoltageSource Rigid(int plus, int minus, double volts)
        {
            if (rigid.TryGetValue((plus, minus), out var known) && Math.Abs(known.Volts - volts) <= 0.1) return known.Source;
            var source = sim.Add(new VoltageSource(plus, minus, new Dc(volts)));
            rigid.TryAdd((plus, minus), (source, volts));
            return source;
        }
        foreach (var c in circuit.Components)
        {
            var def = catalog.Get(c.DefinitionId);
            var e = def.Electrical;
            double value = c.Value ?? e.Value;
            int N(PinDefinition p) => nodes.Node(new(c.Reference, p.Name));
            int ByRole(PinRole role, int fallback) => def.Pins.FirstOrDefault(p => p.Role == role) is { } p ? N(p) : N(def.Pins[fallback]);
            int ByName(string name) => N(def.Pin(name));
            var grounds = def.Pins.Where(p => p.Role == PinRole.Ground).ToList();
            var outputs = def.Pins.Where(p => p.Role == PinRole.PowerOut).ToList();
            // Una fuente por cada salida, pareada con su tierra por orden; sin pin de masa no hay referencia y FUENTE_SIN_GND lo avisa (M20).
            if (e.Model == ElectricalModel.Supply)
            {
                for (int i = 0; i < outputs.Count && grounds.Count > 0; i++)
                {
                    int plus = N(outputs[i]), minus = N(grounds[Math.Min(i, grounds.Count - 1)]);
                    powered.Add(plus);
                    var source = Rigid(plus, minus, ElectricalValues.OutputVolts(def, outputs[i], c.Value)!.Value);
                    if (i == 0) elements[c.Reference] = source;
                }
                continue;
            }
            Element? element = e.Model switch
            {
                // shortcut: el catálogo no trae potencia; todas las resistencias se dan por 1/4 W.
                ElectricalModel.Resistor => new Resistor(N(def.Pins[0]), N(def.Pins[1]), Math.Max(value, 1e-9)) { MaxWatts = 0.25 },
                ElectricalModel.Capacitor => new Capacitor(N(def.Pins[0]), N(def.Pins[1]), Math.Max(value, 1e-12)),
                ElectricalModel.Inductor => new Inductor(N(def.Pins[0]), N(def.Pins[1]), Math.Max(value, 1e-9)),
                ElectricalModel.Led => Diode.Led(ByRole(PinRole.Anode, 0), ByRole(PinRole.Cathode, 1), Math.Max(value, 0.5), e.MaxCurrent),
                ElectricalModel.Diode when e.Zener => new Zener(ByRole(PinRole.Cathode, 1), ByRole(PinRole.Anode, 0), Math.Max(e.MaxVoltage > 0 ? e.MaxVoltage : value, 0.5)) { MaxAmps = e.MaxCurrent },
                ElectricalModel.Diode => new Diode(ByRole(PinRole.Anode, 0), ByRole(PinRole.Cathode, 1)),
                ElectricalModel.Switch when def.Id == "Interruptor_SPDT_SS12D00" => new ChangeoverSwitch(ByName("2"), ByName("1"), ByName("3"), c.Closed),
                ElectricalModel.Switch => new Switch(N(def.Pins[0]), N(def.Pins.FirstOrDefault(p => N(p) != N(def.Pins[0])) ?? def.Pins[^1]), c.Closed),
                ElectricalModel.Potentiometer => new Potentiometer(N(def.Pins[0]), N(def.Pins[1]), N(def.Pins[2]), Math.Max(value, 1e-3), c.Position ?? 0.5),
                ElectricalModel.Bjt => new Bjt(ByName("C"), ByName("B"), ByName("E"), pnp: e.Pnp, beta: value > 0 ? value : 100),
                ElectricalModel.Mosfet => new Mosfet(ByName("D"), ByName("G"), ByName("S"), pChannel: e.Pnp, threshold: value > 0 ? value : 2),
                // El módulo trae su driver: la bobina cuelga de IN y el contacto sigue a la señal, como en la placa real (M1).
                ElectricalModel.Relay when grounds.Count > 0 => new Relay(ByName("IN"), N(grounds[0]), ByName("COM"), ByName("NO"),
                    contactNc: def.Pins.Any(p => p.Name == "NC") ? ByName("NC") : -1),
                ElectricalModel.Motor => new DcMotor(ByRole(PinRole.Positive, 0), ByRole(PinRole.Negative, 1)),
                ElectricalModel.Fuse => new Fuse(N(def.Pins[0]), N(def.Pins[1]), e.MaxCurrent),
                // El behavior (electrico.json) estampa el modelo real del módulo; un behavior desconocido queda inerte (null).
                ElectricalModel.Module when e.Behavior is not null => ModuleBehaviors.Create(def, ByName, value),
                ElectricalModel.Module when def.IsTwoPinLoad => new Resistor(N(def.Pins[0]), N(def.Pins[1]), e.MaxVoltage / e.MaxCurrent),
                _ => null,
            };
            if (element is not null) elements[c.Reference] = sim.Add(element);
            if (grounds.Count > 0 && outputs.Any(o => o.NominalVoltage is not null))
                emitters.Add((c, def.Pins.Where(p => p.Role == PinRole.PowerIn).ToList(), outputs.Where(o => o.NominalVoltage is not null).ToList(), grounds[0],
                    e.Model == ElectricalModel.Module && e.Behavior is not null));
        }
        // Punto fijo (M2): cada emisor puede alimentar la entrada del siguiente (buck → ESP32); cada uno emite una sola vez, así que termina.
        for (var pending = emitters; pending.Count > 0;)
        {
            var ready = pending.Where(e => e.Ins.Count == 0 || e.Ins.Any(p => powered.Contains(nodes.Node(new(e.C.Reference, p.Name))))).ToList();
            if (ready.Count == 0) break;
            foreach (var e in ready)
                foreach (var o in e.Outs)
                {
                    if (!e.Simulated)
                        Rigid(nodes.Node(new(e.C.Reference, o.Name)), nodes.Node(new(e.C.Reference, e.Gnd.Name)), o.NominalVoltage!.Value);
                    powered.Add(nodes.Node(new(e.C.Reference, o.Name)));
                }
            pending = pending.Where(e => !ready.Contains(e)).ToList();
        }
        return new CircuitSimulation(sim, nodes, elements);
    }

    /// <summary>Aviso degradado cuando el cálculo de avisos falla (M17): mejor un AVISOS_FALLO que una lista vacía en silencio.</summary>
    public static CircuitWarning AnalysisFailed(Exception error) =>
        new("AVISOS_FALLO", "", $"El análisis de avisos falló ({error.GetType().Name}): puede haber problemas sin marcar", Severity.Warning);
}
