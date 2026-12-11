// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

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
    /// Corriente (A) que entra al componente por cada pin, la que su elemento selló en ese terminal. Los pines de una pieza sin elemento
    /// valen 0; los de un elemento que no sepa repartir la suya salen por Kirchhoff de su nodo cuando son la única incógnita en él, y si no, no aparecen.
    /// </summary>
    public static Dictionary<PinRef, double> Pins(Circuit.Circuit circuit, ComponentCatalog catalog, CircuitSimulation sim)
    {
        ArgumentNullException.ThrowIfNull(circuit);
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(sim);
        var known = new Dictionary<PinRef, double>();
        var unknown = new HashSet<PinRef>();
        foreach (var c in circuit.Components)
            foreach (var p in catalog.Get(c.DefinitionId).Pins) known[new PinRef(c.Reference, p.Name)] = 0;

        // Cada terminal va al pin que el armado puso en él (también los de las fuentes sin referencia de un micro), no al primero que comparta su nodo.
        foreach (var e in sim.Simulator.Elements)
        {
            if (!sim.Terminals.TryGetValue(e, out var at)) continue;
            var terminals = e.TerminalCurrents();
            if (terminals.Length != at.Length) continue; // un compuesto aún sin armar
            for (int k = 0; k < at.Length; k++)
            {
                if (terminals[k] is double amps) known[at[k]] += amps;
                else unknown.Add(at[k]);
            }
        }

        // Kirchhoff en cada nodo: si solo falta un pin, vale lo que cierra la suma.
        foreach (var node in known.Keys.GroupBy(sim.Nodes.Node).ToList())
        {
            var missing = node.Where(unknown.Contains).ToList();
            if (missing.Count != 1) continue;
            known[missing[0]] = -node.Where(p => p != missing[0]).Sum(p => known[p]);
            unknown.Remove(missing[0]);
        }
        foreach (var pin in unknown) known.Remove(pin);
        return known;
    }

    /// <summary>Corriente (A) de cada cable lógico del Circuit (los que pinta el esquema), positiva de A hacia B. Los cables de un lazo se la reparten como resistencias iguales; uno cuya red tiene pines sin corriente conocida a los dos lados (o en un lazo) no aparece.</summary>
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

    /// <summary>Lo que conduce el puente interno de una pieza frente a un cable (1): la corriente de un lazo se reparte por los cables, no por él.</summary>
    private const double BondConductance = 1e3;

    /// <summary>Árbol de cables de cada red: por la arista que une un subárbol con el resto pasa lo que inyectan los pines del subárbol (o, si ahí hay un pin sin dato, lo contrario de lo que inyecta el resto). Una red con lazos se resuelve en <see cref="Mesh"/>.</summary>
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
            bool loops = false;
            var order = new List<string> { root };
            for (int head = 0; head < order.Count; head++)
            {
                foreach (int i in adjacency[order[head]])
                {
                    string other = edges[i].A == order[head] ? edges[i].B : edges[i].A;
                    if (parent.TryAdd(other, i)) order.Add(other);
                    else if (other != order[head]) loops |= i != parent[order[head]];
                    else if (edges[i].Id is { } same) result.TryAdd(same, 0); // de un punto a sí mismo
                }
            }
            var below = order.ToDictionary(v => v, v => injected.GetValueOrDefault(v));
            var total = (Amps: order.Sum(v => below[v].Amps), Missing: order.Sum(v => below[v].Missing));
            if (loops)
            {
                // Con una incógnita dentro de un lazo no hay reparto que dar: sus cables quedan sin dato.
                if (total.Missing == 0) Mesh(order, edges, injected, result);
                continue;
            }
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

    /// <summary>Red con lazos y sin incógnitas: cada cable es una resistencia igual, la raíz es la referencia y la corriente de un cable sale de la diferencia de potencial entre sus extremos. Dos puentes en paralelo llevan media cada uno.</summary>
    private static void Mesh(List<string> order, List<(string? Id, string A, string B)> edges, Dictionary<string, (double Amps, int Missing)> injected, Dictionary<string, double> result)
    {
        int n = order.Count - 1;
        var index = new Dictionary<string, int>();
        for (int k = 0; k <= n; k++) index[order[k]] = k - 1;
        var matrix = new double[n * n];
        var potential = new double[n];
        for (int k = 0; k < n; k++) potential[k] = injected.GetValueOrDefault(order[k + 1]).Amps;
        foreach (var (id, a, b) in edges)
        {
            if (a == b || !index.TryGetValue(a, out int i) || !index.TryGetValue(b, out int j)) continue;
            double g = id is null ? BondConductance : 1;
            if (i >= 0) matrix[i * n + i] += g;
            if (j >= 0) matrix[j * n + j] += g;
            if (i >= 0 && j >= 0) { matrix[i * n + j] -= g; matrix[j * n + i] -= g; }
        }
        var lu = new DenseLu(n);
        if (!lu.Factor(matrix)) return;
        lu.Solve(potential);
        foreach (var (id, a, b) in edges)
            if (id is not null && a != b && index.TryGetValue(a, out int i) && index.TryGetValue(b, out int j))
                result[id] = (i < 0 ? 0 : potential[i]) - (j < 0 ? 0 : potential[j]);
    }
}
