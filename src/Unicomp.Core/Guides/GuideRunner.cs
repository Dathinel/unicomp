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
using Unicomp.Core.Sync;
using Unicomp.Core.Warnings;

namespace Unicomp.Core.Guides;

/// <summary>Resultado de comparar el circuito del alumno con la guía: qué paso está hecho, qué falta y qué sobra. Mapping lleva de la referencia de la guía (R1) a la del alumno.</summary>
public sealed record GuideProgress(
    IReadOnlyList<bool> Done,
    IReadOnlyDictionary<string, string> Mapping,
    IReadOnlyList<string> Missing,
    IReadOnlyList<string> Extra)
{
    public bool Complete => Done.All(d => d);
    /// <summary>Primer paso sin cumplir; Steps.Count si todos están.</summary>
    public int FirstPending => Done.TakeWhile(d => d).Count();
}

/// <summary>
/// Compara redes, no posiciones: cada referencia de la guía se empareja con una pieza del alumno del mismo componente (y del mismo
/// valor, si el paso lo dice), la que más conexiones esperadas cumpla; después se intercambian piezas que valen para los dos pasos
/// mientras eso cumpla más, para que dos resistencias idénticas no crucen sus referencias. Las conexiones esperadas salen de los
/// Connect y de las patas que la propia guía clava en una misma tira.
/// </summary>
public static class GuideRunner
{
    /// <summary>Con <paramref name="layout"/>, un «conectar» con color solo se cumple si algún cable físico de esa red lo lleva, y uno con un hueco si ese hueco está unido de verdad; con <paramref name="warnings"/>, el paso «comprobar» no pasa mientras haya errores; <paramref name="readings"/>: las medidas anotadas, por paso.</summary>
    public static GuideProgress Evaluate(Guide guide, Circuit.Circuit circuit, ComponentCatalog catalog, Layout3D.Layout3D? layout = null, IReadOnlyList<CircuitWarning>? warnings = null, IReadOnlyDictionary<int, double>? readings = null)
    {
        ArgumentNullException.ThrowIfNull(guide);
        ArgumentNullException.ThrowIfNull(circuit);
        ArgumentNullException.ThrowIfNull(catalog);
        var nodes = CircuitAnalysis.Nodes(circuit, catalog);
        BoardSet board = layout?.NewBoard() ?? new Breadboard(BreadboardKind.Points830);
        var places = guide.Steps.Where(s => s.Kind == GuideStepKind.Place).ToList();
        var placeOf = new Dictionary<string, GuideStep>(StringComparer.Ordinal);
        foreach (var s in places) placeOf.TryAdd(s.Reference!, s);
        ComponentDefinition? Def(string reference) => placeOf.TryGetValue(reference, out var s) ? catalog.Find(s.DefinitionId!) : null;

        // Pines con el nombre del catálogo, como los guarda el Circuit: «U1.GPIO32» es U1.G32.
        PinRef Canonical(PinRef p) => Def(p.Component)?.Pins.FirstOrDefault(x => x.Matches(p.Pin)) is { } pin ? p with { Pin = pin.Name } : p;
        PinRef Node(string end)
        {
            if (!GuideStep.IsHole(end)) return Canonical(GuideStep.ParsePin(end));
            var h = GuideStep.ParseHole(end);
            return board.IsValid(h) ? new PinRef("#", board.NetOf(h).ToString(System.Globalization.CultureInfo.InvariantCulture)) : new PinRef("#?", end);
        }

        // Redes que pide la guía: los Connect, las patas que clava en una misma tira y lo que cada pieza une por dentro.
        var expectedNets = new UnionFind<PinRef>();
        foreach (var step in placeOf.Values)
        {
            if (Def(step.Reference!) is not { } def) continue;
            foreach (var (pin, hole) in step.PinHoles(board, def)) expectedNets.Union(new PinRef(step.Reference!, pin), Node(hole.ToString()));
            foreach (var bond in def.Bonds ?? []) foreach (var name in bond) expectedNets.Union(new PinRef(step.Reference!, bond[0]), new PinRef(step.Reference!, name));
        }
        foreach (var step in guide.Steps.Where(s => s.Kind == GuideStepKind.Connect)) expectedNets.Union(Node(step.From!), Node(step.To!));

        // Pares de pines que tienen que acabar unidos, por referencia de la guía: la puntuación de cada emparejamiento.
        var pairsOf = new Dictionary<string, List<(PinRef A, PinRef B)>>(StringComparer.Ordinal);
        foreach (var group in expectedNets.Groups())
        {
            var pins = group.Where(p => !p.Component.StartsWith('#')).ToList();
            for (int i = 0; i < pins.Count; i++)
                for (int j = i + 1; j < pins.Count; j++)
                    foreach (var reference in new[] { pins[i].Component, pins[j].Component }.Distinct())
                        (pairsOf.TryGetValue(reference, out var list) ? list : pairsOf[reference] = []).Add((pins[i], pins[j]));
        }

        var mapping = new Dictionary<string, string>(StringComparer.Ordinal);
        bool Linked(PinRef a, PinRef b) =>
            mapping.TryGetValue(a.Component, out var ca) && mapping.TryGetValue(b.Component, out var cb)
            && nodes.TryNode(a with { Component = ca }, out int na) && nodes.TryNode(b with { Component = cb }, out int nb) && na == nb;
        int Score(params string[] references) => references.SelectMany(r => pairsOf.GetValueOrDefault(r) ?? []).Distinct().Count(p => Linked(p.A, p.B));
        bool Fits(GuideStep step, ComponentInstance c) =>
            c.DefinitionId == step.DefinitionId
            && (step.Value is not { } v || Math.Abs((c.Value ?? catalog.Find(c.DefinitionId)?.Electrical.Value ?? double.NaN) - v) <= Math.Abs(v) * 1e-3);

        foreach (var step in placeOf.Values)
        {
            string guideRef = step.Reference!;
            string? best = null;
            var bestScore = -1;
            foreach (var c in circuit.Components.Where(c => Fits(step, c) && !mapping.ContainsValue(c.Reference)))
            {
                mapping[guideRef] = c.Reference;
                // A igual puntuación gana la pieza que se llama como en la guía (la que puso «Colocar»).
                var score = Score(guideRef) * 2 + (c.Reference == guideRef ? 1 : 0);
                mapping.Remove(guideRef);
                if (score > bestScore) (best, bestScore) = (c.Reference, score);
            }
            if (best is not null) mapping[guideRef] = best;
        }

        // Cada cambio cumple estrictamente más pares, así que el bucle termina.
        bool improved;
        do
        {
            improved = false;
            var mapped = mapping.Keys.ToList();
            for (int i = 0; i < mapped.Count; i++)
            {
                var (ri, si) = (mapped[i], placeOf[mapped[i]]);
                for (int j = i + 1; j < mapped.Count; j++)
                {
                    var (rj, sj) = (mapped[j], placeOf[mapped[j]]);
                    var (ci, cj) = (circuit.Component(mapping[ri]), circuit.Component(mapping[rj]));
                    if (!Fits(si, cj) || !Fits(sj, ci)) continue;
                    int before = Score(ri, rj);
                    (mapping[ri], mapping[rj]) = (cj.Reference, ci.Reference);
                    if (Score(ri, rj) > before) improved = true;
                    else (mapping[ri], mapping[rj]) = (ci.Reference, cj.Reference);
                }
                foreach (var c in circuit.Components.Where(c => Fits(si, c) && !mapping.ContainsValue(c.Reference)).ToList())
                {
                    string old = mapping[ri];
                    int before = Score(ri);
                    mapping[ri] = c.Reference;
                    if (Score(ri) > before) improved = true;
                    else mapping[ri] = old;
                }
            }
        }
        while (improved);

        var student = mapping.ToDictionary(kv => kv.Value, kv => kv.Key, StringComparer.Ordinal);
        var extra = circuit.Components.Where(c => !student.ContainsKey(c.Reference)).Select(c => $"Sobra {c.Reference} ({catalog.Find(c.DefinitionId)?.Name ?? c.DefinitionId}).").ToList();
        foreach (var w in circuit.Wires)
        {
            if (!student.TryGetValue(w.A.Component, out var ga) || !student.TryGetValue(w.B.Component, out var gb)) continue;
            if (!expectedNets.Same(Canonical(new PinRef(ga, w.A.Pin)), Canonical(new PinRef(gb, w.B.Pin)))) extra.Add($"Sobra el cable {w.A} → {w.B}.");
        }

        var physical = layout is null ? null : AutoPlace3D.Nets(circuit, layout, catalog);
        Terminal? Student(string end)
        {
            var t = GuideStep.ParseEnd(end);
            if (t.Pin is not { } p) return board.IsValid(t.Hole!.Value) ? t : null;
            return mapping.TryGetValue(p.Component, out var r) ? Terminal.Of(p with { Component = r }) : null;
        }
        // Entre pines basta la red; un hueco tiene que estar unido de verdad en el 3D.
        bool Joined(string from, string to)
        {
            if (!GuideStep.IsHole(from) && !GuideStep.IsHole(to)) return Linked(Canonical(GuideStep.ParsePin(from)), Canonical(GuideStep.ParsePin(to)));
            return physical is not null && Student(from) is { } a && Student(to) is { } b && physical.Connected(a, b);
        }
        // El color pedido lo tiene que llevar algún cable físico de la red que une los dos extremos.
        bool Colored(GuideStep step)
        {
            if (step.Color is not { } color || layout is null) return true;
            if (Student(step.From!) is not { } from) return false;
            return layout.Wires.Any(w => w.Color == color && (physical!.Connected(w.A, from) || from.Pin is { } pin && physical.PinsOf(w.A).Any(p => SameNode(nodes, p, pin))));
        }

        var done = new List<bool>();
        var missing = new List<string>();
        bool errors = warnings?.Any(w => w.Severity == Severity.Error) ?? false;
        for (int i = 0; i < guide.Steps.Count; i++)
        {
            var step = guide.Steps[i];
            bool ok;
            switch (step.Kind)
            {
                case GuideStepKind.Place:
                    ok = mapping.ContainsKey(step.Reference!);
                    break;
                case GuideStepKind.Connect:
                    ok = Joined(step.From!, step.To!);
                    if (ok && !Colored(step)) { ok = false; extra.Add($"El cable de {step.From} a {step.To} tiene que ser {step.Color}."); }
                    break;
                case GuideStepKind.Measure:
                    ok = readings is not null && readings.TryGetValue(i, out double value) && InRange(step, value);
                    break;
                case GuideStepKind.Set:
                    // Un ajuste que la guía cambia más adelante (la sonda de 20 a 40 °C) ya cumplió: lo vigila la medida que le sigue.
                    ok = mapping.TryGetValue(step.Reference!, out var r) && (IsSet(step, circuit.Component(r)) || guide.Steps.Skip(i + 1).Any(s => Supersedes(s, step)));
                    break;
                case GuideStepKind.Info:
                    ok = true;
                    break;
                default:
                    ok = done.All(d => d) && extra.Count == 0 && !errors;
                    break;
            }
            ok |= step.Optional && step.Kind != GuideStepKind.Check;
            done.Add(ok);
            if (!ok && step.Kind != GuideStepKind.Check) missing.Add(step.Text);
        }
        return new GuideProgress(done, mapping, missing, extra);
    }

    /// <summary>La lectura cae en lo esperado ± la tolerancia del paso Measure.</summary>
    public static bool InRange(GuideStep step, double value)
    {
        ArgumentNullException.ThrowIfNull(step);
        return step.Expected is { } expected && Math.Abs(value - expected) <= (step.Tolerance ?? 0);
    }

    /// <summary>La pieza del alumno ya tiene lo que pide el paso Set.</summary>
    public static bool IsSet(GuideStep step, ComponentInstance component)
    {
        ArgumentNullException.ThrowIfNull(step);
        ArgumentNullException.ThrowIfNull(component);
        static bool Near(double? actual, double wanted) => actual is { } a && Math.Abs(a - wanted) <= Math.Max(1, Math.Abs(wanted)) * 1e-6;
        return (step.Stimulus is not { } s || Near(component.Stimulus, s))
            && (step.Position is not { } p || Near(component.Position, p))
            && (step.Closed is not { } closed || component.Closed == closed)
            && (step.Signal is not { } signal || component.Signal == signal);
    }

    private static bool Supersedes(GuideStep later, GuideStep set) =>
        later.Kind == GuideStepKind.Set && later.Reference == set.Reference
        && (later.Stimulus is null) == (set.Stimulus is null) && (later.Position is null) == (set.Position is null)
        && (later.Closed is null) == (set.Closed is null) && (later.Signal is null) == (set.Signal is null);

    // Un pin mal escrito en la guía no existe en el circuito: cuenta como no conectado.
    private static bool SameNode(CircuitNodes nodes, PinRef a, PinRef b) => nodes.TryNode(a, out int na) && nodes.TryNode(b, out int nb) && na == nb;
}
