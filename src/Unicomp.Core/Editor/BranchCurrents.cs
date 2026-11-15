using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Layout3D;
using Unicomp.Core.Nets;
using Unicomp.Core.Simulation;
using Unicomp.Core.Sync;

namespace Unicomp.Core.Editor;

/// <summary>
/// Corriente de verdad por pin y por cable. La de un pin es la de la rama del elemento que cuelga de él; la de un cable sale de
/// repartir por Kirchhoff esas corrientes sobre el árbol de cables de su red: por un cable pasa lo que inyectan los pines de un
/// lado. El signo es el sentido convencional (del potencial mayor al menor a través de las piezas): en un cable, positiva de A a B.
/// </summary>
public static class BranchCurrents
{
    /// <summary>
    /// Corriente (A) que entra al componente por cada pin. Los pines de una pieza sin elemento valen 0; los de un módulo cuyo reparto
    /// interno no se conoce salen por Kirchhoff de su nodo cuando son la única incógnita en él, y si no, no aparecen.
    /// </summary>
    public static Dictionary<PinRef, double> Pins(Circuit.Circuit circuit, ComponentCatalog catalog, CircuitSimulation sim)
    {
        ArgumentNullException.ThrowIfNull(circuit);
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(sim);
        var known = new Dictionary<PinRef, double>();
        var unknown = new HashSet<PinRef>();
        var pinsOf = new Dictionary<string, List<(PinRef Pin, int Node, bool Input)>>();
        // Fuentes sin referencia propia (las salidas de un micro o de una fuente doble): se reconocen por su par de nodos salida-masa.
        var feeds = new Dictionary<(int, int), Queue<string>>();
        foreach (var c in circuit.Components)
        {
            var def = catalog.Get(c.DefinitionId);
            var pins = def.Pins.Select(p => (Pin: new PinRef(c.Reference, p.Name), Node: sim.Nodes.Node(new(c.Reference, p.Name)), Input: p.Role == PinRole.Input)).ToList();
            pinsOf[c.Reference] = pins;
            foreach (var (pin, _, _) in pins) known[pin] = 0;
            foreach (var o in def.Pins.Where(p => p.Role == PinRole.PowerOut))
                foreach (var g in def.Pins.Where(p => p.Role == PinRole.Ground))
                {
                    var key = (sim.Nodes.Node(new(c.Reference, o.Name)), sim.Nodes.Node(new(c.Reference, g.Name)));
                    if (!feeds.TryGetValue(key, out var queue)) feeds[key] = queue = new Queue<string>();
                    if (!queue.Contains(c.Reference)) queue.Enqueue(c.Reference);
                }
        }

        var owners = sim.Elements.ToDictionary(kv => kv.Value, kv => kv.Key);
        foreach (var e in sim.Simulator.Elements)
        {
            if (owners.TryGetValue(e, out string? reference))
            {
                // Una fuente con referencia ya tiene dueño: no compite por las fuentes anónimas de su mismo par de nodos.
                if (e is VoltageSource && feeds.TryGetValue((e.Nodes[0], e.Nodes[1]), out var named)) feeds[(e.Nodes[0], e.Nodes[1])] = new Queue<string>(named.Where(r => r != reference));
            }
            else
            {
                if (e is not VoltageSource || !feeds.TryGetValue((e.Nodes[0], e.Nodes[1]), out var queue) || queue.Count == 0) continue;
                reference = queue.Count > 1 ? queue.Dequeue() : queue.Peek();
            }
            if (!pinsOf.TryGetValue(reference, out var pins)) continue;
            var terminals = Terminals(e, sim.Simulator);
            var taken = new HashSet<PinRef>();
            for (int k = 0; k < e.Nodes.Length; k++)
            {
                // Dos terminales en el mismo nodo (una resistencia puenteada, la salida de un seguidor unida a su entrada) van a pines distintos, y el de entrada es el último en llevarse la corriente.
                var at = pins.Where(p => p.Node == e.Nodes[k]).OrderBy(p => p.Input).Select(p => p.Pin).ToList();
                if (at.Count == 0) continue;
                var pin = at.FirstOrDefault(p => !taken.Contains(p), at[0]);
                taken.Add(pin);
                if (terminals[k] is double amps) known[pin] += amps;
                else unknown.Add(pin);
            }
        }

        // Kirchhoff en cada nodo: si solo falta un pin, vale lo que cierra la suma.
        foreach (var node in pinsOf.Values.SelectMany(p => p).GroupBy(p => p.Node))
        {
            var missing = node.Where(p => unknown.Contains(p.Pin)).ToList();
            if (missing.Count != 1) continue;
            known[missing[0].Pin] = -node.Where(p => p.Pin != missing[0].Pin).Sum(p => known[p.Pin]);
            unknown.Remove(missing[0].Pin);
        }
        foreach (var pin in unknown) known.Remove(pin);
        return known;
    }

    /// <summary>Corriente que entra al elemento por cada uno de sus nodos; null donde el tipo no deja saberlo desde fuera.</summary>
    private static double?[] Terminals(Element e, Simulator sim)
    {
        int n = e.Nodes.Length;
        if (n == 2) return [e.Current, -e.Current];
        switch (e)
        {
            case Bjt q: return [q.Current, q.BaseCurrent, -(q.Current + q.BaseCurrent)];
            case Mosfet: return [e.Current, 0, -e.Current];
            case Potentiometer p:
                double b = sim.Voltage(p.Nodes[2], p.Nodes[1]) / Math.Max(p.Ohms * (1 - p.Position), 1e-3);
                return [p.Current, -(p.Current + b), b];
            case Vcvs or Vccs or OpAmpGm: return [e.Current, -e.Current, 0, 0];
            case Composite composite:
                var sum = new double?[n];
                Array.Fill(sum, 0);
                var open = new bool[n];
                foreach (var part in composite.Parts)
                {
                    var inner = Terminals(part, sim);
                    for (int k = 0; k < inner.Length; k++)
                    {
                        int at = Array.IndexOf(e.Nodes, part.Nodes[k]);
                        if (at < 0) continue; // nodo interno
                        if (inner[k] is double amps) sum[at] += amps; else open[at] = true;
                    }
                }
                for (int k = 0; k < n; k++) if (open[k]) sum[k] = null;
                return sum;
            default: return new double?[n];
        }
    }

    /// <summary>Corriente (A) de cada cable lógico del Circuit (los que pinta el esquema), positiva de A hacia B. Un cable que cierra un lazo de cables no lleva nada; uno cuya red tiene pines sin corriente conocida a los dos lados no aparece.</summary>
    public static Dictionary<string, double> Wires(Circuit.Circuit circuit, ComponentCatalog catalog, IReadOnlyDictionary<PinRef, double> pins)
    {
        ArgumentNullException.ThrowIfNull(circuit);
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(pins);
        var definitions = Definitions(circuit, catalog);
        string? Key(PinRef pin) => definitions.TryGetValue(pin.Component, out var def) && def.Pins.FirstOrDefault(p => p.Matches(pin.Pin)) is { } p ? $"{pin.Component}.{p.Name}" : null;
        var edges = new List<(string? Id, string A, string B)>();
        foreach (var w in circuit.Wires)
            if (Key(w.A) is { } a && Key(w.B) is { } b) edges.Add((w.Id, a, b));
        return Solve(edges, definitions, pin => pin.ToString(), pins);
    }

    /// <summary>Corriente (A) de cada cable físico del montaje 3D, positiva de A hacia B: los huecos de una misma tira son un solo punto y cada pata inyecta en la tira donde está clavada.</summary>
    public static Dictionary<string, double> Wires(Circuit.Circuit circuit, Layout3D.Layout3D layout, ComponentCatalog catalog, IReadOnlyDictionary<PinRef, double> pins)
    {
        ArgumentNullException.ThrowIfNull(circuit);
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(pins);
        var board = layout.NewBoard();
        var strips = new Dictionary<PinRef, string>();
        foreach (var p in layout.Placements)
            foreach (var (pin, hole) in AutoPlace3D.PinHoles(board, p, circuit, catalog))
                if (board!.IsValid(hole)) strips[new PinRef(p.Reference, pin)] = "net" + board.NetOf(hole);
        string OfPin(PinRef pin) => strips.TryGetValue(pin, out var strip) ? strip : pin.ToString();
        string? Key(Terminal t) => t.Pin is { } pin ? OfPin(pin) : board is not null && t.Hole is { } hole && board.IsValid(hole) ? "net" + board.NetOf(hole) : null;
        var edges = new List<(string? Id, string A, string B)>();
        foreach (var w in layout.Wires)
            if (Key(w.A) is { } a && Key(w.B) is { } b) edges.Add((w.Id, a, b));
        return Solve(edges, Definitions(circuit, catalog), OfPin, pins);
    }

    private static Dictionary<string, ComponentDefinition> Definitions(Circuit.Circuit circuit, ComponentCatalog catalog)
    {
        var definitions = new Dictionary<string, ComponentDefinition>();
        foreach (var c in circuit.Components)
            if (catalog.Find(c.DefinitionId) is { } def) definitions[c.Reference] = def;
        return definitions;
    }

    /// <summary>Árbol de cables de cada red: por la arista que une un subárbol con el resto pasa lo que inyectan los pines del subárbol (o, si ahí hay un pin sin dato, lo contrario de lo que inyecta el resto).</summary>
    private static Dictionary<string, double> Solve(List<(string? Id, string A, string B)> edges, Dictionary<string, ComponentDefinition> definitions,
        Func<PinRef, string> vertexOf, IReadOnlyDictionary<PinRef, double> pins)
    {
        var injected = new Dictionary<string, (double Amps, int Missing)>();
        foreach (var (reference, def) in definitions)
        {
            foreach (var p in def.Pins)
            {
                var pin = new PinRef(reference, p.Name);
                string v = vertexOf(pin);
                var (amps, missing) = injected.GetValueOrDefault(v);
                // Lo que entra al componente por el pin sale de la red por ahí.
                injected[v] = pins.TryGetValue(pin, out double i) ? (amps - i, missing) : (amps, missing + 1);
            }
            // Pines unidos por dentro (las patas de un pulsador, un puente): la corriente puede cruzar la pieza de una pata a otra.
            IEnumerable<IReadOnlyList<string>> bonds = def.Electrical.Model == ElectricalModel.Wire ? [[.. def.Pins.Select(p => p.Name)]] : def.Bonds ?? [];
            foreach (var bond in bonds)
                foreach (string name in bond.Skip(1))
                    edges.Add((null, vertexOf(new PinRef(reference, bond[0])), vertexOf(new PinRef(reference, name))));
        }

        var adjacency = new Dictionary<string, List<int>>();
        for (int i = 0; i < edges.Count; i++)
        {
            foreach (string v in new[] { edges[i].A, edges[i].B })
            {
                if (!adjacency.TryGetValue(v, out var list)) adjacency[v] = list = [];
                list.Add(i);
            }
        }

        var result = new Dictionary<string, double>();
        var parent = new Dictionary<string, int>();
        foreach (string root in adjacency.Keys)
        {
            if (parent.ContainsKey(root)) continue;
            parent[root] = -1;
            var order = new List<string> { root };
            for (int head = 0; head < order.Count; head++)
            {
                foreach (int i in adjacency[order[head]])
                {
                    string other = edges[i].A == order[head] ? edges[i].B : edges[i].A;
                    if (parent.TryAdd(other, i)) order.Add(other);
                    else if (i != parent[order[head]] && edges[i].Id is { } loop) result.TryAdd(loop, 0);
                }
            }
            var below = order.ToDictionary(v => v, v => injected.GetValueOrDefault(v));
            var total = (Amps: order.Sum(v => below[v].Amps), Missing: order.Sum(v => below[v].Missing));
            for (int k = order.Count - 1; k > 0; k--)
            {
                string v = order[k];
                var (id, a, b) = edges[parent[v]];
                string up = a == v ? b : a;
                var sub = below[v];
                below[up] = (below[up].Amps + sub.Amps, below[up].Missing + sub.Missing);
                if (id is null) continue;
                double? toParent = sub.Missing == 0 ? sub.Amps : total.Missing == sub.Missing ? -(total.Amps - sub.Amps) : null;
                if (toParent is double amps) result[id] = a == v ? amps : -amps;
                else result.Remove(id);
            }
        }
        return result;
    }
}
