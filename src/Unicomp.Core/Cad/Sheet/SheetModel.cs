// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Cad.Kernel;
using Unicomp.Core.Fabrication;

namespace Unicomp.Core.Cad;

/// <summary>
/// Una lámina plana de una pieza de chapa o de una caja (diseno-cad.md §5): su contorno en su marco local (mm, antihorario, cara de
/// abajo en w = 0 y la de arriba en w = T), dónde está en el 3D (<see cref="Frame"/>: u por XDir, v por YDir, w por Normal) y dónde
/// cae en el desarrollo de su pieza (<see cref="FlatOrigin"/> y <see cref="FlatX"/>: u por FlatX, v por su normal izquierda).
/// </summary>
public sealed record SheetRegion(string Key, string Piece, IReadOnlyList<Vertex> Outline, Frame3d Frame, Pt FlatOrigin, Pt FlatX, double Thickness)
{
    public Point3d At(double u, double v, double w = 0) => Vec.Add(Frame.At(u, v), Vec.Scale(Frame.Normal, w));

    public Point3d Direction(Pt d) => Vec.Add(Vec.Scale(Frame.XDir, d.X), Vec.Scale(Frame.YDir, d.Y));

    public Pt ToFlat(Pt p) => FlatOrigin + FlatX * p.X + FlatX.Left * p.Y;

    public Pt FlatDirection(Pt d) => FlatX * d.X + FlatX.Left * d.Y;

    /// <summary>De un punto del 3D a su marco local (u, v); w es la distancia a la cara de abajo.</summary>
    public (Pt P, double W) Local(Point3d p)
    {
        var d = Vec.Sub(p, Frame.Origin);
        return (new Pt(Vec.Dot(d, Frame.XDir), Vec.Dot(d, Frame.YDir)), Vec.Dot(d, Frame.Normal));
    }
}

/// <summary>
/// Un doblez del desarrollo (§5.2): la línea en el plano (centro de la zona de doblez, en el marco del desarrollo de su pieza), el
/// ángulo (grados; positivo hacia la cara de arriba de la lámina de la que sale), el radio interior, K, el espesor y BA = θ·(R + K·T).
/// </summary>
public sealed record SheetBend(string Key, string Piece, Pt A, Pt B, double Angle, double Radius, double K, double Thickness, string Feature)
{
    public double Allowance => Math.Abs(Angle) * Math.PI / 180 * (Radius + K * Thickness);

    /// <summary>Lo que el doblez acorta respecto a las cotas exteriores en arista viva: BD = 2·(R + T)·tan(θ/2) − BA (NaN en un dobladillo de 180°: no hay arista viva).</summary>
    public double Deduction => Math.Abs(Angle) >= 180 - 1e-9 ? double.NaN : 2 * (Radius + Thickness) * Math.Tan(Math.Abs(Angle) * Math.PI / 360) - Allowance;
}

/// <summary>Una pieza que se corta de una lámina: su nombre y, en una de chapa, el contorno del desarrollo (null: sale del 3D por sección).</summary>
public sealed record SheetPiece(string Key, string Name, IReadOnlyList<Vertex>? Outline)
{
    /// <summary>Rótulos que se graban (número de pieza, lado), en el marco del desarrollo.</summary>
    public IReadOnlyList<TextItem> Labels { get; init; } = [];
    /// <summary>Radio interior y K de los dobleces de la pieza (los de su brida base), salvo que una operación diga otros.</summary>
    public double? Radius { get; init; }
    public double? K { get; init; }
}

/// <summary>Los cortes de una bisagra viva (§5.1): la región (en el marco local de su lámina) y los cortes como líneas sueltas.</summary>
public sealed record SheetHinge(string Region, IReadOnlyList<Pt> Area, IReadOnlyList<(Pt A, Pt B)> Cuts, double SlotWidth);

/// <summary>Lo que llevan las operaciones de lámina y chapa por el árbol: piezas, láminas, dobleces y bisagras.</summary>
public sealed record SheetState
{
    public IReadOnlyList<SheetPiece> Pieces { get; init; } = [];
    public IReadOnlyList<SheetRegion> Regions { get; init; } = [];
    public IReadOnlyList<SheetBend> Bends { get; init; } = [];
    public IReadOnlyList<SheetHinge> Hinges { get; init; } = [];

    public SheetRegion Region(string key) => Regions.FirstOrDefault(r => r.Key == key) ?? throw new FeatureException($"La lámina «{key}» ya no está en la pieza.");

    /// <summary>Un nombre libre con ese prefijo (B1, B2…).</summary>
    public string NewKey(string prefix)
    {
        int n = 1;
        while (Regions.Any(r => r.Key == prefix + n.ToString(System.Globalization.CultureInfo.InvariantCulture))
               || Bends.Any(b => b.Key == prefix + n.ToString(System.Globalization.CultureInfo.InvariantCulture))) n++;
        return prefix + n.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }
}

/// <summary>
/// El desarrollo de una pieza de lámina o de chapa, listo para el láser y el plano: el dibujo (corte cerrado, cortes sueltos de las
/// bisagras, dobleces en la capa Fold y rótulos en Engrave), sus dobleces y los avisos de fabricación (agujero cerca de un doblez).
/// </summary>
public sealed record SheetFlat(string Name, Drawing2D Drawing, IReadOnlyList<SheetBend> Bends, double Thickness)
{
    public IReadOnlyList<string> Issues { get; init; } = [];
}

/// <summary>Cuentas 2D de los contornos de lámina.</summary>
public static class SheetGeometry
{
    public static IReadOnlyList<Vertex> Polygon(params Pt[] points) => [.. points.Select(p => new Vertex(p.X, p.Y))];

    /// <summary>Sin repetidos ni intermedios alineados (los contornos de dedos los generan al juntar tramos).</summary>
    public static List<Pt> Clean(IEnumerable<Pt> points)
    {
        var o = new List<Pt>();
        foreach (var p in points)
            if (o.Count == 0 || (p - o[^1]).Length > 1e-9) o.Add(p);
        if (o.Count > 1 && (o[0] - o[^1]).Length <= 1e-9) o.RemoveAt(o.Count - 1);
        for (bool changed = true; changed && o.Count > 3;)
        {
            changed = false;
            for (int i = 0; i < o.Count; i++)
            {
                Pt a = o[(i + o.Count - 1) % o.Count], b = o[i], c = o[(i + 1) % o.Count];
                if (Math.Abs(Pt.Cross(b - a, c - b)) < 1e-9 && Pt.Dot(b - a, c - b) > 0)
                {
                    o.RemoveAt(i);
                    changed = true;
                    break;
                }
            }
        }
        return o;
    }

    /// <summary>El contorno antihorario (si venía horario, al revés, con los abultamientos cambiados de signo y de tramo).</summary>
    public static IReadOnlyList<Vertex> CounterClockwise(IReadOnlyList<Vertex> loop)
    {
        if (Geometry2D.Area(loop) >= 0) return loop;
        int n = loop.Count;
        return [.. Enumerable.Range(0, n).Select(i => new Vertex(loop[n - 1 - i].X, loop[n - 1 - i].Y, -loop[(2 * n - 2 - i) % n].Bulge))];
    }

    /// <summary>La parte del contorno (sin arcos) a un lado de la recta: los puntos con (p − o)·n ≤ 0 (Sutherland–Hodgman).</summary>
    public static List<Pt> Clip(IReadOnlyList<Pt> loop, Pt o, Pt n)
    {
        var res = new List<Pt>();
        for (int i = 0; i < loop.Count; i++)
        {
            Pt a = loop[i], b = loop[(i + 1) % loop.Count];
            double da = Pt.Dot(a - o, n), db = Pt.Dot(b - o, n);
            if (da <= 1e-12) res.Add(a);
            if ((da < -1e-12 && db > 1e-12) || (da > 1e-12 && db < -1e-12)) res.Add(a + (b - a) * (da / (da - db)));
        }
        return Clean(res);
    }

    /// <summary>Los tramos de la recta (o, dirección d) dentro del contorno, como parámetros t sobre d ordenados por pares.</summary>
    public static List<(double T0, double T1)> Chords(IReadOnlyList<Pt> loop, Pt o, Pt d)
    {
        var ts = new List<double>();
        var n = d.Left;
        for (int i = 0; i < loop.Count; i++)
        {
            Pt a = loop[i], b = loop[(i + 1) % loop.Count];
            double da = Pt.Dot(a - o, n), db = Pt.Dot(b - o, n);
            if ((da < 0) == (db < 0) || Math.Abs(da - db) < 1e-15) continue;
            var q = a + (b - a) * (da / (da - db));
            ts.Add(Pt.Dot(q - o, d));
        }
        ts.Sort();
        var res = new List<(double, double)>();
        for (int i = 0; i + 1 < ts.Count; i += 2) if (ts[i + 1] - ts[i] > 1e-9) res.Add((ts[i], ts[i + 1]));
        return res;
    }

    /// <summary>Distancia de un punto a un tramo.</summary>
    public static double Distance(Pt p, Pt a, Pt b)
    {
        var ab = b - a;
        double t = ab.Length < 1e-12 ? 0 : Math.Clamp(Pt.Dot(p - a, ab) / Pt.Dot(ab, ab), 0, 1);
        return (a + ab * t - p).Length;
    }
}
