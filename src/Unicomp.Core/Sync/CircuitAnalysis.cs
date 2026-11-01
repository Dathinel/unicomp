using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Layout3D;
using Unicomp.Core.Nets;
using Unicomp.Core.Simulation;
using Unicomp.Core.Warnings;

namespace Unicomp.Core.Sync;

/// <summary>Nodo de cada pin del Circuit: 0 la tierra (la red del primer pin Ground), 1.. las demás redes; un pin sin cable es nodo propio.</summary>
public sealed class CircuitNodes
{
    private readonly Dictionary<PinRef, int> _nodes = [];

    public int Count { get; }

    internal CircuitNodes(Circuit.Circuit circuit, ComponentCatalog catalog)
    {
        var uf = new UnionFind<PinRef>();
        PinRef? ground = null;
        foreach (var c in circuit.Components)
        {
            var def = catalog.Get(c.DefinitionId);
            foreach (var p in def.Pins)
            {
                var pin = new PinRef(c.Reference, p.Name);
                uf.Find(pin);
                if (p.Role == PinRole.Ground) ground ??= pin;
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
        if (ground is { } g) byRoot[uf.Find(g)] = 0;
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
            return new ComponentPlacement(c.Reference, def, pins, c.Closed, holes.Count == 0 || AutoPlace3D.CrossesChannel(holes.Values));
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

    /// <summary>Componentes sin modelo eléctrico (None, Module, Microcontroller…) solo aportan sus pines de alimentación como fuentes, y solo si alguno de sus PowerIn cuelga de una red con fuente (D-003).</summary>
    public static CircuitSimulation Simulation(Circuit.Circuit circuit, ComponentCatalog catalog)
    {
        var nodes = Nodes(circuit, catalog);
        var sim = new Simulator(nodes.Count);
        var elements = new Dictionary<string, Element>();
        // shortcut: una cadena (buck → ESP32) solo alimenta si el buck va antes en la lista; si hace falta, iterar hasta que no cambie.
        var powered = circuit.Components.Where(c => catalog.Get(c.DefinitionId).Electrical.Model == ElectricalModel.Supply)
            .SelectMany(c => catalog.Get(c.DefinitionId).Pins.Where(p => p.Role == PinRole.PowerOut).Select(p => nodes.Node(new(c.Reference, p.Name)))).ToHashSet();
        foreach (var c in circuit.Components)
        {
            var def = catalog.Get(c.DefinitionId);
            var e = def.Electrical;
            double value = c.Value ?? e.Value;
            int N(PinDefinition p) => nodes.Node(new(c.Reference, p.Name));
            int ByRole(PinRole role, int fallback) => def.Pins.FirstOrDefault(p => p.Role == role) is { } p ? N(p) : N(def.Pins[fallback]);
            int ByName(string name) => N(def.Pin(name));
            Element? element = e.Model switch
            {
                // shortcut: el catálogo no trae potencia; todas las resistencias se dan por 1/4 W.
                ElectricalModel.Resistor => new Resistor(N(def.Pins[0]), N(def.Pins[1]), value) { MaxWatts = 0.25 },
                ElectricalModel.Capacitor => new Capacitor(N(def.Pins[0]), N(def.Pins[1]), value),
                ElectricalModel.Inductor => new Inductor(N(def.Pins[0]), N(def.Pins[1]), value),
                ElectricalModel.Supply => new VoltageSource(ByRole(PinRole.PowerOut, 0), ByRole(PinRole.Ground, 1), new Dc(value)),
                ElectricalModel.Led => Diode.Led(ByRole(PinRole.Anode, 0), ByRole(PinRole.Cathode, 1), value, e.MaxCurrent),
                ElectricalModel.Diode => new Diode(ByRole(PinRole.Anode, 0), ByRole(PinRole.Cathode, 1)),
                ElectricalModel.Switch => new Switch(N(def.Pins[0]), N(def.Pins.FirstOrDefault(p => N(p) != N(def.Pins[0])) ?? def.Pins[^1]), c.Closed),
                ElectricalModel.Potentiometer => new Potentiometer(N(def.Pins[0]), N(def.Pins[1]), N(def.Pins[2]), value, c.Position ?? 0.5),
                ElectricalModel.Bjt => new Bjt(ByName("C"), ByName("B"), ByName("E"), beta: value > 0 ? value : 100),
                ElectricalModel.Mosfet => new Mosfet(ByName("D"), ByName("G"), ByName("S"), threshold: value > 0 ? value : 2),
                ElectricalModel.Motor => new DcMotor(ByRole(PinRole.Positive, 0), ByRole(PinRole.Negative, 1)),
                ElectricalModel.Fuse => new Fuse(N(def.Pins[0]), N(def.Pins[1]), e.MaxCurrent),
                ElectricalModel.Module when def.IsTwoPinLoad => new Resistor(N(def.Pins[0]), N(def.Pins[1]), e.MaxVoltage / e.MaxCurrent),
                _ => null,
            };
            if (element is not null) elements[c.Reference] = sim.Add(element);
            if (e.Model == ElectricalModel.Supply || def.Pins.FirstOrDefault(p => p.Role == PinRole.Ground) is not { } gnd) continue;
            var inputs = def.Pins.Where(p => p.Role == PinRole.PowerIn).ToList();
            if (inputs.Count > 0 && !inputs.Any(p => powered.Contains(N(p)))) continue;
            foreach (var p in def.Pins)
            {
                if (p.Role != PinRole.PowerOut || p.NominalVoltage is not double v) continue;
                sim.Add(new VoltageSource(N(p), N(gnd), new Dc(v)));
                powered.Add(N(p));
            }
        }
        return new CircuitSimulation(sim, nodes, elements);
    }
}
