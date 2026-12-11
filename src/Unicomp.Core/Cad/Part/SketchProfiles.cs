// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Cad.Kernel;

namespace Unicomp.Core.Cad;

/// <summary>Un tramo de perfil con la entidad de boceto de la que sale (<c>S2.L4</c>), para nombrar la cara que genera (§4.3).</summary>
public sealed record NamedSegment(ProfileSegment Segment, string Entity);

/// <summary>Un lazo cerrado del boceto con sus tramos en orden y su área con signo (positiva si es antihorario).</summary>
public sealed record SketchLoop(IReadOnlyList<NamedSegment> Segments, double Area, IReadOnlyList<(double X, double Y)> Polygon);

/// <summary>Una región del boceto: un lazo exterior y sus agujeros.</summary>
public sealed record SketchRegion(SketchLoop Outer, IReadOnlyList<SketchLoop> Holes);

/// <summary>Una cadena abierta de líneas y arcos (nervios y láminas finas).</summary>
public sealed record SketchChain(IReadOnlyList<NamedSegment> Segments);

/// <summary>Los contornos de un boceto resuelto: regiones cerradas (con agujeros por inclusión) y cadenas abiertas. La construcción no cuenta.</summary>
public sealed class SketchProfiles
{
    private const double Tol = 1e-6;

    public List<SketchRegion> Regions { get; } = [];
    public List<SketchChain> Chains { get; } = [];
    /// <summary>Puntos sueltos que no son construcción (centros de agujeros), con su id.</summary>
    public List<(string Entity, double X, double Y)> Points { get; } = [];

    /// <summary>Lee el boceto (ya resuelto); <paramref name="exclude"/> son entidades que no forman perfil (el eje de una revolución).</summary>
    public static SketchProfiles Build(Sketch sketch, ISet<string>? exclude = null)
    {
        ArgumentNullException.ThrowIfNull(sketch);
        var result = new SketchProfiles();
        string prefix = sketch.Id + ".";
        var loops = new List<SketchLoop>();
        var open = new List<(NamedSegment Seg, (double X, double Y) A, (double X, double Y) B)>();
        foreach (var e in sketch.Entities)
        {
            if (e.Construction || exclude?.Contains(e.Id) == true) continue;
            switch (e.Kind)
            {
                case SketchEntityKind.Point when e.Owner is null:
                    result.Points.Add((prefix + e.Id, e.X, e.Y));
                    break;
                case SketchEntityKind.Circle:
                {
                    var (cx, cy) = sketch.PointOf(e.A!);
                    if (e.Radius <= Tol) break;
                    var seg = new NamedSegment(ProfileSegment.Circle(cx, cy, e.Radius), prefix + e.Id);
                    loops.Add(new SketchLoop([seg], Math.PI * e.Radius * e.Radius, Flatten([seg])));
                    break;
                }
                case SketchEntityKind.Line:
                {
                    var a = sketch.PointOf(e.A!);
                    var b = sketch.PointOf(e.B!);
                    if (Dist(a, b) <= Tol) break;
                    open.Add((new NamedSegment(ProfileSegment.Line(a.X, a.Y, b.X, b.Y), prefix + e.Id), a, b));
                    break;
                }
                case SketchEntityKind.Arc:
                {
                    var c = sketch.PointOf(e.A!);
                    var a = sketch.PointOf(e.B!);
                    var b = sketch.PointOf(e.C!);
                    if (Dist(a, c) <= Tol) break;
                    open.Add((new NamedSegment(ProfileSegment.Arc(a.X, a.Y, b.X, b.Y, c.X, c.Y), prefix + e.Id), a, b));
                    break;
                }
            }
        }

        // Cadenas por extremos que coinciden: un nodo de grado 2 sigue la cadena; grado 1 es un extremo abierto.
        var used = new bool[open.Count];
        int Degree((double X, double Y) p) => open.Count(o => Dist(o.A, p) <= Tol) + open.Count(o => Dist(o.B, p) <= Tol);
        List<NamedSegment> Walk(int start, (double X, double Y) from, out (double X, double Y) end)
        {
            var chain = new List<NamedSegment>();
            int current = start;
            var at = from;
            while (true)
            {
                used[current] = true;
                chain.Add(open[current].Seg);
                at = Dist(open[current].A, at) <= Tol ? open[current].B : open[current].A;
                var p = at;
                int next = Enumerable.Range(0, open.Count).FirstOrDefault(i => !used[i] && (Dist(open[i].A, p) <= Tol || Dist(open[i].B, p) <= Tol), -1);
                if (next < 0 || Degree(p) != 2) break;
                current = next;
            }
            end = at;
            return chain;
        }

        // Primero las cadenas abiertas (desde un extremo de grado 1), luego los lazos.
        for (int i = 0; i < open.Count; i++)
        {
            if (used[i]) continue;
            var start = Degree(open[i].A) == 1 ? open[i].A : Degree(open[i].B) == 1 ? open[i].B : ((double, double)?)null;
            if (start is not { } s) continue;
            // El tramo i tiene que ser el extremo: si no, se espera a recorrerlo desde el otro.
            result.Chains.Add(new SketchChain(Walk(i, s, out _)));
        }
        for (int i = 0; i < open.Count; i++)
        {
            if (used[i]) continue;
            var segs = Walk(i, open[i].A, out var end);
            if (Dist(end, open[i].A) > Tol || segs.Count < 1)
            {
                result.Chains.Add(new SketchChain(segs));
                continue;
            }
            var poly = Flatten(segs);
            loops.Add(new SketchLoop(segs, SignedArea(poly), poly));
        }

        // Inclusión: cuántos lazos rodean a cada uno; par = exterior, impar = agujero de su contenedor más pequeño.
        var depth = new int[loops.Count];
        var parent = new int[loops.Count];
        for (int i = 0; i < loops.Count; i++)
        {
            parent[i] = -1;
            double best = double.MaxValue;
            var probe = Probe(loops[i]);
            for (int j = 0; j < loops.Count; j++)
            {
                if (i == j || Math.Abs(loops[j].Area) <= Math.Abs(loops[i].Area) || !Inside(loops[j].Polygon, probe)) continue;
                depth[i]++;
                if (Math.Abs(loops[j].Area) < best) (best, parent[i]) = (Math.Abs(loops[j].Area), j);
            }
        }
        for (int i = 0; i < loops.Count; i++)
        {
            if (depth[i] % 2 != 0) continue;
            var holes = Enumerable.Range(0, loops.Count).Where(h => depth[h] % 2 == 1 && parent[h] == i).Select(h => loops[h]).ToList();
            result.Regions.Add(new SketchRegion(loops[i], holes));
        }
        return result;
    }

    /// <summary>Los lazos para el kernel: cada región con sus agujeros detrás, y la entidad de cada tramo en el mismo orden.</summary>
    public static (List<ProfileLoop> Loops, List<string> Entities) ToKernel(IEnumerable<SketchRegion> regions)
    {
        var loops = new List<ProfileLoop>();
        var entities = new List<string>();
        foreach (var region in regions)
        {
            int outer = loops.Count;
            loops.Add(new ProfileLoop([.. region.Outer.Segments.Select(s => s.Segment)]));
            entities.AddRange(region.Outer.Segments.Select(s => s.Entity));
            foreach (var hole in region.Holes)
            {
                loops.Add(new ProfileLoop([.. hole.Segments.Select(s => s.Segment)], outer));
                entities.AddRange(hole.Segments.Select(s => s.Entity));
            }
        }
        return (loops, entities);
    }

    private static (double X, double Y) Probe(SketchLoop loop)
    {
        // Un punto del contorno (el primero del polígono) basta: los lazos no se cortan entre sí.
        return loop.Polygon[0];
    }

    private static double Dist((double X, double Y) a, (double X, double Y) b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    /// <summary>El lazo como polígono (arcos en tramos de 5°), en el orden de recorrido.</summary>
    internal static List<(double X, double Y)> Flatten(IReadOnlyList<NamedSegment> segs)
    {
        var pts = new List<(double X, double Y)>();
        (double X, double Y)? last = null;
        foreach (var ns in segs)
        {
            var s = ns.Segment;
            switch (s.Kind)
            {
                case ProfileSegmentKind.Circle:
                    for (int k = 0; k < 72; k++) pts.Add((s.Cx + s.R * Math.Cos(k * Math.PI / 36), s.Cy + s.R * Math.Sin(k * Math.PI / 36)));
                    return pts;
                case ProfileSegmentKind.Line:
                {
                    bool forward = last is null || Dist(last.Value, (s.X1, s.Y1)) <= Dist(last.Value, (s.X2, s.Y2));
                    var (a, b) = forward ? ((s.X1, s.Y1), (s.X2, s.Y2)) : ((s.X2, s.Y2), (s.X1, s.Y1));
                    if (last is null) pts.Add(a);
                    pts.Add(b);
                    last = b;
                    break;
                }
                default:
                {
                    double r = Math.Sqrt((s.X1 - s.Cx) * (s.X1 - s.Cx) + (s.Y1 - s.Cy) * (s.Y1 - s.Cy));
                    double a0 = Math.Atan2(s.Y1 - s.Cy, s.X1 - s.Cx), a1 = Math.Atan2(s.Y2 - s.Cy, s.X2 - s.Cx);
                    while (a1 <= a0 + 1e-12) a1 += 2 * Math.PI;
                    int n = Math.Max(2, (int)Math.Ceiling((a1 - a0) / (Math.PI / 36)));
                    var arc = Enumerable.Range(0, n + 1).Select(k => (s.Cx + r * Math.Cos(a0 + (a1 - a0) * k / n), s.Cy + r * Math.Sin(a0 + (a1 - a0) * k / n))).ToList();
                    bool forward = last is null || Dist(last.Value, arc[0]) <= Dist(last.Value, arc[^1]);
                    if (!forward) arc.Reverse();
                    pts.AddRange(last is null ? arc : arc.Skip(1));
                    last = arc[^1];
                    break;
                }
            }
        }
        // El último tramo vuelve al principio: ese punto ya está (repetido pesaría doble en el centro del lazo).
        if (pts.Count > 2 && Dist(pts[0], pts[^1]) <= Tol) pts.RemoveAt(pts.Count - 1);
        return pts;
    }

    internal static double SignedArea(IReadOnlyList<(double X, double Y)> p)
    {
        double a = 0;
        for (int i = 0; i < p.Count; i++)
        {
            var (x0, y0) = p[i];
            var (x1, y1) = p[(i + 1) % p.Count];
            a += x0 * y1 - x1 * y0;
        }
        return a / 2;
    }

    internal static bool Inside(IReadOnlyList<(double X, double Y)> poly, (double X, double Y) q)
    {
        bool inside = false;
        for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++)
        {
            var (xi, yi) = poly[i];
            var (xj, yj) = poly[j];
            if ((yi > q.Y) != (yj > q.Y) && q.X < (xj - xi) * (q.Y - yi) / (yj - yi) + xi) inside = !inside;
        }
        return inside;
    }
}
