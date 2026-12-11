// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Cad.Kernel;
using Unicomp.Core.Fabrication;

namespace Unicomp.Core.Drawings;

/// <summary>
/// Vistas de una malla con líneas ocultas (diseno-mecanica.md §7.2, piezas importadas): aristas vivas (diedro &gt; 30°), bordes y contornos
/// aparentes (entre un triángulo de cara y uno de espaldas), y un z-buffer en CPU de 2048² por vista que decide qué tramo se ve. Las
/// visibles salen en <see cref="Layer.Visible"/>, las ocultas en <see cref="Layer.Hidden"/>; una oculta que cae sobre una visible no se dibuja
/// (ISO 128-30). Los bucles que ajustan a una circunferencia salen como <see cref="Circle"/> y los tramos curvos abiertos, como arcos.
/// </summary>
public static class MeshHiddenLines
{
    public const int DefaultResolution = 2048;

    /// <param name="positions">xyz en mm, en el marco de la pieza.</param>
    /// <param name="triangles">Tres índices por triángulo, antihorarios vistos desde fuera.</param>
    /// <param name="view">Desde dónde se mira.</param>
    /// <param name="hidden">Si salen las ocultas (en la isométrica no).</param>
    /// <param name="resolution">Píxeles del z-buffer en el lado largo.</param>
    /// <param name="featureAngleDegrees">Diedro a partir del cual una arista es viva.</param>
    public static Drawing2D Project(ReadOnlySpan<float> positions, ReadOnlySpan<uint> triangles, ViewAxes view, bool hidden = true,
        int resolution = DefaultResolution, double featureAngleDegrees = 30)
    {
        var d = new Drawing2D();
        int vertexCount = positions.Length / 3;
        if (vertexCount == 0 || triangles.Length < 3) return d;

        // 1. Vértices soldados (un STL repite cada vértice por triángulo) y proyectados.
        var weld = new Dictionary<(long, long, long), int>();
        var remap = new int[vertexCount];
        var px = new List<double>();
        var py = new List<double>();
        var pz = new List<double>();
        var p3 = new List<Point3d>();
        for (int i = 0; i < vertexCount; i++)
        {
            var p = new Point3d(positions[3 * i], positions[3 * i + 1], positions[3 * i + 2]);
            var key = ((long)Math.Round(p.X * 1e4), (long)Math.Round(p.Y * 1e4), (long)Math.Round(p.Z * 1e4));
            if (!weld.TryGetValue(key, out int id))
            {
                id = px.Count;
                weld[key] = id;
                var (x, y, z) = view.Project(p);
                px.Add(x);
                py.Add(y);
                pz.Add(z);
                p3.Add(p);
            }
            remap[i] = id;
        }

        // 2. Triángulos: normal y si mira al observador; aristas con sus triángulos.
        int triCount = triangles.Length / 3;
        var tris = new List<(int A, int B, int C, Point3d N)>(triCount);
        for (int t = 0; t < triCount; t++)
        {
            int a = remap[triangles[3 * t]], b = remap[triangles[3 * t + 1]], c = remap[triangles[3 * t + 2]];
            if (a == b || b == c || a == c) continue;
            var n = Vec.Cross(Vec.Sub(p3[b], p3[a]), Vec.Sub(p3[c], p3[a]));
            double len = Vec.Length(n);
            if (len < 1e-12) continue;
            tris.Add((a, b, c, Vec.Scale(n, 1 / len)));
        }

        var edges = new Dictionary<(int, int), List<int>>();
        for (int t = 0; t < tris.Count; t++)
        {
            var (a, b, c, _) = tris[t];
            Add(a, b, t);
            Add(b, c, t);
            Add(c, a, t);
        }

        void Add(int a, int b, int t)
        {
            var key = a < b ? (a, b) : (b, a);
            if (!edges.TryGetValue(key, out var list)) edges[key] = list = new List<int>(2);
            list.Add(t);
        }

        double cosFeature = Math.Cos(featureAngleDegrees * Math.PI / 180);
        var toward = view.Toward;
        var feature = new List<(int A, int B)>();
        foreach (var (key, list) in edges)
        {
            bool keep = list.Count != 2;
            if (!keep)
            {
                var n1 = tris[list[0]].N;
                var n2 = tris[list[1]].N;
                keep = Vec.Dot(n1, n2) < cosFeature || Math.Sign(Vec.Dot(n1, toward)) != Math.Sign(Vec.Dot(n2, toward));
            }
            if (keep && Math.Abs(px[key.Item1] - px[key.Item2]) + Math.Abs(py[key.Item1] - py[key.Item2]) > 1e-9) feature.Add(key);
        }

        // 3. Z-buffer: la profundidad más cercana al observador por píxel.
        double x0 = double.MaxValue, y0 = double.MaxValue, x1 = double.MinValue, y1 = double.MinValue, z0 = double.MaxValue, z1 = double.MinValue;
        for (int i = 0; i < px.Count; i++)
        {
            x0 = Math.Min(x0, px[i]); x1 = Math.Max(x1, px[i]);
            y0 = Math.Min(y0, py[i]); y1 = Math.Max(y1, py[i]);
            z0 = Math.Min(z0, pz[i]); z1 = Math.Max(z1, pz[i]);
        }
        double pixel = Math.Max(Math.Max(x1 - x0, y1 - y0), 1e-6) / (resolution - 4);
        int w = (int)Math.Ceiling((x1 - x0) / pixel) + 5, h = (int)Math.Ceiling((y1 - y0) / pixel) + 5;
        double ox = x0 - 2 * pixel, oy = y0 - 2 * pixel;
        var depth = new float[w * h];
        Array.Fill(depth, float.NegativeInfinity);
        foreach (var (a, b, c, _) in tris) Rasterize(depth, w, h, (px[a] - ox) / pixel, (py[a] - oy) / pixel, pz[a], (px[b] - ox) / pixel, (py[b] - oy) / pixel, pz[b], (px[c] - ox) / pixel, (py[c] - oy) / pixel, pz[c]);

        // 4. Muestreo de cada arista a paso de un píxel; tapada si los 3 × 3 píxeles de alrededor tienen algo delante.
        double eps = Math.Max(1.5 * pixel, 1e-4 * Math.Max(z1 - z0, 1));
        var visible = new List<(Pt A, Pt B)>();
        var occluded = new List<(Pt A, Pt B)>();
        foreach (var (a, b) in feature)
        {
            Pt pa = new(px[a], py[a]), pb = new(px[b], py[b]);
            double length = (pb - pa).Length;
            int n = Math.Max(1, (int)Math.Ceiling(length / pixel));
            var seen = new bool[n];
            for (int k = 0; k < n; k++)
            {
                double s = (k + 0.5) / n;
                double x = (pa.X + (pb.X - pa.X) * s - ox) / pixel, y = (pa.Y + (pb.Y - pa.Y) * s - oy) / pixel, z = pz[a] + (pz[b] - pz[a]) * s;
                seen[k] = !Covered(depth, w, h, x, y, z + eps);
            }
            // Un tramo de menos de 4 píxeles entre dos del otro estado (o en una punta) es ruido del borde de la máscara 3 × 3: se absorbe.
            var runs = new List<(bool Seen, int From, int To)>();
            for (int k = 0; k < n;)
            {
                int e = k;
                while (e < n && seen[e] == seen[k]) e++;
                runs.Add((seen[k], k, e));
                k = e;
            }
            for (int r = 0; r < runs.Count && runs.Count > 1; r++)
            {
                if (runs[r].To - runs[r].From >= 4) continue;
                runs[r] = runs[r] with { Seen = !runs[r].Seen };
            }
            for (int r = 0; r < runs.Count;)
            {
                int e = r;
                while (e + 1 < runs.Count && runs[e + 1].Seen == runs[r].Seen) e++;
                double t0 = (double)runs[r].From / n, t1 = (double)runs[e].To / n;
                (runs[r].Seen ? visible : occluded).Add((pa + (pb - pa) * t0, pa + (pb - pa) * t1));
                r = e + 1;
            }
        }

        // 5. Sin repetidos: una oculta sobre una visible (o sobre otra oculta) y una visible sobre otra visible no se dibujan.
        // Primero lo repetido exacto (el fondo de un agujero pasante cae justo sobre su borde de delante); la máscara se queda con los solapes parciales.
        var exact = new HashSet<(long, long, long, long)>();
        visible = Unique(visible, exact);
        occluded = Unique(occluded, exact);
        // Solo las ocultas se recortan contra la máscara de las visibles: entre tramos de una misma cadena la máscara mordería los extremos.
        var lines = new CollinearIndex(pixel);
        var shown = lines.Subtract(Merge(visible, pixel), add: true);
        var mask = new LineMask(w, h, ox, oy, pixel);
        mask.Mark(shown);
        var behind = hidden ? lines.Subtract(mask.Keep(Merge(occluded, pixel), pixel), add: false) : [];
        Emit(d, Layer.Visible, shown, pixel);
        Emit(d, Layer.Hidden, Merge(behind, pixel), pixel);
        return d;
    }

    private static List<(Pt A, Pt B)> Unique(List<(Pt A, Pt B)> segments, HashSet<(long, long, long, long)> seen)
    {
        var kept = new List<(Pt A, Pt B)>();
        foreach (var (a, b) in segments)
        {
            long ax = (long)Math.Round(a.X * 1e5), ay = (long)Math.Round(a.Y * 1e5), bx = (long)Math.Round(b.X * 1e5), by = (long)Math.Round(b.Y * 1e5);
            var key = (ax, ay).CompareTo((bx, by)) <= 0 ? (ax, ay, bx, by) : (bx, by, ax, ay);
            if (seen.Add(key)) kept.Add((a, b));
        }
        return kept;
    }

    /// <summary>
    /// Rectas ya dibujadas agrupadas por recta soporte (dirección cada 0,5° y distancia al origen cada 2 píxeles): un tramo nuevo pierde lo
    /// que se solapa con uno ya puesto en su misma recta (el borde de un agujero visto de canto sobre el canto de la pieza).
    /// </summary>
    private sealed class CollinearIndex(double pixel)
    {
        private readonly Dictionary<(long, long), List<(Pt A, Pt B)>> _byLine = [];

        private (long Angle, long Offset) Key(Pt a, Pt b)
        {
            var u = (b - a).Unit;
            if (u.X < -1e-12 || (Math.Abs(u.X) <= 1e-12 && u.Y < 0)) u = u * -1;
            double angle = Math.Atan2(u.Y, u.X);
            return ((long)Math.Round(angle / (0.5 * Math.PI / 180)), (long)Math.Round(Pt.Cross(u, a) / (2 * pixel)));
        }

        public List<(Pt A, Pt B)> Subtract(List<(Pt A, Pt B)> segments, bool add)
        {
            var result = new List<(Pt A, Pt B)>();
            foreach (var (a, b) in segments.OrderByDescending(s => (s.B - s.A).Length))
            {
                double len = (b - a).Length;
                if (len < 1e-9) continue;
                var u = (b - a) * (1 / len);
                var (ka, ko) = Key(a, b);
                var covered = new List<(double, double)>();
                for (long da = -1; da <= 1; da++)
                    for (long dofs = -1; dofs <= 1; dofs++)
                    {
                        if (!_byLine.TryGetValue((ka + da, ko + dofs), out var list)) continue;
                        foreach (var (c, e) in list)
                        {
                            if (Math.Abs(Pt.Cross(u, c - a)) > 1.5 * pixel || Math.Abs(Pt.Cross(u, e - a)) > 1.5 * pixel) continue;
                            double t0 = Pt.Dot(c - a, u), t1 = Pt.Dot(e - a, u);
                            covered.Add((Math.Min(t0, t1), Math.Max(t0, t1)));
                        }
                    }
                double t = 0;
                var pieces = new List<(Pt, Pt)>();
                foreach (var (c0, c1) in covered.OrderBy(c => c.Item1))
                {
                    if (c0 > t + pixel) pieces.Add((a + u * t, a + u * Math.Min(c0, len)));
                    t = Math.Max(t, c1);
                    if (t >= len) break;
                }
                if (t < len - pixel) pieces.Add((a + u * t, b));
                foreach (var piece in pieces)
                {
                    result.Add(piece);
                    if (!add) continue;
                    var k = Key(piece.Item1, piece.Item2);
                    if (!_byLine.TryGetValue(k, out var l)) _byLine[k] = l = [];
                    l.Add(piece);
                }
            }
            return result;
        }
    }

    /// <summary>Extremos de tramos por cubetas de <c>tol</c>: busca en las 3 × 3 vecinas, así dos puntos casi iguales nunca caen en cubetas sin ver.</summary>
    private sealed class Ends
    {
        private readonly Dictionary<(long, long), List<(int Seg, bool AtA, Pt P)>> _buckets = [];
        private readonly double _tol;

        public Ends(List<(Pt A, Pt B)> segments, double tol)
        {
            _tol = tol;
            for (int i = 0; i < segments.Count; i++)
            {
                Put(segments[i].A, i, true);
                Put(segments[i].B, i, false);
            }
        }

        private (long, long) Key(Pt p) => ((long)Math.Floor(p.X / _tol), (long)Math.Floor(p.Y / _tol));

        private void Put(Pt p, int seg, bool atA)
        {
            var k = Key(p);
            if (!_buckets.TryGetValue(k, out var l)) _buckets[k] = l = [];
            l.Add((seg, atA, p));
        }

        public List<(int Seg, bool AtA, Pt P)> Near(Pt p)
        {
            var (kx, ky) = Key(p);
            var found = new List<(int, bool, Pt)>();
            for (long j = ky - 1; j <= ky + 1; j++)
                for (long i = kx - 1; i <= kx + 1; i++)
                    if (_buckets.TryGetValue((i, j), out var l))
                        foreach (var e in l) if (Math.Abs(e.P.X - p.X) <= _tol && Math.Abs(e.P.Y - p.Y) <= _tol) found.Add(e);
            return found;
        }
    }

    private static void Rasterize(float[] depth, int w, int h, double ax, double ay, double az, double bx, double by, double bz, double cx, double cy, double cz)
    {
        double area = (bx - ax) * (cy - ay) - (by - ay) * (cx - ax);
        if (Math.Abs(area) < 1e-12) return;
        int minX = Math.Max(0, (int)Math.Floor(Math.Min(ax, Math.Min(bx, cx)))), maxX = Math.Min(w - 1, (int)Math.Ceiling(Math.Max(ax, Math.Max(bx, cx))));
        int minY = Math.Max(0, (int)Math.Floor(Math.Min(ay, Math.Min(by, cy)))), maxY = Math.Min(h - 1, (int)Math.Ceiling(Math.Max(ay, Math.Max(by, cy))));
        double inv = 1 / area;
        for (int y = minY; y <= maxY; y++)
        {
            double sy = y + 0.5;
            for (int x = minX; x <= maxX; x++)
            {
                double sx = x + 0.5;
                double w0 = ((bx - sx) * (cy - sy) - (by - sy) * (cx - sx)) * inv;
                double w1 = ((cx - sx) * (ay - sy) - (cy - sy) * (ax - sx)) * inv;
                double w2 = 1 - w0 - w1;
                if (w0 < -1e-9 || w1 < -1e-9 || w2 < -1e-9) continue;
                float z = (float)(w0 * az + w1 * bz + w2 * cz);
                int i = y * w + x;
                if (z > depth[i]) depth[i] = z;
            }
        }
    }

    private static bool Covered(float[] depth, int w, int h, double x, double y, double z)
    {
        int cx = (int)Math.Floor(x), cy = (int)Math.Floor(y);
        for (int j = cy - 1; j <= cy + 1; j++)
            for (int i = cx - 1; i <= cx + 1; i++)
            {
                if (i < 0 || j < 0 || i >= w || j >= h) return false;
                if (!(depth[j * w + i] > z)) return false;
            }
        return true;
    }

    /// <summary>Une tramos colineales que se tocan (las aristas de un mismo borde partidas por la triangulación o por el muestreo).</summary>
    internal static List<(Pt A, Pt B)> Merge(List<(Pt A, Pt B)> segments, double tolerance)
    {
        var list = segments.Where(s => (s.B - s.A).Length > tolerance * 0.25).ToList();
        var ends = new Ends(list, tolerance);
        var gone = new bool[list.Count];
        var merged = new List<(Pt A, Pt B)>();
        for (int i = 0; i < list.Count; i++)
        {
            if (gone[i]) continue;
            gone[i] = true;
            var (a, b) = list[i];
            var u = (b - a).Unit;
            foreach (bool atB in new[] { true, false })
            {
                bool grew = true;
                while (grew)
                {
                    grew = false;
                    var end = atB ? b : a;
                    foreach (var (j, jAtA, _) in ends.Near(end))
                    {
                        if (gone[j]) continue;
                        var other = jAtA ? list[j].B : list[j].A;
                        var v = other - end;
                        if (v.Length < 1e-12 || Math.Abs(Pt.Cross(u, v.Unit)) > 0.01 || Pt.Dot(atB ? u : u * -1, v.Unit) < 0) continue;
                        if (atB) b = other; else a = other;
                        gone[j] = true;
                        grew = true;
                        break;
                    }
                }
            }
            merged.Add((a, b));
        }
        return merged;
    }

    private static bool Near(Pt a, Pt b, double tol) => Math.Abs(a.X - b.X) <= tol && Math.Abs(a.Y - b.Y) <= tol;

    // shortcut: una cadena que mezcla rectas y arcos tangentes (una ranura) sale toda en rectas; partirla por cambios de curvatura cuando haga falta acotar sus arcos.
    /// <summary>Escribe los tramos: los bucles que son circunferencias como círculos, las cadenas curvas abiertas como arcos y el resto como rectas.</summary>
    private static void Emit(Drawing2D d, Layer layer, List<(Pt A, Pt B)> segments, double pixel)
    {
        var used = new bool[segments.Count];
        foreach (var chain in Chains(segments, pixel))
        {
            var pts = chain.Points;
            if (pts.Count >= (chain.Closed ? 8 : 6) && FitCircle(pts, out var c, out double r) && Deviation(pts, c, r) <= Math.Max(0.02 * r, 2 * pixel) && r < 1e5)
            {
                if (chain.Closed) d.Circles.Add(new Circle(layer, c.X, c.Y, r));
                else d.Polylines.Add(Arc(layer, pts, c));
                foreach (int i in chain.Segments) used[i] = true;
            }
        }
        for (int i = 0; i < segments.Count; i++)
            if (!used[i]) Pen.Line(d, layer, segments[i].A.X, segments[i].A.Y, segments[i].B.X, segments[i].B.Y);
    }

    private static Polyline Arc(Layer layer, List<Pt> pts, Pt c)
    {
        double sweep = 0;
        for (int i = 1; i < pts.Count; i++)
        {
            double a0 = Math.Atan2(pts[i - 1].Y - c.Y, pts[i - 1].X - c.X), a1 = Math.Atan2(pts[i].Y - c.Y, pts[i].X - c.X);
            double da = a1 - a0;
            while (da > Math.PI) da -= 2 * Math.PI;
            while (da < -Math.PI) da += 2 * Math.PI;
            sweep += da;
        }
        return new Polyline(layer, [new Vertex(pts[0].X, pts[0].Y, Geometry2D.BulgeOf(sweep)), new Vertex(pts[^1].X, pts[^1].Y)], false);
    }

    /// <summary>Cadenas de tramos unidos por vértices de grado 2 (sin pasar por esquinas vivas de más de 40°).</summary>
    private static List<(List<Pt> Points, List<int> Segments, bool Closed)> Chains(List<(Pt A, Pt B)> segments, double tol)
    {
        var ends = new Ends(segments, tol);
        var seen = new bool[segments.Count];
        var chains = new List<(List<Pt>, List<int>, bool)>();
        for (int i = 0; i < segments.Count; i++)
        {
            if (seen[i]) continue;
            seen[i] = true;
            var pts = new LinkedList<Pt>([segments[i].A, segments[i].B]);
            var ids = new LinkedList<int>([i]);
            bool closed = false;
            foreach (bool forward in new[] { true, false })
            {
                while (true)
                {
                    var end = forward ? pts.Last!.Value : pts.First!.Value;
                    var prev = forward ? pts.Last!.Previous!.Value : pts.First!.Next!.Value;
                    int current = forward ? ids.Last!.Value : ids.First!.Value;
                    var near = ends.Near(end);
                    if (near.Count != 2) break;
                    var (seg, atA, _) = near[0].Seg == current ? near[1] : near[0];
                    if (seg == current) break;
                    if (seen[seg])
                    {
                        if (forward && seg == ids.First!.Value && ids.Count > 2) closed = true;
                        break;
                    }
                    var next = atA ? segments[seg].B : segments[seg].A;
                    if ((end - prev).Length < 1e-12 || (next - end).Length < 1e-12 || Pt.Dot((end - prev).Unit, (next - end).Unit) < Math.Cos(40 * Math.PI / 180)) break;
                    seen[seg] = true;
                    if (forward) { pts.AddLast(next); ids.AddLast(seg); } else { pts.AddFirst(next); ids.AddFirst(seg); }
                }
                if (closed) break;
            }
            var list = pts.ToList();
            if (closed && list.Count > 1 && Near(list[0], list[^1], tol)) list.RemoveAt(list.Count - 1);
            chains.Add((list, [.. ids], closed));
        }
        return chains;
    }

    /// <summary>Ajuste algebraico de Kåsa: el círculo que minimiza la suma de (|p − c|² − r²)².</summary>
    internal static bool FitCircle(IReadOnlyList<Pt> pts, out Pt center, out double radius)
    {
        double mx = pts.Average(p => p.X), my = pts.Average(p => p.Y);
        double suu = 0, svv = 0, suv = 0, suuu = 0, svvv = 0, suvv = 0, svuu = 0;
        foreach (var p in pts)
        {
            double u = p.X - mx, v = p.Y - my;
            suu += u * u; svv += v * v; suv += u * v;
            suuu += u * u * u; svvv += v * v * v; suvv += u * v * v; svuu += v * u * u;
        }
        double det = suu * svv - suv * suv;
        if (Math.Abs(det) < 1e-18)
        {
            center = default;
            radius = 0;
            return false;
        }
        double bu = (suuu + suvv) / 2, bv = (svvv + svuu) / 2;
        double uc = (bu * svv - bv * suv) / det, vc = (suu * bv - suv * bu) / det;
        center = new Pt(mx + uc, my + vc);
        radius = Math.Sqrt(uc * uc + vc * vc + (suu + svv) / pts.Count);
        return true;
    }

    private static double Deviation(IReadOnlyList<Pt> pts, Pt c, double r) => pts.Max(p => Math.Abs((p - c).Length - r));

    /// <summary>Las visibles, píxel a píxel y por dirección (8 sectores de 22,5°): una oculta se salta donde repite una visible de igual dirección.</summary>
    private sealed class LineMask(int w, int h, double ox, double oy, double pixel)
    {
        private readonly byte[] _bits = new byte[w * h];

        public List<(Pt A, Pt B)> Keep(List<(Pt A, Pt B)> segments, double tol)
        {
            var kept = new List<(Pt A, Pt B)>();
            foreach (var (a, b) in segments.OrderByDescending(s => (s.B - s.A).Length))
            {
                double angle = Math.Atan2(b.Y - a.Y, b.X - a.X);
                if (angle < 0) angle += Math.PI;
                int sector = (int)(angle / (Math.PI / 8) + 0.5) % 8;
                byte bit = (byte)(1 << sector), near = (byte)(bit | (1 << ((sector + 1) % 8)) | (1 << ((sector + 7) % 8)));
                double length = (b - a).Length;
                int n = Math.Max(1, (int)Math.Ceiling(length / pixel));
                var free = new bool[n];
                for (int k = 0; k < n; k++)
                {
                    var p = a + (b - a) * ((k + 0.5) / n);
                    free[k] = !Test(p, near);
                }
                int s = 0;
                while (s < n)
                {
                    if (!free[s]) { s++; continue; }
                    int e = s;
                    while (e < n && free[e]) e++;
                    var pa = a + (b - a) * ((double)s / n);
                    var pb = a + (b - a) * ((double)e / n);
                    if ((pb - pa).Length > tol) kept.Add((pa, pb));
                    s = e;
                }
            }
            return kept;
        }

        public void Mark(List<(Pt A, Pt B)> segments)
        {
            foreach (var (a, b) in segments)
            {
                double angle = Math.Atan2(b.Y - a.Y, b.X - a.X);
                if (angle < 0) angle += Math.PI;
                byte bit = (byte)(1 << ((int)(angle / (Math.PI / 8) + 0.5) % 8));
                int n = Math.Max(1, (int)Math.Ceiling((b - a).Length / pixel));
                for (int k = 0; k <= n; k++) Mark(a + (b - a) * ((double)k / n), bit);
            }
        }

        private bool Test(Pt p, byte bits)
        {
            int x = (int)Math.Floor((p.X - ox) / pixel), y = (int)Math.Floor((p.Y - oy) / pixel);
            return x >= 0 && y >= 0 && x < w && y < h && (_bits[y * w + x] & bits) != 0;
        }

        private void Mark(Pt p, byte bit)
        {
            int x = (int)Math.Floor((p.X - ox) / pixel), y = (int)Math.Floor((p.Y - oy) / pixel);
            for (int j = y - 1; j <= y + 1; j++)
                for (int i = x - 1; i <= x + 1; i++)
                    if (i >= 0 && j >= 0 && i < w && j < h) _bits[j * w + i] |= bit;
        }
    }
}
