using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Nets;
using Unicomp.Core.Sync;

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

/// <summary>Compara redes, no posiciones: cada referencia de la guía se empareja con una pieza del alumno del mismo componente, la que más conexiones esperadas cumpla.</summary>
public static class GuideRunner
{
    public static GuideProgress Evaluate(Guide guide, Circuit.Circuit circuit, ComponentCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(guide);
        ArgumentNullException.ThrowIfNull(circuit);
        ArgumentNullException.ThrowIfNull(catalog);
        var nodes = CircuitAnalysis.Nodes(circuit, catalog);
        var expected = guide.Steps.Where(s => s.Kind == GuideStepKind.Connect).Select(s => (A: GuideStep.ParsePin(s.From!), B: GuideStep.ParsePin(s.To!))).ToList();
        var mapping = new Dictionary<string, string>(StringComparer.Ordinal);
        bool Linked(PinRef a, PinRef b) =>
            mapping.TryGetValue(a.Component, out var ca) && mapping.TryGetValue(b.Component, out var cb)
            && SameNode(nodes, new PinRef(ca, a.Pin), new PinRef(cb, b.Pin));

        foreach (var step in guide.Steps.Where(s => s.Kind == GuideStepKind.Place))
        {
            string? best = null;
            var bestScore = -1;
            foreach (var c in circuit.Components.Where(c => c.DefinitionId == step.DefinitionId && !mapping.ContainsValue(c.Reference)))
            {
                mapping[step.Reference!] = c.Reference;
                var score = expected.Count(e => Linked(e.A, e.B));
                mapping.Remove(step.Reference!);
                if (score > bestScore) (best, bestScore) = (c.Reference, score);
            }
            if (best is not null) mapping[step.Reference!] = best;
        }

        // Redes esperadas entre pines de la guía, para saber qué cable del alumno sobra.
        var expectedNets = new UnionFind<PinRef>();
        foreach (var (a, b) in expected) expectedNets.Union(a, b);
        foreach (var step in guide.Steps.Where(s => s.Kind == GuideStepKind.Place))
        {
            var def = catalog.Get(step.DefinitionId!);
            foreach (var p in def.Pins) foreach (var alias in p.Aliases ?? []) expectedNets.Union(new PinRef(step.Reference!, p.Name), new PinRef(step.Reference!, alias));
            foreach (var bond in def.Bonds ?? []) foreach (var name in bond) expectedNets.Union(new PinRef(step.Reference!, bond[0]), new PinRef(step.Reference!, name));
        }
        var student = mapping.ToDictionary(kv => kv.Value, kv => kv.Key, StringComparer.Ordinal);
        var extra = circuit.Components.Where(c => !student.ContainsKey(c.Reference)).Select(c => $"Sobra {c.Reference} ({catalog.Get(c.DefinitionId).Name}).").ToList();
        foreach (var w in circuit.Wires)
        {
            if (!student.TryGetValue(w.A.Component, out var ga) || !student.TryGetValue(w.B.Component, out var gb)) continue;
            if (!expectedNets.Same(new PinRef(ga, w.A.Pin), new PinRef(gb, w.B.Pin))) extra.Add($"Sobra el cable {w.A} → {w.B}.");
        }

        var done = new List<bool>();
        var missing = new List<string>();
        foreach (var step in guide.Steps)
        {
            var ok = step.Kind switch
            {
                GuideStepKind.Place => mapping.ContainsKey(step.Reference!),
                GuideStepKind.Connect => Linked(GuideStep.ParsePin(step.From!), GuideStep.ParsePin(step.To!)),
                _ => done.All(d => d) && extra.Count == 0,
            };
            done.Add(ok);
            if (!ok && step.Kind != GuideStepKind.Check) missing.Add(step.Text);
        }
        return new GuideProgress(done, mapping, missing, extra);
    }

    // Un pin mal escrito en la guía no existe en el circuito: cuenta como no conectado.
    private static bool SameNode(CircuitNodes nodes, PinRef a, PinRef b)
    {
        try { return nodes.Node(a) == nodes.Node(b); }
        catch (KeyNotFoundException) { return false; }
    }
}
