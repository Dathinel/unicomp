// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Cad.Kernel;
using Unicomp.Core.Fabrication;
using Unicomp.Core.Mechanics;

namespace Unicomp.Core.Cad;

/// <summary>
/// El desarrollo de cada pieza de lámina o chapa (diseno-cad.md §5): el contorno sale del análisis (la chapa) o de cortar el sólido por
/// el plano medio de la lámina (las de una caja), y los agujeros, de cortar el sólido final por el plano medio de cada lámina: así lo
/// que se cortó después (agujeros, rejillas, ranuras) llega al láser. Los dobleces van en la capa Fold y los cortes de una bisagra viva,
/// como líneas sueltas (sin compensar el kerf).
/// </summary>
public static class SheetFlats
{
    public static List<SheetFlat> Build(ISolidKernel kernel, Solid body, SheetState state)
    {
        ArgumentNullException.ThrowIfNull(kernel);
        ArgumentNullException.ThrowIfNull(body);
        ArgumentNullException.ThrowIfNull(state);
        var flats = new List<SheetFlat>();
        int solids = kernel.Count(body, SubshapeKind.Solid);
        foreach (var piece in state.Pieces)
        {
            var regions = state.Regions.Where(r => r.Piece == piece.Key).ToList();
            if (regions.Count == 0) continue;
            var d = new Drawing2D();
            var holes = new List<(SheetRegion Region, IReadOnlyList<Vertex> Loop)>();
            var edgeCuts = new List<string>();
            double t = regions[0].Thickness;
            if (piece.Outline is null)
            {
                // Una lámina de caja: su sólido (el que contiene un punto de su interior) cortado por su plano medio.
                var r = regions[0];
                using var solid = OwnSolid(kernel, body, solids, r);
                var loops = Loops(kernel, solid, r).Select(l => (IReadOnlyList<Vertex>)Hinged(state, r, l)).Where(l => l.Count > 0).ToList();
                if (loops.Count == 0) continue;
                var outer = loops.MaxBy(l => Math.Abs(Geometry2D.Area(l)))!;
                Add(d, r, outer);
                foreach (var l in loops.Where(l => !ReferenceEquals(l, outer)))
                {
                    holes.Add((r, l));
                    Add(d, r, l);
                }
            }
            else
            {
                d.Polylines.Add(new Polyline(Layer.Cut, piece.Outline, true));
                var open = new List<string>();
                foreach (var r in regions)
                {
                    var outline = Geometry2D.Flatten(new Polyline(Layer.Cut, r.Outline, true));
                    foreach (var l in Loops(kernel, body, r))
                    {
                        var flat = Geometry2D.Flatten(new Polyline(Layer.Cut, l, true));
                        // Solo lo que queda dentro de la lámina (con un margen): el contorno exterior y los cortes de otras bridas no.
                        if (!flat.All(p => Geometry2D.Contains(outline, p) && MinDistance(outline, p) > 1e-3))
                        {
                            // Un lazo que sale al borde con esquinas dentro de la lámina es el borde recortado (una muesca, un chaflán): el
                            // contorno del desarrollo es el analítico y no lo recoge, así que bloquea en vez de cortar otra pieza.
                            if (flat.Any(p => Geometry2D.Contains(outline, p) && MinDistance(outline, p) > 1e-3)) open.Add(r.Key);
                            continue;
                        }
                        if (Hinged(state, r, l).Count == 0) continue;
                        holes.Add((r, l));
                        Add(d, r, l);
                    }
                }
                foreach (string key in open.Distinct(StringComparer.Ordinal))
                    edgeCuts.Add($"«{piece.Name}»: un corte llega al borde de la lámina {key} (muesca o chaflán) y el desarrollo no lo recoge: hágalo con agujeros cerrados o en el boceto de la brida base.");
            }
            foreach (var r in regions)
                foreach (var h in state.Hinges.Where(h => h.Region == r.Key))
                    foreach (var (a, b) in h.Cuts)
                        d.Polylines.Add(new Polyline(Layer.Cut, [new Vertex(r.ToFlat(a).X, r.ToFlat(a).Y), new Vertex(r.ToFlat(b).X, r.ToFlat(b).Y)], false));
            var bends = state.Bends.Where(b => b.Piece == piece.Key).ToList();
            foreach (var b in bends) d.Polylines.Add(new Polyline(Layer.Fold, [new Vertex(b.A.X, b.A.Y), new Vertex(b.B.X, b.B.Y)], false));
            d.Texts.AddRange(piece.Labels);
            flats.Add(new SheetFlat(piece.Name, d, bends, t) { Issues = [.. edgeCuts, .. Issues(piece, holes, bends)] });
        }
        return flats;
    }

    /// <summary>Agujeros a menos de 2T + R del borde de la zona de doblez (diseno-cad.md §5.2): se deforman al doblar.</summary>
    private static List<string> Issues(SheetPiece piece, List<(SheetRegion Region, IReadOnlyList<Vertex> Loop)> holes, List<SheetBend> bends)
    {
        var issues = new List<string>();
        foreach (var (owner, h) in holes)
        {
            // Cada agujero viene en el marco de la lámina en que se encontró: al desarrollo con esa (los marcos de dos láminas se solapan).
            var pts = Geometry2D.Flatten(new Polyline(Layer.Cut, h, true)).Select(owner.ToFlat).ToList();
            foreach (var b in bends)
            {
                double dist = pts.Min(p => SheetGeometry.Distance(p, b.A, b.B)) - b.Allowance / 2, min = 2 * b.Thickness + b.Radius;
                if (dist < min - 1e-6)
                    issues.Add(string.Create(SpanishNumbers.Culture, $"«{piece.Name}»: un agujero queda a {Math.Max(dist, 0):0.##} mm del doblez {b.Key} (mínimo 2T + R = {min:0.##} mm): se deforma al doblar."));
            }
        }
        return issues;
    }

    private static double MinDistance(List<Pt> loop, Pt p) => Enumerable.Range(0, loop.Count).Min(i => SheetGeometry.Distance(p, loop[i], loop[(i + 1) % loop.Count]));

    /// <summary>El lazo, o vacío si es una ranura de una bisagra viva (esas van como líneas sueltas).</summary>
    private static List<Vertex> Hinged(SheetState state, SheetRegion r, List<Vertex> loop)
    {
        foreach (var h in state.Hinges.Where(h => h.Region == r.Key))
        {
            var c = new Pt(loop.Average(v => v.X), loop.Average(v => v.Y));
            if (Geometry2D.Contains([.. h.Area], c) && Math.Abs(Geometry2D.Area(loop)) < h.Cuts.Max(x => (x.B - x.A).Length) * h.SlotWidth * 1.5) return [];
        }
        return loop;
    }

    private static void Add(Drawing2D d, SheetRegion r, IReadOnlyList<Vertex> loop)
    {
        // Una circunferencia (dos medias) va como círculo: el DXF y el kerf la tratan mejor.
        if (loop.Count == 2 && Math.Abs(Math.Abs(loop[0].Bulge) - 1) < 1e-9 && Math.Abs(Math.Abs(loop[1].Bulge) - 1) < 1e-9)
        {
            var c = r.ToFlat((loop[0].P + loop[1].P) * 0.5);
            d.Circles.Add(new Circle(Layer.Cut, c.X, c.Y, (loop[0].P - loop[1].P).Length / 2));
            return;
        }
        // La transformación al desarrollo es un giro: los abultamientos no cambian.
        d.Polylines.Add(new Polyline(Layer.Cut, [.. loop.Select(v => { var q = r.ToFlat(v.P); return new Vertex(q.X, q.Y, v.Bulge); })], true));
    }

    private static Solid OwnSolid(ISolidKernel k, Solid body, int solids, SheetRegion r)
    {
        var loop = Geometry2D.Flatten(new Polyline(Layer.Cut, r.Outline, true));
        // Un punto del interior: junto a la mitad de un tramo, hacia dentro (en un contorno antihorario, a la izquierda).
        var probes = new List<Point3d>();
        for (int i = 0; i < loop.Count; i++)
        {
            Pt a = loop[i], b = loop[(i + 1) % loop.Count];
            if ((b - a).Length < 1e-6) continue;
            var p = (a + b) * 0.5 + (b - a).Unit.Left * Math.Min(0.5, r.Thickness / 2);
            if (Geometry2D.Contains(loop, p)) probes.Add(r.At(p.X, p.Y, r.Thickness / 2));
        }
        for (int s = 1; s <= Math.Max(1, solids); s++)
        {
            var solid = solids <= 1 ? k.Copy(body) : k.Subshape(body, SubshapeKind.Solid, s);
            if (probes.Any(p => k.Classify(solid, p) == PointState.Inside)) return solid;
            solid.Dispose();
        }
        throw new KernelException($"No se encontró el sólido de la lámina {r.Key}.");
    }

    /// <summary>Los lazos del corte del sólido por el plano medio de la lámina, en su marco local (arcos con su abultamiento).</summary>
    public static List<List<Vertex>> Loops(ISolidKernel kernel, Solid solid, SheetRegion r)
    {
        ArgumentNullException.ThrowIfNull(kernel);
        ArgumentNullException.ThrowIfNull(r);
        using var faces = kernel.Section(solid, r.At(0, 0, r.Thickness / 2), r.Frame.Normal);
        var edges = new List<(Pt A, Pt B, double Bulge)>();
        var loops = new List<List<Vertex>>();
        int n = kernel.Count(faces, SubshapeKind.Edge);
        for (int i = 1; i <= n; i++)
        {
            var e = kernel.Edge(faces, i);
            if (e.Degenerated) continue;
            Pt s = r.Local(e.Start).P, m = r.Local(e.Mid).P, f = r.Local(e.End).P;
            if (e.Type == CurveType.Circle && e.Closed)
            {
                var c = r.Local(e.Center).P;
                loops.Add([new Vertex(s.X, s.Y, 1), new Vertex(2 * c.X - s.X, 2 * c.Y - s.Y, 1)]);
                continue;
            }
            if (e.Type == CurveType.Circle)
            {
                var c = r.Local(e.Center).P;
                double a0 = Math.Atan2(s.Y - c.Y, s.X - c.X), a1 = Math.Atan2(f.Y - c.Y, f.X - c.X);
                bool ccw = Pt.Cross(m - s, f - m) > 0;
                double sweep = ccw ? Mod(a1 - a0) : -Mod(a0 - a1);
                edges.Add((s, f, Math.Tan(sweep / 4)));
            }
            else if (e.Type == CurveType.Line) edges.Add((s, f, 0));
            else
            {
                // shortcut: una curva que no es recta ni arco va en dos rectas por su punto medio; las láminas no las tienen, va cuando las haya.
                edges.Add((s, m, 0));
                edges.Add((m, f, 0));
            }
        }
        double tol = 1e-4;
        var used = new bool[edges.Count];
        for (int i = 0; i < edges.Count; i++)
        {
            if (used[i]) continue;
            used[i] = true;
            var loop = new List<Vertex> { new(edges[i].A.X, edges[i].A.Y, edges[i].Bulge) };
            Pt start = edges[i].A, end = edges[i].B;
            while ((end - start).Length > tol)
            {
                int next = -1;
                bool reversed = false;
                for (int j = 0; j < edges.Count && next < 0; j++)
                {
                    if (used[j]) continue;
                    if ((edges[j].A - end).Length <= tol) next = j;
                    else if ((edges[j].B - end).Length <= tol) (next, reversed) = (j, true);
                }
                if (next < 0) break;
                used[next] = true;
                var (a, b, bulge) = edges[next];
                if (reversed) (a, b, bulge) = (b, a, -bulge);
                loop.Add(new Vertex(a.X, a.Y, bulge));
                end = b;
            }
            if ((end - start).Length <= tol && loop.Count >= 2) loops.Add(loop);
        }
        return loops;
    }

    private static double Mod(double a)
    {
        a %= 2 * Math.PI;
        if (a <= 1e-12) a += 2 * Math.PI;
        return a;
    }
}
