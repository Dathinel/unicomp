// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using System.Numerics;
using Unicomp.Core.Cad;
using Unicomp.Core.Cad.Kernel;
using Unicomp.Core.Mechanics;

namespace Unicomp.Core.Printing;

/// <summary>Lo grave bloquea Fabricar (no cabe, malla abierta); lo demás avisa (diseno-cad.md §9).</summary>
public enum PrintIssueLevel { Info, Warning, Blocker }

/// <summary>Un hallazgo de imprimibilidad: qué tan grave, de qué tipo («wall», «gap», «island»…) y el texto para el alumno.</summary>
public sealed record PrintIssue(PrintIssueLevel Level, string Code, string Text);

/// <summary>Los hallazgos, la pared más fina y el hueco más estrecho que se midieron (mm; ∞ si no hay).</summary>
public sealed record PrintabilityReport(IReadOnlyList<PrintIssue> Issues, double MinWall, double MinGap)
{
    public bool Blocks => Issues.Any(i => i.Level == PrintIssueLevel.Blocker);
}

/// <summary>
/// Imprimibilidad de una pieza en su orientación (diseno-cad.md §9): malla estanca, cabe en la impresora, paredes por rayos hacia
/// dentro desde cada triángulo (menos de dos boquillas avisa; en vertical, menos de dos capas), huecos por rayos hacia fuera (más
/// estrechos que la holgura calibrada se cierran al imprimir), islas, soporte y, en una pieza modelada, roscas impresas por debajo de M6.
/// </summary>
public static class Printability
{
    private static readonly CultureInfo Es = SpanishNumbers.Culture;
    private const int MaxRays = 20000;

    public static PrintabilityReport Check(PartMesh mesh, BuildAnalysis build, PrinterSettings printer, PrintSettings? print = null, PartDefinition? definition = null)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        ArgumentNullException.ThrowIfNull(build);
        ArgumentNullException.ThrowIfNull(printer);
        double layer = print?.LayerHeight ?? 0.2;
        var issues = new List<PrintIssue>();
        if (!mesh.IsClosed)
            issues.Add(new(PrintIssueLevel.Blocker, "open", $"La malla no es estanca ({mesh.OpenEdges} aristas abiertas): el laminador no sabe qué es dentro. Repárela (Manifold) o vuelva a exportarla."));
        double w = printer.BedWidth - 2 * printer.Margin, d = printer.BedDepth - 2 * printer.Margin;
        bool fits = (build.Width <= w && build.Depth <= d) || (build.Width <= d && build.Depth <= w);
        if (!fits || build.Height > printer.MaxHeight)
            issues.Add(new(PrintIssueLevel.Blocker, "size", string.Create(Es, $"No cabe en la {printer.Name}: {build.Width:0.#} × {build.Depth:0.#} × {build.Height:0.#} mm en esta orientación y la impresora da {w:0} × {d:0} × {printer.MaxHeight:0}. Pártala (cola de milano o remaches) o gírela.")));

        var (minWall, thin, tooThin, minGap, closing) = Rays(mesh, build.Up, printer, layer);
        if (tooThin > 0.5)
            issues.Add(new(PrintIssueLevel.Warning, "wall", string.Create(Es, $"{tooThin:0.#} mm² de pared más fina que la boquilla ({printer.Nozzle:0.##} mm; la más fina, {minWall:0.##} mm): no se imprime. Engrósela.")));
        else if (thin > 0.5)
            issues.Add(new(PrintIssueLevel.Warning, "wall", string.Create(Es, $"{thin:0.#} mm² de pared de menos de dos boquillas ({2 * printer.Nozzle:0.##} mm; la más fina, {minWall:0.##} mm): queda floja o con huecos.")));
        if (closing > 0.5)
            issues.Add(new(PrintIssueLevel.Warning, "gap", string.Create(Es, $"Huecos de {minGap:0.##} mm, más estrechos que la holgura de su impresora ({printer.SlidingFit:0.##} mm): se cierran al imprimir. Ábralos o use «holgura_ajuste».")));
        if (build.Islands.Count > 0)
            issues.Add(new(PrintIssueLevel.Warning, "island", string.Create(Es, $"{build.Islands.Count} {(build.Islands.Count == 1 ? "zona nace" : "zonas nacen")} en el aire (la primera a z = {build.Islands.Min(i => i.Z):0.#} mm): necesita soporte o un nervio que la sostenga.")));
        if (build.SupportVolume > 0)
            issues.Add(new(PrintIssueLevel.Info, "support", string.Create(Es, $"Pide soporte bajo {build.OverhangArea / 100:0.#} cm² ({build.SupportVolume / 1000:0.##} cm³ de columnas).")));
        if (build.Bridges.Count > 0)
            issues.Add(new(PrintIssueLevel.Info, "bridge", string.Create(Es, $"{build.Bridges.Count} puente{(build.Bridges.Count == 1 ? "" : "s")} sin soporte, el más largo de {build.Bridges.Max(b => b.Span):0.#} mm (su impresora llega a {printer.MaxBridge:0.#}).")));
        if (!build.Stable)
            issues.Add(new(PrintIssueLevel.Warning, "tip", "El centro de masas no cae sobre lo que apoya en la cama: se puede volcar o despegar. Póngale borde (brim) o gírela."));
        if (definition is not null) issues.AddRange(Threads(definition));
        return new PrintabilityReport(issues, minWall, minGap);
    }

    /// <summary>
    /// Rayos desde el centro de cada triángulo (hasta <see cref="MaxRays"/>, los de más área primero): hacia dentro hasta la cara de
    /// enfrente (espesor) y hacia fuera hasta la que mira de vuelta (hueco). Devuelve la pared más fina, el área de pared fina y muy
    /// fina, el hueco más estrecho y el área de huecos que se cierran.
    /// </summary>
    private static (double MinWall, double Thin, double TooThin, double MinGap, double Closing) Rays(PartMesh mesh, Vector3 up, PrinterSettings printer, double layer)
    {
        var tree = new Interference.Bvh(mesh.Positions, mesh.Triangles);
        int nt = mesh.TriangleCount;
        var n = new Point3d[nt];
        var area = new double[nt];
        var center = new Point3d[nt];
        for (int k = 0; k < nt; k++)
        {
            var (a, b, c) = tree.Triangle(k);
            var cr = Vec.Cross(Vec.Sub(b, a), Vec.Sub(c, a));
            double len = Vec.Length(cr);
            area[k] = len / 2;
            n[k] = len > 0 ? new Point3d(cr.X / len, cr.Y / len, cr.Z / len) : default;
            center[k] = new Point3d((a.X + b.X + c.X) / 3, (a.Y + b.Y + c.Y) / 3, (a.Z + b.Z + c.Z) / 3);
        }

        var order = Enumerable.Range(0, nt).Where(k => area[k] > 1e-6).OrderByDescending(k => area[k]).Take(MaxRays).ToArray();
        double minWall = double.PositiveInfinity, minGap = double.PositiveInfinity, thin = 0, tooThin = 0, closing = 0;
        if (order.Length == 0) return (minWall, thin, tooThin, minGap, closing); // sin triángulos con área: nada que medir
        var upD = new Point3d(up.X, up.Y, up.Z);
        object gate = new();
        Parallel.ForEach(System.Collections.Concurrent.Partitioner.Create(0, order.Length), range =>
        {
            double lMinWall = double.PositiveInfinity, lMinGap = double.PositiveInfinity, lThin = 0, lTooThin = 0, lClosing = 0;
            for (int i = range.Item1; i < range.Item2; i++)
            {
                int k = order[i];
                var inward = new Point3d(-n[k].X, -n[k].Y, -n[k].Z);
                bool vertical = Math.Abs(Vec.Dot(inward, upD)) > 0.7;
                double limit = vertical ? 2 * layer : 2 * printer.Nozzle, hard = vertical ? layer : printer.Nozzle;
                var (t, _) = tree.Ray(center[k], inward, limit + 1, f => f != k && Vec.Dot(n[f], inward) > 0.3);
                if (t < limit)
                {
                    lMinWall = Math.Min(lMinWall, t);
                    lThin += area[k];
                    if (t < hard) lTooThin += area[k];
                }

                var (g, _) = tree.Ray(center[k], n[k], printer.SlidingFit + 0.5, f => f != k && Vec.Dot(n[f], n[k]) < -0.3);
                if (double.IsFinite(g))
                {
                    lMinGap = Math.Min(lMinGap, g);
                    if (g < printer.SlidingFit) lClosing += area[k];
                }
            }
            lock (gate)
            {
                minWall = Math.Min(minWall, lMinWall);
                minGap = Math.Min(minGap, lMinGap);
                thin += lThin;
                tooThin += lTooThin;
                closing += lClosing;
            }
        });
        return (minWall, thin, tooThin, minGap, closing);
    }

    /// <summary>Roscas modeladas en una pieza impresa: por debajo de M6 el filete no aguanta (inserto térmico o tuerca cautiva) y sin holgura no entra.</summary>
    private static IEnumerable<PrintIssue> Threads(PartDefinition part)
    {
        foreach (var f in part.Features.Where(f => !f.Suppressed))
        {
            bool hole = f.Kind == FeatureKinds.Hole && f.Param("type") == "tapped" && f.Param("thread") == "modeled";
            bool thread = f.Kind == FeatureKinds.Thread && f.Param("mode") == "modeled";
            if (!hole && !thread) continue;
            string size = f.Param("size") ?? (hole ? "M3" : "");
            var spec = HoleTable.Default.Find(size);
            string name = f.Name.Length > 0 ? f.Name : f.Id;
            // La operación Rosca puede ir en un eje (sin inserto posible: tornillo comprado) o en un agujero; el agujero roscado, solo en agujero.
            if (spec is { D: < 6 })
                yield return new(PrintIssueLevel.Warning, "thread", string.Create(Es, $"«{name}»: una rosca {spec.Size} impresa no aguanta (se recomienda a partir de M6). En un agujero, use un inserto térmico (agujero Ø{spec.Insert:0.#}) o una tuerca cautiva (asistente de agujeros)")
                    + (thread ? "; en un eje, un tornillo o espárrago comprado." : "."));
            // shortcut: solo se lee una holgura escrita como número; una expresión que valga 0 no avisa (haría falta evaluar las variables aquí).
            string gap = f.Param("clearance") ?? "";
            if (gap.Length == 0 || (double.TryParse(gap, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && v <= 0))
                yield return new(PrintIssueLevel.Warning, "thread", $"«{name}»: la rosca impresa no tiene holgura y no va a entrar: ponga «holgura_rosca» en su holgura radial.");
        }
    }
}
