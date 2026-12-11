// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

namespace Unicomp.Core.Fabrication;

/// <summary>
/// Desplazamiento de contornos cerrados de rectas y arcos (diseno-mecanica.md §6): cada tramo se desplaza d (positivo = hacia
/// fuera de la región que encierra), las rectas en paralelo y los arcos con el radio ± d, y cada vértice nuevo es el corte de los
/// dos tramos vecinos más cercano al original (inglete entre rectas, como el offset() de mecanica.py). Si dos tramos con un arco
/// se separan en una esquina saliente, la esquina se redondea con radio |d| alrededor del vértice.
/// </summary>
// shortcut: no quita los bucles que nacen cuando d es mayor que un detalle (un diente de menos de 2d); el kerf (≈ 0,1 mm) nunca lo es.
public static class KerfOffset
{
    private const double Eps = 1e-9;

    /// <summary>Compensación de kerf de un dibujo de corte: contornos exteriores +k/2 y agujeros −k/2; lo abierto y las otras capas no cambian.</summary>
    public static Drawing2D Compensate(Drawing2D drawing, double kerf)
    {
        ArgumentNullException.ThrowIfNull(drawing);
        if (kerf == 0) return drawing;
        var loops = drawing.Polylines.Where(p => p.Layer == Layer.Cut && p.Closed).Select(p => (Source: (object)p, Flat: Geometry2D.Flatten(p)))
            .Concat(drawing.Circles.Where(c => c.Layer == Layer.Cut).Select(c => (Source: (object)c, Flat: Geometry2D.Flatten(Geometry2D.CircleAsPolyline(c)))))
            .ToList();
        int Depth(object source, List<Pt> flat) => loops.Count(o => !ReferenceEquals(o.Source, source) && Geometry2D.Contains(o.Flat, flat[0]));
        var d = new Drawing2D();
        d.Texts.AddRange(drawing.Texts);
        foreach (var p in drawing.Polylines)
        {
            if (p.Layer != Layer.Cut || !p.Closed)
            {
                d.Polylines.Add(p);
                continue;
            }

            double sign = Depth(p, Geometry2D.Flatten(p)) % 2 == 0 ? 1 : -1;
            d.Polylines.Add(p with { Vertices = Offset(p.Vertices, sign * kerf / 2) });
        }

        foreach (var c in drawing.Circles)
        {
            if (c.Layer != Layer.Cut)
            {
                d.Circles.Add(c);
                continue;
            }

            double sign = Depth(c, Geometry2D.Flatten(Geometry2D.CircleAsPolyline(c))) % 2 == 0 ? 1 : -1;
            d.Circles.Add(c with { R = c.R + sign * kerf / 2 });
        }

        return d;
    }

    /// <summary>Contorno cerrado desplazado <paramref name="d"/> hacia fuera (d &lt; 0: hacia dentro), con el mismo sentido de giro.</summary>
    public static IReadOnlyList<Vertex> Offset(IReadOnlyList<Vertex> loop, double d)
    {
        ArgumentNullException.ThrowIfNull(loop);
        var v = Clean(loop);
        int n = v.Count;
        if (n < 2) throw new ArgumentException("Un contorno necesita al menos dos vértices.", nameof(loop));
        double s = Geometry2D.Area(v) >= 0 ? 1 : -1;
        var segs = new Seg[n];
        for (int i = 0; i < n; i++) segs[i] = Seg.Of(v[i], v[(i + 1) % n], d * s);

        // Vértices nuevos: el corte del tramo anterior con el siguiente (o una esquina redonda si no se cortan).
        var corner = new List<Pt>[n];
        for (int i = 0; i < n; i++)
        {
            Seg prev = segs[(i - 1 + n) % n], next = segs[i];
            var original = v[i].P;
            corner[i] = Join(prev, next, original, d, s);
        }

        var result = new List<Vertex>();
        for (int i = 0; i < n; i++)
        {
            var pts = corner[i];
            // Entre los puntos de una esquina redonda va un arco de radio |d| alrededor del vértice original.
            for (int k = 0; k < pts.Count - 1; k++)
            {
                double a0 = Math.Atan2(pts[k].Y - v[i].Y, pts[k].X - v[i].X), a1 = Math.Atan2(pts[k + 1].Y - v[i].Y, pts[k + 1].X - v[i].X);
                double sweep = Normalize(a1 - a0, s);
                result.Add(new Vertex(pts[k].X, pts[k].Y, Geometry2D.BulgeOf(sweep)));
            }

            var start = pts[^1];
            var end = corner[(i + 1) % n][0];
            result.Add(new Vertex(start.X, start.Y, segs[i].BulgeBetween(start, end)));
        }

        return result;
    }

    /// <summary>Barrido entre −2π y 2π con el signo de giro del contorno.</summary>
    private static double Normalize(double sweep, double sign)
    {
        while (sign > 0 && sweep < 0) sweep += 2 * Math.PI;
        while (sign < 0 && sweep > 0) sweep -= 2 * Math.PI;
        return sweep;
    }

    private static List<Pt> Join(Seg prev, Seg next, Pt original, double d, double s)
    {
        if (!prev.IsArc && !next.IsArc)
        {
            double den = Pt.Cross(prev.Dir, next.Dir);
            if (Math.Abs(den) < 1e-12) return [next.Start];
            double t = Pt.Cross(next.Start - prev.Start, next.Dir) / den;
            return [prev.Start + prev.Dir * t];
        }

        var candidates = Intersections(prev, next);
        if (candidates.Count > 0)
        {
            var best = candidates.MinBy(c => (c - original).Length);
            // Un corte lejos (más de 4d) es de la otra rama del círculo: la esquina se redondea.
            if ((best - original).Length <= 4 * Math.Abs(d) + Eps) return [best];
        }

        var a = prev.EndPoint();
        var b = next.StartPoint();
        return (a - b).Length < 1e-9 ? [a] : [a, b];
    }

    private static List<Pt> Intersections(Seg p, Seg q)
    {
        if (p.IsArc && q.IsArc) return CircleCircle(p.Center, p.Radius, q.Center, q.Radius);
        var (line, arc) = p.IsArc ? (q, p) : (p, q);
        return LineCircle(line.Start, line.Dir, arc.Center, arc.Radius);
    }

    private static List<Pt> LineCircle(Pt o, Pt dir, Pt c, double r)
    {
        var f = o - c;
        double b = Pt.Dot(f, dir), cc = Pt.Dot(f, f) - r * r, disc = b * b - cc;
        if (disc < -1e-12) return [];
        double sq = Math.Sqrt(Math.Max(0, disc));
        return [o + dir * (-b - sq), o + dir * (-b + sq)];
    }

    private static List<Pt> CircleCircle(Pt c0, double r0, Pt c1, double r1)
    {
        var dv = c1 - c0;
        double dist = dv.Length;
        if (dist < 1e-12 || dist > r0 + r1 + 1e-9 || dist < Math.Abs(r0 - r1) - 1e-9) return [];
        double a = (r0 * r0 - r1 * r1 + dist * dist) / (2 * dist), h = Math.Sqrt(Math.Max(0, r0 * r0 - a * a));
        var m = c0 + dv.Unit * a;
        return [m + dv.Unit.Left * h, m - dv.Unit.Left * h];
    }

    /// <summary>Quita vértices repetidos y los intermedios de rectas colineales (como limpiar() de mecanica.py).</summary>
    private static List<Vertex> Clean(IReadOnlyList<Vertex> loop)
    {
        var v = new List<Vertex>();
        foreach (var p in loop)
            if (v.Count == 0 || (p.P - v[^1].P).Length > 1e-6) v.Add(p);
            else v[^1] = v[^1] with { Bulge = p.Bulge };
        if (v.Count > 1 && (v[0].P - v[^1].P).Length <= 1e-6) v.RemoveAt(v.Count - 1);
        bool changed = true;
        while (changed && v.Count > 3)
        {
            changed = false;
            for (int i = 0; i < v.Count; i++)
            {
                Vertex a = v[(i - 1 + v.Count) % v.Count], b = v[i], c = v[(i + 1) % v.Count];
                if (a.Bulge != 0 || b.Bulge != 0) continue;
                Pt ab = b.P - a.P, bc = c.P - b.P;
                if (Math.Abs(Pt.Cross(ab, bc)) < 1e-9 && Pt.Dot(ab, bc) > 0)
                {
                    v.RemoveAt(i);
                    changed = true;
                    break;
                }
            }
        }

        return v;
    }

    /// <summary>Tramo desplazado: una recta (Start, Dir unitario) o un arco (Center, Radius, sentido).</summary>
    private readonly record struct Seg(bool IsArc, Pt Start, Pt Dir, double Length, Pt Center, double Radius, double Sweep, Pt OrigA, Pt OrigB)
    {
        public static Seg Of(Vertex a, Vertex b, double outward)
        {
            if (a.Bulge == 0)
            {
                var dir = (b.P - a.P).Unit;
                // Afuera es a la derecha en un contorno antihorario: outward ya trae el signo del giro.
                var shift = new Pt(dir.Y, -dir.X) * outward;
                return new Seg(false, a.P + shift, dir, (b.P - a.P).Length, default, 0, 0, a.P, b.P);
            }

            var (c, r) = Geometry2D.Arc(a.P, b.P, a.Bulge);
            double sweep = Geometry2D.Sweep(a.Bulge);
            double radius = r + outward * Math.Sign(sweep);
            return new Seg(true, default, default, 0, c, radius, sweep, a.P, b.P);
        }

        public Pt EndPoint() => IsArc ? Center + (OrigB - Center).Unit * Radius : Start + Dir * Length;

        public Pt StartPoint() => IsArc ? Center + (OrigA - Center).Unit * Radius : Start;

        /// <summary>Abultamiento del tramo desplazado entre sus dos vértices nuevos.</summary>
        public double BulgeBetween(Pt from, Pt to)
        {
            if (!IsArc) return 0;
            double a0 = Math.Atan2(from.Y - Center.Y, from.X - Center.X), a1 = Math.Atan2(to.Y - Center.Y, to.X - Center.X);
            double sweep = a1 - a0;
            // Mismo sentido que el original y, entre las vueltas posibles, la más cercana a su barrido.
            double best = sweep;
            for (int k = -2; k <= 2; k++)
            {
                double cand = sweep + k * 2 * Math.PI;
                if (Math.Sign(cand) == Math.Sign(Sweep) && Math.Abs(cand - Sweep) < Math.Abs(best - Sweep)) best = cand;
            }

            if (Math.Sign(best) != Math.Sign(Sweep)) best = Sweep;
            return Geometry2D.BulgeOf(best);
        }
    }
}
