// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Numerics;

namespace Unicomp.Core.Mechanics;

/// <summary>
/// Sección de una malla cortada por un plano (mm): área, centroide (u0, v0) en las otras dos coordenadas en orden cíclico (corte en z:
/// u = x, v = y; en x: u = y, v = z; en y: u = z, v = x), Iu = ∫(v − v0)² dA (flexión que estira a lo largo de v), Iv = ∫(u − u0)² dA, y la
/// distancia mayor del centroide a la fibra extrema en v (Cv) y en u (Cu). Perimeter es el largo del borde del corte.
/// </summary>
public readonly record struct SectionCut(double A, double U0, double V0, double Iu, double Iv, double Cu, double Cv, double Perimeter)
{
    /// <summary>
    /// La sección que trabaja en una pieza impresa (§3): los perímetros (ancho de extrusión × perímetros, a lo largo del borde) enteros y el
    /// núcleo por la fracción de relleno. I del núcleo se toma como el de una sección semejante de su área: I·(A_núcleo/A)².
    /// </summary>
    public SectionCut Printed(PrintSettings print, double extrusionWidth = 0.42)
    {
        ArgumentNullException.ThrowIfNull(print);
        if (A <= 0) return this;
        double shell = Math.Min(A, Perimeter * print.Perimeters * extrusionWidth);
        double core = A - shell, keep = print.Infill / 100, lost = (1 - keep) * core / A * core / A;
        return this with { A = shell + keep * core, Iu = Iu * (1 - lost), Iv = Iv * (1 - lost) };
    }
}

/// <summary>Corte de una malla por un plano (se porta seccion() de esfuerzos.py de las monedas: Green sobre los segmentos del corte).</summary>
public static class MeshSection
{
    /// <summary>Eje 0 = x, 1 = y, 2 = z.</summary>
    public static int Axis(string axis) => axis switch
    {
        "x" => 0,
        "y" => 1,
        "z" => 2,
        _ => throw new FormatException($"eje «{axis}»: tiene que ser x, y o z"),
    };

    /// <summary>
    /// Corta la malla en coord[axis] = value. Cada segmento se orienta con la normal de su triángulo (afuera a la derecha), así que no hace
    /// falta armar los polígonos: A = ½∮(u dv − v du) y los momentos de segundo orden por Green.
    /// </summary>
    public static SectionCut Cut(PartMesh mesh, int axis, double value, Matrix4x4? transform = null)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        if (axis is < 0 or > 2) throw new ArgumentOutOfRangeException(nameof(axis));
        var m = transform ?? Matrix4x4.Identity;
        double a2 = 0, su = 0, sv = 0, suu = 0, svv = 0, perimeter = 0;
        var points = new List<(double U, double V)>();
        Span<double> w = stackalloc double[3];
        Span<double> u = stackalloc double[3];
        Span<double> v = stackalloc double[3];
        for (int t = 0; t < mesh.Triangles.Length; t += 3)
        {
            var p0 = Vector3.Transform(mesh.Vertex((int)mesh.Triangles[t]), m);
            var p1 = Vector3.Transform(mesh.Vertex((int)mesh.Triangles[t + 1]), m);
            var p2 = Vector3.Transform(mesh.Vertex((int)mesh.Triangles[t + 2]), m);
            ReadOnlySpan<Vector3> p = [p0, p1, p2];
            int above = 0;
            for (int k = 0; k < 3; k++)
            {
                (u[k], v[k], double ww) = Cyclic(p[k], axis);
                w[k] = ww - value;
                if (Math.Abs(w[k]) < 1e-9) w[k] = 1e-9;
                if (w[k] > 0) above++;
            }

            if (above is 0 or 3) continue;
            var cross = new List<(double U, double V)>(2);
            for (int k = 0; k < 3; k++)
            {
                int j = (k + 1) % 3;
                if (w[k] > 0 == w[j] > 0) continue;
                double s = w[k] / (w[k] - w[j]);
                cross.Add((u[k] + s * (u[j] - u[k]), v[k] + s * (v[j] - v[k])));
            }

            var (n0, n1, _) = Cyclic(Vector3.Cross(p1 - p0, p2 - p0), axis);
            var (a, b) = (cross[0], cross[1]);
            double du = b.U - a.U, dv = b.V - a.V;
            if (du * n1 - dv * n0 > 0) (a, b) = (b, a);
            double cr = a.U * b.V - b.U * a.V;
            a2 += cr;
            su += cr * (a.U + b.U);
            sv += cr * (a.V + b.V);
            suu += cr * (a.U * a.U + a.U * b.U + b.U * b.U);
            svv += cr * (a.V * a.V + a.V * b.V + b.V * b.V);
            perimeter += Math.Sqrt(du * du + dv * dv);
            points.Add(a);
            points.Add(b);
        }

        double area = a2 / 2;
        if (Math.Abs(area) < 1e-12) return new SectionCut(0, 0, 0, 0, 0, 0, 0, 0);
        double u0 = su / 6 / area, v0 = sv / 6 / area;
        double iu = svv / 12 - area * v0 * v0, iv = suu / 12 - area * u0 * u0;
        double cu = points.Max(q => Math.Abs(q.U - u0)), cv = points.Max(q => Math.Abs(q.V - v0));
        return new SectionCut(area, u0, v0, iu, iv, cu, cv, perimeter);
    }

    /// <summary>(u, v, w) de un punto con w en el eje del corte.</summary>
    public static (double U, double V, double W) Cyclic(Vector3 p, int axis) => axis switch
    {
        0 => (p.Y, p.Z, p.X),
        1 => (p.Z, p.X, p.Y),
        _ => (p.X, p.Y, p.Z),
    };
}
