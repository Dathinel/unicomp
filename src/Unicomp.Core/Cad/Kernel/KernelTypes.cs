// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Runtime.InteropServices;

namespace Unicomp.Core.Cad.Kernel;

/// <summary>Historial de una operación del kernel (qué fue de cada cara, arista y vértice de sus entradas), para los nombres topológicos (diseno-cad.md §4.3).</summary>
public sealed class KernelHistory : SafeHandle
{
    public KernelHistory() : base(0, ownsHandle: true) { }

    public override bool IsInvalid => handle == 0;

    protected override bool ReleaseHandle()
    {
        OcctNative.HistoryFree(handle);
        return true;
    }
}

/// <summary>Qué le pasó a una subforma en una operación.</summary>
public enum HistoryRelation { Kept = 0, Modified = 1, Deleted = 2, Untracked = 3 }

/// <summary>Dónde queda un punto respecto a un sólido.</summary>
public enum PointState { Inside = 0, Outside = 1, OnBoundary = 2 }

public enum ChamferMode { Distance = 0, TwoDistances = 1, DistanceAngle = 2 }

/// <summary>Cómo gira el perfil por la trayectoria: siguiéndola (Frenet corregido), con una binormal fija (hélices) o Frenet puro.</summary>
public enum SweepOrientation { FollowPath = 0, FixedBinormal = 1, Frenet = 2 }

/// <summary>Qué hace el barrido en una esquina viva de la trayectoria.</summary>
public enum SweepTransition { Transformed = 0, Round = 1, Right = 2 }

/// <summary>Qué hace la curva guía del barrido: orientar el perfil (torsión controlada) o, además, ir por su borde (el perfil se escala con ella).</summary>
public enum SweepGuideContact { Orient = 0, Border = 1 }

/// <summary>Tipos de superficie de OCCT (GeomAbs_SurfaceType).</summary>
public enum SurfaceType { Plane = 0, Cylinder = 1, Cone = 2, Sphere = 3, Torus = 4, Bezier = 5, BSpline = 6, Revolution = 7, Extrusion = 8, Offset = 9, Other = 10 }

/// <summary>Tipos de curva de OCCT (GeomAbs_CurveType).</summary>
public enum CurveType { Line = 0, Circle = 1, Ellipse = 2, Hyperbola = 3, Parabola = 4, Bezier = 5, BSpline = 6, Offset = 7, Other = 8 }

/// <summary>
/// Una cara: tipo, área, centroide y normal en él (hacia fuera del sólido); en un plano, AxisPoint y AxisDirection son su origen y
/// su normal hacia fuera; en un cilindro, cono o toro, su eje; Radius es el radio (el semiángulo en un cono).
/// </summary>
public readonly record struct FaceInfo(SurfaceType Type, double Area, Point3d Centroid, Point3d Normal, Point3d AxisPoint, Point3d AxisDirection, double Radius);

/// <summary>Una arista: tipo, longitud, punto medio y extremos; en una circunferencia, centro, eje y radio; en una recta, Direction.</summary>
public readonly record struct EdgeInfo(CurveType Type, double Length, Point3d Mid, Point3d Start, Point3d End, Point3d Center, Point3d Direction, double Radius, bool Closed, bool Degenerated);

/// <summary>Área (mm²), centroide y tensor de segundo orden de área respecto al centroide (Ixx = ∫(y² + z²) dA, como el de OCCT).</summary>
public readonly record struct AreaProperties(double Area, Point3d Centroid, double Ixx, double Iyy, double Izz, double Ixy, double Ixz, double Iyz);

public enum ProfileSegmentKind { Line = 0, Arc = 1, Circle = 2 }

/// <summary>Tramo de un perfil en el plano del boceto (mm): línea de 1 a 2, arco antihorario de 1 a 2 con centro C, o circunferencia de centro C y radio R.</summary>
public readonly record struct ProfileSegment(ProfileSegmentKind Kind, double X1, double Y1, double X2, double Y2, double Cx = 0, double Cy = 0, double R = 0)
{
    public static ProfileSegment Line(double x1, double y1, double x2, double y2) => new(ProfileSegmentKind.Line, x1, y1, x2, y2);
    public static ProfileSegment Arc(double x1, double y1, double x2, double y2, double cx, double cy) => new(ProfileSegmentKind.Arc, x1, y1, x2, y2, cx, cy);
    public static ProfileSegment Circle(double cx, double cy, double r) => new(ProfileSegmentKind.Circle, 0, 0, 0, 0, cx, cy, r);
}

/// <summary>Un lazo cerrado del perfil, con sus tramos unidos extremo con extremo; Parent es -1 si es exterior o el índice de su lazo exterior si es un agujero (que va después).</summary>
public sealed record ProfileLoop(IReadOnlyList<ProfileSegment> Segments, int Parent = -1);

/// <summary>Marco de un plano: origen, eje x y normal (unitarios); y = normal × x.</summary>
public readonly record struct Frame3d(Point3d Origin, Point3d XDir, Point3d Normal)
{
    public static Frame3d XY => new(default, new Point3d(1, 0, 0), new Point3d(0, 0, 1));
    /// <summary>Plano alzado (XZ): x a la derecha, z hacia arriba, normal −y.</summary>
    public static Frame3d XZ => new(default, new Point3d(1, 0, 0), new Point3d(0, -1, 0));
    public static Frame3d YZ => new(default, new Point3d(0, 1, 0), new Point3d(1, 0, 0));
    public Point3d YDir => Vec.Cross(Normal, XDir);

    public Point3d At(double u, double v) => Vec.Add(Origin, Vec.Add(Vec.Scale(XDir, u), Vec.Scale(YDir, v)));

    public (double U, double V) Local(Point3d p)
    {
        var d = Vec.Sub(p, Origin);
        return (Vec.Dot(d, XDir), Vec.Dot(d, YDir));
    }

    /// <summary>El plano de normal <paramref name="normal"/> por <paramref name="point"/>, con el origen en la proyección del origen del modelo y x en la del eje X (o Y si es normal a X): no cambia si la cara crece o se mueve en su plano.</summary>
    public static Frame3d Stable(Point3d point, Point3d normal)
    {
        var n = Vec.Normalize(normal);
        var origin = Vec.Sub(default, Vec.Scale(n, Vec.Dot(Vec.Sub(default, point), n)));
        var x = Vec.Sub(new Point3d(1, 0, 0), Vec.Scale(n, n.X));
        if (Vec.Length(x) < 1e-6) x = Vec.Sub(new Point3d(0, 1, 0), Vec.Scale(n, n.Y));
        return new Frame3d(origin, Vec.Normalize(x), n);
    }
}

/// <summary>Cuentas de vectores sobre <see cref="Point3d"/>.</summary>
public static class Vec
{
    public static Point3d Add(Point3d a, Point3d b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static Point3d Sub(Point3d a, Point3d b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    public static Point3d Scale(Point3d a, double k) => new(a.X * k, a.Y * k, a.Z * k);
    public static double Dot(Point3d a, Point3d b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
    public static Point3d Cross(Point3d a, Point3d b) => new(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);
    public static double Length(Point3d a) => Math.Sqrt(Dot(a, a));
    public static double Distance(Point3d a, Point3d b) => Length(Sub(a, b));

    public static Point3d Normalize(Point3d a)
    {
        double l = Length(a);
        return l < 1e-15 ? default : Scale(a, 1 / l);
    }

    /// <summary>Gira <paramref name="v"/> un ángulo alrededor del eje unitario <paramref name="axis"/> (Rodrigues).</summary>
    public static Point3d Rotate(Point3d v, Point3d axis, double radians)
    {
        double c = Math.Cos(radians), s = Math.Sin(radians);
        return Add(Add(Scale(v, c), Scale(Cross(axis, v), s)), Scale(axis, Dot(axis, v) * (1 - c)));
    }

    /// <summary>Matriz 3×4 por filas del giro de <paramref name="radians"/> alrededor del eje (punto y dirección unitaria).</summary>
    public static double[] RotationMatrix(Point3d point, Point3d axis, double radians)
    {
        var ex = Rotate(new Point3d(1, 0, 0), axis, radians);
        var ey = Rotate(new Point3d(0, 1, 0), axis, radians);
        var ez = Rotate(new Point3d(0, 0, 1), axis, radians);
        var t = Sub(point, Rotate(point, axis, radians));
        return [ex.X, ey.X, ez.X, t.X, ex.Y, ey.Y, ez.Y, t.Y, ex.Z, ey.Z, ez.Z, t.Z];
    }

    public static double[] TranslationMatrix(Point3d offset) => [1, 0, 0, offset.X, 0, 1, 0, offset.Y, 0, 0, 1, offset.Z];
}
