// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using System.Numerics;
using Unicomp.Core.Mechanics;

namespace Unicomp.Core.Printing;

/// <summary>Un esfuerzo de una comprobación sobre la pieza: su dirección en el marco de la malla y cuánto se acerca al admisible (1 = al límite).</summary>
public readonly record struct StressDirection(Vector3 Axis, double Utilization, string Name);

/// <summary>Una orientación posible, con su análisis, su coste (menos es mejor) y por qué.</summary>
public sealed record OrientationOption(Vector3 Up, BuildAnalysis Analysis, double Score, string Source)
{
    /// <summary>Penalización por esfuerzos normales a las capas (0 si ninguno tira entre capas).</summary>
    public double StressPenalty { get; init; }
    public IReadOnlyList<string> Reasons { get; init; } = [];
    /// <summary>«+z de la pieza hacia arriba», «girada: arriba (…) de la pieza».</summary>
    public string Title { get; init; } = "";
}

/// <summary>Las tres mejores, la que tiene ahora la pieza y el veredicto (si la de ahora es la mejor o por qué otra).</summary>
public sealed record OrientationResult(IReadOnlyList<OrientationOption> Best, OrientationOption Current, bool CurrentIsBest, string Verdict);

/// <summary>
/// Orientación automática (diseno-cad.md §9): prueba las caras estables de la envolvente convexa, las 26 direcciones de los ejes y
/// la que tiene la pieza, y las puntúa con el soporte (volumen, marcas e islas), la altura, el área que apoya en la cama, que no se
/// vuelque y los esfuerzos de sus comprobaciones que irían entre capas (la resistencia entre capas es la débil: «imprímala acostada»).
/// Primero con columnas gruesas para todas y luego fino para las mejores. Devuelve las tres mejores y por qué, y si la de la pieza
/// es una de ellas.
/// </summary>
public static class AutoOrient
{
    private static readonly CultureInfo Es = SpanishNumbers.Culture;

    // Pesos del coste (calibrados con las piezas de las monedas: la orientación que eligió Daniel a mano).
    private const double SupportWeight = 6, ScarWeight = 1.5, IslandWeight = 0.15, HeightWeight = 0.25, ContactWeight = 0.5, TipWeight = 1, StressWeight = 1;

    public static OrientationResult Run(PartMesh mesh, Vector3 current, PrinterSettings printer, PrintSettings? print = null,
        IReadOnlyList<StressDirection>? stresses = null, double density = 1240, CancellationToken cancel = default)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        ArgumentNullException.ThrowIfNull(printer);
        double layer = print?.LayerHeight ?? 0.2;
        current = current.LengthSquared() > 1e-12f ? Vector3.Normalize(current) : Vector3.UnitZ;
        var candidates = new List<(Vector3 Up, string Source)> { (current, "la de la pieza") };
        foreach (var f in ConvexHull.Faces(mesh).Where(f => f.Stable).Take(24)) candidates.Add((-f.Normal, "cara"));
        for (int x = -1; x <= 1; x++)
            for (int y = -1; y <= 1; y++)
                for (int z = -1; z <= 1; z++)
                    if (x != 0 || y != 0 || z != 0) candidates.Add((Vector3.Normalize(new Vector3(x, y, z)), "eje"));
        var unique = new List<(Vector3 Up, string Source)>();
        foreach (var c in candidates)
            if (!unique.Any(u => Vector3.Dot(u.Up, c.Up) > 0.9986f)) unique.Add(c);

        var size = mesh.Size;
        double coarse = Math.Clamp(Math.Sqrt(Math.Max(size.X * size.Y, Math.Max(size.Y * size.Z, size.X * size.Z)) / 6000), 0.25, 3);
        var first = new BuildAnalysis[unique.Count];
        Parallel.For(0, unique.Count, new ParallelOptions { CancellationToken = cancel }, i => first[i] = BuildAnalysis.Run(mesh, unique[i].Up, printer, layer, coarse));
        double maxContact = Math.Max(first.Max(a => a.ContactArea), 1e-6);
        var ranked = Enumerable.Range(0, unique.Count).OrderBy(i => Score(mesh, first[i], maxContact, stresses).Score).ToList();

        // Fino: las diez mejores y la de la pieza.
        var fine = ranked.Take(10).Append(0).Distinct().ToList();
        var detailed = new Dictionary<int, BuildAnalysis>();
        var results = new BuildAnalysis[fine.Count];
        Parallel.For(0, fine.Count, new ParallelOptions { CancellationToken = cancel }, k => results[k] = BuildAnalysis.Run(mesh, unique[fine[k]].Up, printer, layer));
        for (int k = 0; k < fine.Count; k++) detailed[fine[k]] = results[k];
        maxContact = Math.Max(detailed.Values.Max(a => a.ContactArea), 1e-6);
        var options = detailed.Select(kv =>
        {
            var (score, stress) = Score(mesh, kv.Value, maxContact, stresses);
            return new OrientationOption(unique[kv.Key].Up, kv.Value, score, unique[kv.Key].Source)
            {
                StressPenalty = stress,
                Reasons = Reasons(kv.Value, printer, layer, density, stresses),
                Title = Title(mesh, kv.Value.Up),
            };
        }).OrderBy(o => o.Score).ToList();

        var best = new List<OrientationOption>();
        foreach (var o in options)
            if (best.Count < 3 && !best.Any(b => Equivalent(mesh, b, o))) best.Add(o);
        var now = options.First(o => Vector3.Dot(o.Up, current) > 0.9999f);
        bool isBest = Equivalent(mesh, best[0], now) || now.Score <= best[0].Score + 0.02;
        return new OrientationResult(best, now, isBest, Verdict(best[0], now, isBest, printer, density));
    }

    /// <summary>
    /// Las direcciones de los esfuerzos de las comprobaciones de la pieza, en el marco de su malla: la viga continua, el voladizo, la
    /// columna y el corte de malla trabajan a lo largo de su eje (el normal a la sección), que viene en el marco del ensamble.
    /// </summary>
    public static List<StressDirection> StressesOf(MechanicsModel model, MechPart part, IEnumerable<CheckResult> results)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(part);
        ArgumentNullException.ThrowIfNull(results);
        var q = new Quaternion(part.Pose.Qx, part.Pose.Qy, part.Pose.Qz, part.Pose.Qw);
        var toMesh = Quaternion.Inverse(q.LengthSquared() < 1e-12f ? Quaternion.Identity : Quaternion.Normalize(q));
        var list = new List<StressDirection>();
        foreach (var r in results.Where(r => r.PartId == part.Id && r.Allowable > 0 && double.IsFinite(r.Stress)))
        {
            if (model.Checks.Find(c => c.Id == r.Id) is not { } check) continue;
            string? fallback = check.Model switch
            {
                CheckModel.ContinuousBeam => "x",
                CheckModel.Cantilever or CheckModel.Axial => "y",
                CheckModel.MeshSection => "z",
                _ => null,
            };
            if (fallback is null) continue;
            string axis = check.Params.TryGetValue("axis", out var e) ? e.Text : fallback;
            var world = axis switch { "x" => Vector3.UnitX, "y" => Vector3.UnitY, "z" => Vector3.UnitZ, _ => Vector3.Zero };
            if (world == Vector3.Zero) continue;
            list.Add(new StressDirection(Vector3.Normalize(Vector3.Transform(world, toMesh)), r.Stress / r.Allowable, r.Name));
        }
        return list;
    }

    /// <summary>¿Dan lo mismo? (La misma dirección, o una simétrica: igual soporte, altura, apoyo e islas.)</summary>
    public static bool Equivalent(PartMesh mesh, OrientationOption a, OrientationOption b)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        if (Vector3.Dot(a.Up, b.Up) > 0.996f) return true;
        BuildAnalysis x = a.Analysis, y = b.Analysis;
        double v = Math.Abs(mesh.Volume);
        return Math.Abs(x.SupportVolume - y.SupportVolume) <= 0.01 * v + 1 && Math.Abs(x.Height - y.Height) <= 0.3
            && Math.Abs(x.ContactArea - y.ContactArea) <= 0.05 * Math.Max(x.ContactArea, y.ContactArea) + 2 && x.Islands.Count == y.Islands.Count
            && Math.Abs(a.StressPenalty - b.StressPenalty) < 0.05;
    }

    /// <summary>El coste (menos es mejor) y la parte que viene de los esfuerzos entre capas.</summary>
    public static (double Score, double Stress) Score(PartMesh mesh, BuildAnalysis a, double maxContact, IReadOnlyList<StressDirection>? stresses)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        ArgumentNullException.ThrowIfNull(a);
        double v = Math.Max(Math.Abs(mesh.Volume), 1e-6), area = Math.Max(mesh.Area, 1e-6);
        double l = Math.Max(Math.Max(mesh.Size.X, Math.Max(mesh.Size.Y, mesh.Size.Z)), 1e-6);
        double stress = 0;
        foreach (var s in stresses ?? [])
            stress += Math.Min(s.Utilization, 2) * Math.Abs(Vector3.Dot(a.Up, s.Axis));
        double score = SupportWeight * a.SupportVolume / v + ScarWeight * a.SupportArea / area + IslandWeight * a.Islands.Count
            + HeightWeight * a.Height / l - ContactWeight * a.ContactArea / maxContact + (a.Stable ? 0 : TipWeight) + StressWeight * stress;
        return (score, StressWeight * stress);
    }

    /// <summary>«+z de la pieza hacia arriba» o «girada: arriba (0; 0,71; −0,71) de la pieza».</summary>
    private static string Title(PartMesh mesh, Vector3 up)
    {
        string[] names = ["x", "y", "z"];
        for (int i = 0; i < 3; i++)
        {
            var axis = i == 0 ? Vector3.UnitX : i == 1 ? Vector3.UnitY : Vector3.UnitZ;
            float d = Vector3.Dot(up, axis);
            if (MathF.Abs(d) > 0.9986f) return $"{(d > 0 ? "+" : "−")}{names[i]} de la pieza hacia arriba";
        }
        return string.Create(Es, $"girada: arriba ({up.X:0.##;-0.##;0}; {up.Y:0.##;-0.##;0}; {up.Z:0.##;-0.##;0}) de la pieza");
    }

    private static List<string> Reasons(BuildAnalysis a, PrinterSettings printer, double layer, double density, IReadOnlyList<StressDirection>? stresses)
    {
        var r = new List<string>();
        if (!a.NeedsSupport) r.Add("sin soporte");
        else
        {
            var (g, min) = a.SupportCost(density, printer);
            r.Add(string.Create(Es, $"soporte de {a.SupportVolume / 1000:0.##} cm³ (≈ {g:0.#} g y {min:0} min) bajo {a.OverhangArea / 100:0.#} cm²"));
        }
        if (a.Islands.Count > 0)
            r.Add(string.Create(Es, $"{a.Islands.Count} {(a.Islands.Count == 1 ? "zona nace" : "zonas nacen")} en el aire (la primera a z = {a.Islands.Min(i => i.Z):0.#} mm)"));
        if (a.Bridges.Count > 0) r.Add(string.Create(Es, $"puentes de hasta {a.Bridges.Max(b => b.Span):0.#} mm (máximo {printer.MaxBridge:0.#})"));
        if (a.ShortOverhangs > 0) r.Add(string.Create(Es, $"{a.ShortOverhangs} voladizo{(a.ShortOverhangs == 1 ? "" : "s")} corto{(a.ShortOverhangs == 1 ? "" : "s")} sin soporte (menos de {printer.ShortOverhang:0.#} mm)"));
        r.Add(string.Create(Es, $"apoya {a.ContactArea / 100:0.##} cm² en la cama"));
        if (!a.Stable) r.Add("se puede volcar: el centro de masas no cae sobre lo que apoya");
        r.Add(string.Create(Es, $"alto {a.Height:0.#} mm ({Math.Ceiling(a.Height / layer):0} capas)"));
        foreach (var s in stresses ?? [])
        {
            double along = Math.Abs(Vector3.Dot(a.Up, s.Axis));
            if (s.Utilization < 0.05) continue;
            r.Add(along > 0.7 ? string.Create(Es, $"«{s.Name}» tira entre capas (al {s.Utilization * 100:0} % del admisible)")
                : along < 0.3 ? $"«{s.Name}» trabaja a lo largo de las capas" : $"«{s.Name}» va en diagonal a las capas");
        }
        return r;
    }

    private static string Verdict(OrientationOption best, OrientationOption now, bool isBest, PrinterSettings printer, double density)
    {
        if (isBest) return now.Analysis.NeedsSupport ? "La orientación de la pieza es la mejor que se encontró, aunque pide soporte." : "La orientación de la pieza es la mejor: sin soporte.";
        var why = new List<string>();
        BuildAnalysis b = best.Analysis, n = now.Analysis;
        if (n.SupportVolume - b.SupportVolume >= 5) // menos de 0,005 cm³ no se dice: saldría «ahorra 0 cm³»
        {
            double g = (n.SupportVolume - b.SupportVolume) * BuildAnalysis.SupportFill / 1000 * density / 1000;
            why.Add(string.Create(Es, $"ahorra {(n.SupportVolume - b.SupportVolume) / 1000:0.##} cm³ de soporte (≈ {g:0.#} g)"));
        }
        if (n.Islands.Count > b.Islands.Count) why.Add($"quita {n.Islands.Count - b.Islands.Count} zona{(n.Islands.Count - b.Islands.Count == 1 ? "" : "s")} que nace{(n.Islands.Count - b.Islands.Count == 1 ? "" : "n")} en el aire");
        if (now.StressPenalty - best.StressPenalty > 0.05) why.Add("los esfuerzos dejan de tirar entre capas");
        if (b.ContactArea > 1.3 * n.ContactArea + 2) why.Add(string.Create(Es, $"apoya {b.ContactArea / 100:0.#} cm² en la cama en vez de {n.ContactArea / 100:0.#}"));
        if (!n.Stable && b.Stable) why.Add("no se vuelca");
        if (n.Height - b.Height > 1) why.Add(string.Create(Es, $"es {n.Height - b.Height:0} mm más baja"));
        if (why.Count == 0) why.Add("puntúa algo mejor");
        return $"Mejor «{best.Title}»: {string.Join(", ", why)}.";
    }
}
