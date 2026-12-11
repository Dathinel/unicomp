// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Cad.Kernel;

namespace Unicomp.Core.Cad;

/// <summary>
/// La banda de espesor alrededor de una cadena abierta de líneas y arcos (lámina fina y nervio): sus dos desfases unidos en
/// las esquinas (inglete entre rectas; intersección exacta si hay arcos) y cerrados con un tramo recto en cada extremo.
/// </summary>
public static class ThinStrip
{
    private const double Tol = 1e-7;

    private readonly record struct Curve(bool IsArc, (double X, double Y) A, (double X, double Y) B, (double X, double Y) C, double R, bool Ccw);

    /// <summary>
    /// El lazo cerrado de la banda. <paramref name="side"/>: «mid» (mitad a cada lado), «left» o «right» (todo a un lado del
    /// sentido de la cadena). Las caras salen nombradas <c>S1.L2:l</c>, <c>S1.L2:r</c>, <c>…:start</c> y <c>…:end</c>.
    /// </summary>
    public static List<NamedSegment> Build(SketchChain chain, double thickness, string side)
    {
        ArgumentNullException.ThrowIfNull(chain);
        if (thickness <= 0) throw new FeatureException("El espesor tiene que ser mayor que 0.");
        var (dl, dr) = side switch
        {
            "mid" => (thickness / 2, thickness / 2),
            "left" => (thickness, 0.0),
            "right" => (0.0, thickness),
            _ => throw new FeatureException($"«{side}» no es un lado (mid, left o right)."),
        };
        var curves = Orient(chain.Segments);
        var left = Offset(curves, dl);
        var right = Offset(curves, -dr);
        var loop = new List<NamedSegment>();
        for (int i = 0; i < curves.Count; i++) loop.Add(Emit(left[i], chain.Segments[i].Entity + ":l"));
        loop.Add(new NamedSegment(ProfileSegment.Line(left[^1].B.X, left[^1].B.Y, right[^1].B.X, right[^1].B.Y), chain.Segments[^1].Entity + ":end"));
        for (int i = curves.Count - 1; i >= 0; i--) loop.Add(Emit(right[i], chain.Segments[i].Entity + ":r"));
        loop.Add(new NamedSegment(ProfileSegment.Line(right[0].A.X, right[0].A.Y, left[0].A.X, left[0].A.Y), chain.Segments[0].Entity + ":start"));
        return loop;
    }

    /// <summary>
    /// La pared de espesor de un lazo cerrado (lámina fina de un perfil cerrado, como en SolidWorks: esquinas vivas). <paramref name="side"/>:
    /// «inside», «outside» o «mid». Devuelve el lazo exterior y el interior (agujero).
    /// </summary>
    public static (List<NamedSegment> Outer, List<NamedSegment> Inner) Ring(SketchLoop loop, double thickness, string side)
    {
        ArgumentNullException.ThrowIfNull(loop);
        if (thickness <= 0) throw new FeatureException("El espesor tiene que ser mayor que 0.");
        var (inward, outward) = side switch
        {
            "inside" => (thickness, 0.0),
            "outside" => (0.0, thickness),
            "mid" => (thickness / 2, thickness / 2),
            _ => throw new FeatureException($"«{side}» no es un lado (inside, outside o mid)."),
        };
        var first = loop.Segments[0];
        if (first.Segment.Kind == ProfileSegmentKind.Circle)
        {
            var c = first.Segment;
            if (c.R - inward <= Tol) throw new FeatureException("El espesor es mayor que el radio.");
            return ([new NamedSegment(ProfileSegment.Circle(c.Cx, c.Cy, c.R + outward), first.Entity + ":r")],
                [new NamedSegment(ProfileSegment.Circle(c.Cx, c.Cy, c.R - inward), first.Entity + ":l")]);
        }
        var curves = Orient(loop.Segments);
        // Antihorario: el interior queda a la izquierda del recorrido.
        bool ccw = loop.Area > 0;
        var (dl, dr) = ccw ? (inward, outward) : (outward, inward);
        var left = Offset(curves, dl, closed: true);
        var right = Offset(curves, -dr, closed: true);
        var l = left.Select((cv, i) => Emit(cv, loop.Segments[i].Entity + ":l")).ToList();
        var r = right.Select((cv, i) => Emit(cv, loop.Segments[i].Entity + ":r")).ToList();
        return ccw ? (r, l) : (l, r);
    }

    /// <summary>
    /// El punto medio del tramo central de la cadena y la normal unitaria a su izquierda, en el sentido de la cadena (el mismo de
    /// <see cref="Build"/>): en un arco, sobre el arco y no sobre su cuerda.
    /// </summary>
    public static ((double X, double Y) Point, (double X, double Y) Left) Middle(SketchChain chain)
    {
        ArgumentNullException.ThrowIfNull(chain);
        var cv = Orient(chain.Segments)[chain.Segments.Count / 2];
        if (!cv.IsArc) return (((cv.A.X + cv.B.X) / 2, (cv.A.Y + cv.B.Y) / 2), LeftNormal(cv.A, cv.B));
        double a0 = Math.Atan2(cv.A.Y - cv.C.Y, cv.A.X - cv.C.X), a1 = Math.Atan2(cv.B.Y - cv.C.Y, cv.B.X - cv.C.X);
        double sweep = cv.Ccw ? a1 - a0 : a0 - a1;
        while (sweep <= 1e-12) sweep += 2 * Math.PI;
        double mid = cv.Ccw ? a0 + sweep / 2 : a0 - sweep / 2;
        // Al recorrer un arco antihorario la izquierda mira al centro.
        double inward = cv.Ccw ? -1 : 1;
        return ((cv.C.X + cv.R * Math.Cos(mid), cv.C.Y + cv.R * Math.Sin(mid)), (inward * Math.Cos(mid), inward * Math.Sin(mid)));
    }

    /// <summary>Los tramos en el sentido de la cadena (del primero al último), con el sentido de giro de cada arco.</summary>
    private static List<Curve> Orient(IReadOnlyList<NamedSegment> segs)
    {
        var result = new List<Curve>();
        (double X, double Y)? at = null;
        for (int i = 0; i < segs.Count; i++)
        {
            var s = segs[i].Segment;
            if (s.Kind == ProfileSegmentKind.Circle) throw new FeatureException("Una circunferencia no es una cadena abierta.");
            (double X, double Y) p = (s.X1, s.Y1), q = (s.X2, s.Y2);
            bool forward;
            if (at is { } a) forward = Dist(a, p) <= Dist(a, q);
            else if (segs.Count > 1)
            {
                var n = segs[1].Segment;
                forward = Math.Min(Dist(q, (n.X1, n.Y1)), Dist(q, (n.X2, n.Y2))) <= Math.Min(Dist(p, (n.X1, n.Y1)), Dist(p, (n.X2, n.Y2)));
            }
            else forward = true;
            var (from, to) = forward ? (p, q) : (q, p);
            bool arc = s.Kind == ProfileSegmentKind.Arc;
            result.Add(new Curve(arc, from, to, (s.Cx, s.Cy), arc ? Dist(p, (s.Cx, s.Cy)) : 0, forward));
            at = to;
        }
        return result;
    }

    /// <summary>Desfase a la izquierda (d &gt; 0) o a la derecha (d &lt; 0) de cada tramo, recortado en las esquinas.</summary>
    private static List<Curve> Offset(List<Curve> curves, double d, bool closed = false)
    {
        var shifted = curves.Select(cv =>
        {
            if (!cv.IsArc)
            {
                var n = LeftNormal(cv.A, cv.B);
                return cv with { A = Add(cv.A, n, d), B = Add(cv.B, n, d) };
            }
            // Al recorrer un arco antihorario la izquierda mira al centro.
            double r = cv.Ccw ? cv.R - d : cv.R + d;
            if (r <= Tol) throw new FeatureException("El espesor es mayor que el radio de un arco de la cadena.");
            return cv with { R = r, A = OnCircle(cv.C, r, cv.A), B = OnCircle(cv.C, r, cv.B) };
        }).ToList();
        for (int i = 0; i + 1 < shifted.Count; i++)
        {
            var corner = curves[i].B;
            var j = Joint(shifted[i], shifted[i + 1], corner);
            shifted[i] = shifted[i] with { B = j };
            shifted[i + 1] = shifted[i + 1] with { A = j };
        }
        if (closed && shifted.Count > 1)
        {
            var j = Joint(shifted[^1], shifted[0], curves[^1].B);
            shifted[^1] = shifted[^1] with { B = j };
            shifted[0] = shifted[0] with { A = j };
        }
        return shifted;
    }

    private static (double X, double Y) Joint(Curve a, Curve b, (double X, double Y) corner)
    {
        if (Dist(a.B, b.A) <= 1e-9) return a.B;
        var candidates = new List<(double X, double Y)>();
        if (!a.IsArc && !b.IsArc) candidates.AddRange(LineLine(a, b));
        else if (a.IsArc && b.IsArc) candidates.AddRange(CircleCircle(a.C, a.R, b.C, b.R));
        else
        {
            var (line, arc) = a.IsArc ? (b, a) : (a, b);
            candidates.AddRange(LineCircle(line, arc.C, arc.R));
        }
        if (candidates.Count == 0) throw new FeatureException("Los desfases de dos tramos de la cadena no se cortan: baje el espesor.");
        return candidates.MinBy(p => Dist(p, corner));
    }

    private static IEnumerable<(double X, double Y)> LineLine(Curve a, Curve b)
    {
        double dx1 = a.B.X - a.A.X, dy1 = a.B.Y - a.A.Y, dx2 = b.B.X - b.A.X, dy2 = b.B.Y - b.A.Y;
        double den = dx1 * dy2 - dy1 * dx2;
        if (Math.Abs(den) < 1e-12) yield return a.B;
        else
        {
            double t = ((b.A.X - a.A.X) * dy2 - (b.A.Y - a.A.Y) * dx2) / den;
            yield return (a.A.X + t * dx1, a.A.Y + t * dy1);
        }
    }

    private static IEnumerable<(double X, double Y)> LineCircle(Curve line, (double X, double Y) c, double r)
    {
        double dx = line.B.X - line.A.X, dy = line.B.Y - line.A.Y, fx = line.A.X - c.X, fy = line.A.Y - c.Y;
        double a = dx * dx + dy * dy, b = 2 * (fx * dx + fy * dy), k = fx * fx + fy * fy - r * r, disc = b * b - 4 * a * k;
        if (disc < 0 || a < 1e-18) yield break;
        double s = Math.Sqrt(disc);
        foreach (double t in new[] { (-b - s) / (2 * a), (-b + s) / (2 * a) }) yield return (line.A.X + t * dx, line.A.Y + t * dy);
    }

    private static IEnumerable<(double X, double Y)> CircleCircle((double X, double Y) c1, double r1, (double X, double Y) c2, double r2)
    {
        double d = Dist(c1, c2);
        if (d < 1e-12 || d > r1 + r2 || d < Math.Abs(r1 - r2)) yield break;
        double a = (r1 * r1 - r2 * r2 + d * d) / (2 * d), h = Math.Sqrt(Math.Max(0, r1 * r1 - a * a));
        double mx = c1.X + a * (c2.X - c1.X) / d, my = c1.Y + a * (c2.Y - c1.Y) / d;
        yield return (mx + h * (c2.Y - c1.Y) / d, my - h * (c2.X - c1.X) / d);
        yield return (mx - h * (c2.Y - c1.Y) / d, my + h * (c2.X - c1.X) / d);
    }

    private static NamedSegment Emit(Curve cv, string entity)
    {
        if (!cv.IsArc) return new NamedSegment(ProfileSegment.Line(cv.A.X, cv.A.Y, cv.B.X, cv.B.Y), entity);
        // El kernel quiere los arcos antihorarios: si la cadena lo recorre al revés, va de B a A.
        var (from, to) = cv.Ccw ? (cv.A, cv.B) : (cv.B, cv.A);
        return new NamedSegment(ProfileSegment.Arc(from.X, from.Y, to.X, to.Y, cv.C.X, cv.C.Y), entity);
    }

    private static (double X, double Y) LeftNormal((double X, double Y) a, (double X, double Y) b)
    {
        double dx = b.X - a.X, dy = b.Y - a.Y, l = Math.Sqrt(dx * dx + dy * dy);
        return (-dy / l, dx / l);
    }

    private static (double X, double Y) OnCircle((double X, double Y) c, double r, (double X, double Y) toward)
    {
        double dx = toward.X - c.X, dy = toward.Y - c.Y, l = Math.Sqrt(dx * dx + dy * dy);
        return (c.X + r * dx / l, c.Y + r * dy / l);
    }

    private static (double X, double Y) Add((double X, double Y) p, (double X, double Y) n, double d) => (p.X + n.X * d, p.Y + n.Y * d);

    private static double Dist((double X, double Y) a, (double X, double Y) b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));
}
