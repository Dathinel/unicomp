// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Cad.Kernel;

namespace Unicomp.Core.Cad;

/// <summary>
/// Sección exacta por un plano (diseno-cad.md §4.5): área, centroide y momentos de segundo orden respecto a los ejes del plano
/// por el centroide. Iu = ∫v² dA es la rigidez a flexión alrededor del eje u (la I de una viga que flecta en v).
/// </summary>
public sealed record SectionProperties(double Area, Point3d Centroid, double Iu, double Iv, double Iuv, Frame3d Plane)
{
    /// <summary>Momentos principales (el menor primero).</summary>
    public (double Min, double Max) Principal
    {
        get
        {
            double avg = (Iu + Iv) / 2, r = Math.Sqrt((Iu - Iv) * (Iu - Iv) / 4 + Iuv * Iuv);
            return (avg - r, avg + r);
        }
    }
}

/// <summary>Propiedades físicas para el cajetín, la lista de materiales y el vuelco: volumen (mm³), masa (g), centro de gravedad (mm) e inercias respecto a él (g·mm²).</summary>
public sealed record PhysicalProperties(double Volume, double Area, double Mass, Point3d Center, double Ixx, double Iyy, double Izz, double Ixy, double Ixz, double Iyz);

/// <summary>Una medida entre dos selecciones: distancia mínima y sus puntos, y, si las dos son planas o rectas, el ángulo (°).</summary>
public sealed record Measurement(double Distance, Point3d A, Point3d B, double? AngleDegrees, double? CenterDistance);

/// <summary>Medir, sección exacta y propiedades físicas (ronda C2.8) sobre el cuerpo regenerado, con el kernel exacto (BRepExtrema y BRepGProp).</summary>
public static class PartMeasure
{
    public static SectionProperties Section(ISolidKernel kernel, Solid body, Frame3d plane)
    {
        ArgumentNullException.ThrowIfNull(kernel);
        using var faces = kernel.Section(body, plane.Origin, plane.Normal);
        var p = kernel.AreaProperties(faces);
        // Del tensor de inercia de área I (Ixx = ∫y² + z², productos con signo menos) al de segundo orden J = tr(I)/2 − I.
        double tr = (p.Ixx + p.Iyy + p.Izz) / 2;
        double[,] j =
        {
            { tr - p.Ixx, -p.Ixy, -p.Ixz },
            { -p.Ixy, tr - p.Iyy, -p.Iyz },
            { -p.Ixz, -p.Iyz, tr - p.Izz },
        };
        double Quad(Point3d a, Point3d b)
        {
            double[] va = [a.X, a.Y, a.Z], vb = [b.X, b.Y, b.Z];
            double s = 0;
            for (int r = 0; r < 3; r++) for (int c = 0; c < 3; c++) s += va[r] * j[r, c] * vb[c];
            return s;
        }
        var u = plane.XDir;
        var v = plane.YDir;
        return new SectionProperties(p.Area, p.Centroid, Quad(v, v), Quad(u, u), Quad(u, v), plane);
    }

    /// <summary>Volumen, masa con la densidad (g/cm³), centro e inercias de masa.</summary>
    public static PhysicalProperties Physical(ISolidKernel kernel, Solid body, double density)
    {
        ArgumentNullException.ThrowIfNull(kernel);
        var m = kernel.MassProperties(body);
        double rho = density / 1000;
        return new PhysicalProperties(m.Volume, m.Area, m.Volume * rho, m.Center, m.Ixx * rho, m.Iyy * rho, m.Izz * rho, m.Ixy * rho, m.Ixz * rho, m.Iyz * rho);
    }

    /// <summary>Medir (M) entre dos subformas del cuerpo (índice 0: el cuerpo entero).</summary>
    public static Measurement Measure(ISolidKernel kernel, Solid body, SubshapeKind kindA, int a, SubshapeKind kindB, int b)
    {
        ArgumentNullException.ThrowIfNull(kernel);
        var (d, pa, pb) = kernel.Distance(body, kindA, a, body, kindB, b);
        var da = Direction(kernel, body, kindA, a);
        var db = Direction(kernel, body, kindB, b);
        double? angle = da is { } x && db is { } y ? Math.Acos(Math.Clamp(Math.Abs(Vec.Dot(x, y)), 0, 1)) * 180 / Math.PI : null;
        var ca = Center(kernel, body, kindA, a);
        var cb = Center(kernel, body, kindB, b);
        return new Measurement(d, pa, pb, angle, ca is { } p && cb is { } q ? Between(p, q) : null);
    }

    /// <summary>Distancia entre centros: entre dos puntos, entre un punto y un eje o entre dos ejes (paralelos o cruzados).</summary>
    private static double Between((Point3d P, Point3d? D) a, (Point3d P, Point3d? D) b)
    {
        var w = Vec.Sub(b.P, a.P);
        static double ToLine(Point3d w, Point3d d) => Vec.Length(Vec.Cross(w, d));
        switch (a.D, b.D)
        {
            case (null, null): return Vec.Length(w);
            case ({ } d, null): return ToLine(w, d);
            case (null, { } d): return ToLine(w, d);
            case ({ } d1, { } d2):
            {
                var n = Vec.Cross(d1, d2);
                return Vec.Length(n) < 1e-9 ? ToLine(w, d1) : Math.Abs(Vec.Dot(w, n)) / Vec.Length(n);
            }
        }
    }

    /// <summary>Radio de una cara cilíndrica o esférica o de una arista circular; null si no tiene.</summary>
    public static double? Radius(ISolidKernel kernel, Solid body, SubshapeKind kind, int index)
    {
        ArgumentNullException.ThrowIfNull(kernel);
        if (kind == SubshapeKind.Edge) return kernel.Edge(body, index) is { Type: CurveType.Circle } e ? e.Radius : null;
        return kernel.Face(body, index) is { Type: SurfaceType.Cylinder or SurfaceType.Sphere } f ? f.Radius : null;
    }

    /// <summary>Perímetro de una cara: la suma de sus aristas.</summary>
    public static double Perimeter(ISolidKernel kernel, Solid body, int face)
    {
        ArgumentNullException.ThrowIfNull(kernel);
        return kernel.Adjacent(body, SubshapeKind.Face, face, SubshapeKind.Edge).Sum(e => kernel.Edge(body, e).Length);
    }

    private static Point3d? Direction(ISolidKernel k, Solid body, SubshapeKind kind, int index) => kind switch
    {
        SubshapeKind.Face when index > 0 && k.Face(body, index) is { Type: SurfaceType.Plane } f => f.AxisDirection,
        SubshapeKind.Edge when index > 0 && k.Edge(body, index) is { Type: CurveType.Line } e => Vec.Normalize(Vec.Sub(e.End, e.Start)),
        _ => null,
    };

    /// <summary>El centro de una esfera o arista circular (sin dirección) o el eje de un cilindro (punto y dirección).</summary>
    private static (Point3d, Point3d?)? Center(ISolidKernel k, Solid body, SubshapeKind kind, int index) => kind switch
    {
        SubshapeKind.Face when index > 0 && k.Face(body, index) is { Type: SurfaceType.Cylinder } f => (f.AxisPoint, f.AxisDirection),
        SubshapeKind.Face when index > 0 && k.Face(body, index) is { Type: SurfaceType.Sphere } f => (f.AxisPoint, null),
        SubshapeKind.Edge when index > 0 && k.Edge(body, index) is { Type: CurveType.Circle } e => (e.Center, null),
        _ => null,
    };
}
