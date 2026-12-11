// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

namespace Unicomp.Core.Fabrication;

/// <summary>
/// Capa de un dibujo (diseno-mecanica.md §6 y §7): corte, grabado, doblez, pegante y referencia (no se corta) para fabricar; y para los
/// planos, las líneas de ISO 128-20/24: contorno visible (continua gruesa), oculta (trazos fina), eje (trazo largo y punto fina),
/// fina (cotas, rayado, rótulos) y marco (continua de 0,7 mm de ISO 5457).
/// </summary>
public enum Layer { Cut, Engrave, Fold, Glue, Reference, Visible, Hidden, Center, Thin, Frame }

/// <summary>Punto de una polilínea en mm (y hacia arriba) con el abultamiento del tramo que sale de él (DXF: tan(θ/4), positivo = antihorario).</summary>
public readonly record struct Vertex(double X, double Y, double Bulge = 0)
{
    public Pt P => new(X, Y);
}

public readonly record struct Pt(double X, double Y)
{
    public static Pt operator +(Pt a, Pt b) => new(a.X + b.X, a.Y + b.Y);
    public static Pt operator -(Pt a, Pt b) => new(a.X - b.X, a.Y - b.Y);
    public static Pt operator *(Pt a, double s) => new(a.X * s, a.Y * s);
    public static Pt Add(Pt a, Pt b) => a + b;
    public static Pt Subtract(Pt a, Pt b) => a - b;
    public static Pt Multiply(Pt a, double s) => a * s;
    public double Length => Math.Sqrt(X * X + Y * Y);
    public static double Cross(Pt a, Pt b) => a.X * b.Y - a.Y * b.X;
    public static double Dot(Pt a, Pt b) => a.X * b.X + a.Y * b.Y;
    public Pt Unit => this * (1 / Length);

    /// <summary>Normal a la izquierda del avance.</summary>
    public Pt Left => new(-Y, X);

    // El ToString de un record imprimiría Unit y Left, que son Pt, y así sin fin.
    public override string ToString() => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"({X}, {Y})");
}

/// <summary>Polilínea con tramos rectos o de arco; cerrada, el último vértice vuelve al primero.</summary>
public sealed record Polyline(Layer Layer, IReadOnlyList<Vertex> Vertices, bool Closed)
{
    /// <summary>Relleno (las puntas de flecha de las cotas): PDF «f», DXF SOLID.</summary>
    public bool Filled { get; init; }

    public int SegmentCount => Closed ? Vertices.Count : Vertices.Count - 1;

    public (Vertex A, Vertex B) Segment(int i) => (Vertices[i], Vertices[(i + 1) % Vertices.Count]);
}

public sealed record Circle(Layer Layer, double X, double Y, double R)
{
    public Pt Center => new(X, Y);
}

/// <summary>Texto centrado en (X, Y), alto de letra en mm y giro en grados (antihorario).</summary>
public sealed record TextItem(Layer Layer, double X, double Y, double Height, string Value, double Angle = 0)
{
    /// <summary>Dónde cae (X, Y) a lo largo del texto: 0 al principio, 0,5 en el centro (lo de siempre), 1 al final. En vertical, siempre al medio.</summary>
    public double Anchor { get; init; } = 0.5;

    public bool Bold { get; init; }
}

/// <summary>Un dibujo 2D en mm (diseno-mecanica.md §1, punto 4): la misma fuente para el SVG, el DXF, el PDF y la pantalla.</summary>
public sealed class Drawing2D
{
    public List<Polyline> Polylines { get; } = [];
    public List<Circle> Circles { get; } = [];
    public List<TextItem> Texts { get; } = [];

    public void Add(Drawing2D other)
    {
        ArgumentNullException.ThrowIfNull(other);
        Polylines.AddRange(other.Polylines);
        Circles.AddRange(other.Circles);
        Texts.AddRange(other.Texts);
    }

    /// <summary>Caja de lo que se corta, dobla, pega o marca (los textos no cuentan, como en mecanica.py).</summary>
    public (Pt Min, Pt Max) Bounds()
    {
        double x0 = double.MaxValue, y0 = double.MaxValue, x1 = double.MinValue, y1 = double.MinValue;
        void Grow(double x, double y)
        {
            x0 = Math.Min(x0, x);
            y0 = Math.Min(y0, y);
            x1 = Math.Max(x1, x);
            y1 = Math.Max(y1, y);
        }

        foreach (var p in Polylines)
        {
            for (int i = 0; i < p.Vertices.Count; i++) Grow(p.Vertices[i].X, p.Vertices[i].Y);
            for (int i = 0; i < p.SegmentCount; i++)
            {
                var (a, b) = p.Segment(i);
                if (a.Bulge == 0) continue;
                foreach (var q in Geometry2D.ArcExtremes(a.P, b.P, a.Bulge)) Grow(q.X, q.Y);
            }
        }

        foreach (var c in Circles)
        {
            Grow(c.X - c.R, c.Y - c.R);
            Grow(c.X + c.R, c.Y + c.R);
        }

        return x0 > x1 ? (default, default) : (new Pt(x0, y0), new Pt(x1, y1));
    }

    /// <summary>Copia girada 90° antihorario si <paramref name="rotate"/> y movida para que su caja empiece en (x, y).</summary>
    public Drawing2D Placed(double x, double y, bool rotate)
    {
        var turned = rotate ? Transformed(p => new Pt(-p.Y, p.X), 90) : this;
        var (min, _) = turned.Bounds();
        return turned.Transformed(p => new Pt(p.X + x - min.X, p.Y + y - min.Y), 0);
    }

    /// <summary>Copia con cada punto transformado (un giro o una traslación: el abultamiento no cambia).</summary>
    public Drawing2D Transformed(Func<Pt, Pt> map, double angleDegrees)
    {
        ArgumentNullException.ThrowIfNull(map);
        var d = new Drawing2D();
        foreach (var p in Polylines)
            d.Polylines.Add(p with { Vertices = [.. p.Vertices.Select(v => { var q = map(v.P); return new Vertex(q.X, q.Y, v.Bulge); })] });
        foreach (var c in Circles)
        {
            var q = map(c.Center);
            d.Circles.Add(c with { X = q.X, Y = q.Y });
        }

        foreach (var t in Texts)
        {
            var q = map(new Pt(t.X, t.Y));
            d.Texts.Add(t with { X = q.X, Y = q.Y, Angle = t.Angle + angleDegrees });
        }

        return d;
    }
}

/// <summary>Geometría de tramos con abultamiento.</summary>
public static class Geometry2D
{
    /// <summary>Ángulo barrido (con signo, antihorario positivo) de un tramo de abultamiento b.</summary>
    public static double Sweep(double bulge) => 4 * Math.Atan(bulge);

    public static double BulgeOf(double sweep) => Math.Tan(sweep / 4);

    /// <summary>Centro y radio del arco de a a b con abultamiento b ≠ 0.</summary>
    public static (Pt Center, double Radius) Arc(Pt a, Pt b, double bulge)
    {
        var chord = b - a;
        double c = chord.Length;
        var mid = (a + b) * 0.5;
        var center = mid + chord.Unit.Left * (c / 2 * (1 - bulge * bulge) / (2 * bulge));
        return (center, (a - center).Length);
    }

    /// <summary>Puntos del arco en 0°, 90°, 180° y 270° que caen dentro del tramo (para la caja).</summary>
    public static IEnumerable<Pt> ArcExtremes(Pt a, Pt b, double bulge)
    {
        var (c, r) = Arc(a, b, bulge);
        double start = Math.Atan2(a.Y - c.Y, a.X - c.X), sweep = Sweep(bulge);
        for (int k = 0; k < 4; k++)
        {
            double ang = k * Math.PI / 2;
            if (Within(start, sweep, ang)) yield return new Pt(c.X + r * Math.Cos(ang), c.Y + r * Math.Sin(ang));
        }
    }

    /// <summary>¿El ángulo cae dentro del barrido que empieza en start?</summary>
    public static bool Within(double start, double sweep, double angle)
    {
        double d = angle - start;
        if (sweep >= 0)
        {
            d = ((d % (2 * Math.PI)) + 2 * Math.PI) % (2 * Math.PI);
            return d <= sweep + 1e-12;
        }

        d = ((-d % (2 * Math.PI)) + 2 * Math.PI) % (2 * Math.PI);
        return d <= -sweep + 1e-12;
    }

    /// <summary>Área con signo (positiva antihoraria), con los segmentos circulares de los arcos.</summary>
    public static double Area(IReadOnlyList<Vertex> loop)
    {
        ArgumentNullException.ThrowIfNull(loop);
        double s = 0;
        for (int i = 0; i < loop.Count; i++)
        {
            Vertex a = loop[i], b = loop[(i + 1) % loop.Count];
            s += Pt.Cross(a.P, b.P) / 2;
            if (a.Bulge != 0)
            {
                double t = Sweep(a.Bulge);
                var (_, r) = Arc(a.P, b.P, a.Bulge);
                s += r * r / 2 * (t - Math.Sin(t));
            }
        }

        return s;
    }

    /// <summary>Puntos de la polilínea con los arcos partidos en tramos de como mucho <paramref name="maxAngle"/> radianes.</summary>
    public static List<Pt> Flatten(Polyline p, double maxAngle = Math.PI / 36)
    {
        ArgumentNullException.ThrowIfNull(p);
        var pts = new List<Pt>();
        for (int i = 0; i < p.SegmentCount; i++)
        {
            var (a, b) = p.Segment(i);
            pts.Add(a.P);
            if (a.Bulge == 0) continue;
            var (c, r) = Arc(a.P, b.P, a.Bulge);
            double start = Math.Atan2(a.Y - c.Y, a.X - c.X), sweep = Sweep(a.Bulge);
            int n = Math.Max(2, (int)Math.Ceiling(Math.Abs(sweep) / maxAngle));
            for (int k = 1; k < n; k++) pts.Add(new Pt(c.X + r * Math.Cos(start + sweep * k / n), c.Y + r * Math.Sin(start + sweep * k / n)));
        }

        if (!p.Closed) pts.Add(p.Vertices[^1].P);
        return pts;
    }

    /// <summary>¿El punto está dentro del contorno (par e impar sobre el contorno aplanado)?</summary>
    public static bool Contains(IReadOnlyList<Pt> loop, Pt q)
    {
        ArgumentNullException.ThrowIfNull(loop);
        bool inside = false;
        for (int i = 0, j = loop.Count - 1; i < loop.Count; j = i++)
        {
            Pt a = loop[i], b = loop[j];
            if ((a.Y > q.Y) != (b.Y > q.Y) && q.X < (b.X - a.X) * (q.Y - a.Y) / (b.Y - a.Y) + a.X) inside = !inside;
        }

        return inside;
    }

    public static Polyline CircleAsPolyline(Circle c)
    {
        ArgumentNullException.ThrowIfNull(c);
        return new Polyline(c.Layer, [new Vertex(c.X + c.R, c.Y, 1), new Vertex(c.X - c.R, c.Y, 1)], true);
    }
}
