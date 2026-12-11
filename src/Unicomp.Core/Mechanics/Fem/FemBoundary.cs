// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

namespace Unicomp.Core.Mechanics.Fem;

/// <summary>
/// Una cara de la pieza original (la que se eligió con el ratón): sus triángulos, en mm y en el marco de la pieza, con la normal hacia
/// fuera. La frontera en escalera de los vóxeles queda a menos de un vóxel de ella; sus triángulos más cercanos heredan la condición.
/// </summary>
public sealed class FemFace
{
    private readonly double[] _t;

    /// <summary>Desde triángulos sueltos (9 valores cada uno: a, b, c).</summary>
    public FemFace(double[] triangles)
    {
        ArgumentNullException.ThrowIfNull(triangles);
        if (triangles.Length == 0 || triangles.Length % 9 != 0) throw new ArgumentException("La cara necesita triángulos (9 valores cada uno).");
        _t = triangles;
        for (int t = 0; t < triangles.Length; t += 9)
        {
            var (nx, ny, nz) = Cross(t);
            Area += Math.Sqrt(nx * nx + ny * ny + nz * nz) / 2;
        }
    }

    /// <summary>Los triángulos <paramref name="indices"/> (desde 0) de una malla (posiciones y triángulos), escalados por <paramref name="scale"/>.</summary>
    public static FemFace Of(IReadOnlyList<System.Numerics.Vector3> positions, IReadOnlyList<uint> triangles, IEnumerable<int> indices, double scale = 1)
    {
        ArgumentNullException.ThrowIfNull(positions);
        ArgumentNullException.ThrowIfNull(triangles);
        ArgumentNullException.ThrowIfNull(indices);
        var list = new List<double>();
        foreach (int t in indices)
            for (int k = 0; k < 3; k++)
            {
                var p = positions[(int)triangles[3 * t + k]];
                list.Add(p.X * scale);
                list.Add(p.Y * scale);
                list.Add(p.Z * scale);
            }
        return new FemFace([.. list]);
    }

    /// <summary>Área de la cara original (mm²): la presión se reparte con ella, no con la de la escalera.</summary>
    public double Area { get; }

    public int TriangleCount => _t.Length / 9;

    private (double X, double Y, double Z) Cross(int t)
    {
        double ux = _t[t + 3] - _t[t], uy = _t[t + 4] - _t[t + 1], uz = _t[t + 5] - _t[t + 2];
        double vx = _t[t + 6] - _t[t], vy = _t[t + 7] - _t[t + 1], vz = _t[t + 8] - _t[t + 2];
        return (uy * vz - uz * vy, uz * vx - ux * vz, ux * vy - uy * vx);
    }

    /// <summary>La distancia del punto a la cara y la normal (unitaria, hacia fuera) del triángulo más cercano.</summary>
    public (double Distance, double Nx, double Ny, double Nz) Closest(double px, double py, double pz)
    {
        double best = double.MaxValue;
        int at = 0;
        for (int t = 0; t < _t.Length; t += 9)
        {
            double d = DistanceSquared(t, px, py, pz);
            if (d < best) (best, at) = (d, t);
        }

        var (nx, ny, nz) = Cross(at);
        double n = Math.Sqrt(nx * nx + ny * ny + nz * nz);
        return n > 0 ? (Math.Sqrt(best), nx / n, ny / n, nz / n) : (Math.Sqrt(best), 0, 0, 0);
    }

    // Punto más cercano de un triángulo (Ericson, Real-Time Collision Detection §5.1.5), al cuadrado.
    private double DistanceSquared(int t, double px, double py, double pz)
    {
        double ax = _t[t], ay = _t[t + 1], az = _t[t + 2], bx = _t[t + 3], by = _t[t + 4], bz = _t[t + 5], cx = _t[t + 6], cy = _t[t + 7], cz = _t[t + 8];
        double abx = bx - ax, aby = by - ay, abz = bz - az, acx = cx - ax, acy = cy - ay, acz = cz - az;
        double apx = px - ax, apy = py - ay, apz = pz - az;
        double d1 = abx * apx + aby * apy + abz * apz, d2 = acx * apx + acy * apy + acz * apz;
        double qx, qy, qz;
        if (d1 <= 0 && d2 <= 0) (qx, qy, qz) = (ax, ay, az);
        else
        {
            double bpx = px - bx, bpy = py - by, bpz = pz - bz;
            double d3 = abx * bpx + aby * bpy + abz * bpz, d4 = acx * bpx + acy * bpy + acz * bpz;
            double cpx = px - cx, cpy = py - cy, cpz = pz - cz;
            double d5 = abx * cpx + aby * cpy + abz * cpz, d6 = acx * cpx + acy * cpy + acz * cpz;
            double vc = d1 * d4 - d3 * d2, vb = d5 * d2 - d1 * d6, va = d3 * d6 - d5 * d4;
            if (d3 >= 0 && d4 <= d3) (qx, qy, qz) = (bx, by, bz);
            else if (vc <= 0 && d1 >= 0 && d3 <= 0)
            {
                double v = d1 / (d1 - d3);
                (qx, qy, qz) = (ax + v * abx, ay + v * aby, az + v * abz);
            }
            else if (d6 >= 0 && d5 <= d6) (qx, qy, qz) = (cx, cy, cz);
            else if (vb <= 0 && d2 >= 0 && d6 <= 0)
            {
                double w = d2 / (d2 - d6);
                (qx, qy, qz) = (ax + w * acx, ay + w * acy, az + w * acz);
            }
            else if (va <= 0 && d4 - d3 >= 0 && d5 - d6 >= 0)
            {
                double w = (d4 - d3) / (d4 - d3 + (d5 - d6));
                (qx, qy, qz) = (bx + w * (cx - bx), by + w * (cy - by), bz + w * (cz - bz));
            }
            // Un triángulo degenerado (de área nula) que llega hasta aquí: su vértice a, en lugar de dividir por cero.
            else if (va + vb + vc == 0) (qx, qy, qz) = (ax, ay, az);
            else
            {
                double denom = 1 / (va + vb + vc), v = vb * denom, w = vc * denom;
                (qx, qy, qz) = (ax + abx * v + acx * w, ay + aby * v + acy * w, az + abz * v + acz * w);
            }
        }

        double dx = px - qx, dy = py - qy, dz = pz - qz;
        return dx * dx + dy * dy + dz * dz;
    }
}

/// <summary>
/// Condiciones de borde sobre la frontera de vóxeles (§5.2, ronda M4.3): qué triángulos de la frontera tocan una cara elegida, y cómo
/// se reparten en nodos el empotramiento, el apoyo deslizante, la fuerza, la presión y la carga de un perno en un agujero. Las fuerzas
/// van como cargas nodales consistentes del triángulo lineal (un tercio del área a cada vértice).
/// </summary>
public static class FemBoundary
{
    /// <summary>Los triángulos de la frontera cuyo centro está a menos de un vóxel de la cara y que miran hacia el mismo lado.</summary>
    public static List<int> Select(TetMesh mesh, FemFace face)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        ArgumentNullException.ThrowIfNull(face);
        double tol = mesh.H;
        return Select(mesh, (c, n) =>
        {
            var (d, fx, fy, fz) = face.Closest(c.X, c.Y, c.Z);
            return d <= tol && n.X * fx + n.Y * fy + n.Z * fz > 0.05;
        });
    }

    /// <summary>Los triángulos de la frontera (índice, desde 0) que cumplen <paramref name="pick"/> con su centro y su normal.</summary>
    public static List<int> Select(TetMesh mesh, Func<(double X, double Y, double Z), (double X, double Y, double Z), bool> pick)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        ArgumentNullException.ThrowIfNull(pick);
        int count = mesh.Boundary.Length / 3;
        var keep = new bool[count];
        Parallel.For(0, count, t =>
        {
            var (c, n, _) = Triangle(mesh, t);
            keep[t] = pick(c, n);
        });
        return [.. Enumerable.Range(0, count).Where(t => keep[t])];
    }

    /// <summary>Centro, normal unitaria (hacia fuera) y área de un triángulo de la frontera.</summary>
    public static ((double X, double Y, double Z) Center, (double X, double Y, double Z) Normal, double Area) Triangle(TetMesh mesh, int t)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        var (ax, ay, az) = mesh.Node(mesh.Boundary[3 * t]);
        var (bx, by, bz) = mesh.Node(mesh.Boundary[3 * t + 1]);
        var (cx, cy, cz) = mesh.Node(mesh.Boundary[3 * t + 2]);
        double ux = bx - ax, uy = by - ay, uz = bz - az, vx = cx - ax, vy = cy - ay, vz = cz - az;
        double nx = uy * vz - uz * vy, ny = uz * vx - ux * vz, nz = ux * vy - uy * vx, n = Math.Sqrt(nx * nx + ny * ny + nz * nz);
        return (((ax + bx + cx) / 3, (ay + by + cy) / 3, (az + bz + cz) / 3), (nx / n, ny / n, nz / n), n / 2);
    }

    /// <summary>Los nodos de unos triángulos de la frontera, sin repetir.</summary>
    public static HashSet<int> Nodes(TetMesh mesh, IEnumerable<int> triangles)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        ArgumentNullException.ThrowIfNull(triangles);
        var set = new HashSet<int>();
        foreach (int t in triangles)
            for (int k = 0; k < 3; k++) set.Add(mesh.Boundary[3 * t + k]);
        return set;
    }

    /// <summary>Empotra los nodos de los triángulos.</summary>
    public static int Fix(FemProblem problem, IEnumerable<int> triangles)
    {
        ArgumentNullException.ThrowIfNull(problem);
        var nodes = Nodes(problem.Mesh, triangles);
        foreach (int n in nodes) problem.Fix(n);
        return nodes.Count;
    }

    /// <summary>Apoyo deslizante: cada nodo fijo solo en la normal de la cara (la del triángulo original más cercano o, sin cara, la media de los suyos).</summary>
    public static int Slide(FemProblem problem, IEnumerable<int> triangles, FemFace? face = null)
    {
        ArgumentNullException.ThrowIfNull(problem);
        var mesh = problem.Mesh;
        var sum = new Dictionary<int, (double X, double Y, double Z)>();
        foreach (int t in triangles)
        {
            var (_, n, a) = Triangle(mesh, t);
            for (int k = 0; k < 3; k++)
            {
                int node = mesh.Boundary[3 * t + k];
                var s = sum.GetValueOrDefault(node);
                sum[node] = (s.X + n.X * a, s.Y + n.Y * a, s.Z + n.Z * a);
            }
        }

        foreach (var (node, s) in sum)
        {
            var (x, y, z) = mesh.Node(node);
            var (dx, dy, dz) = face is null ? s : (face.Closest(x, y, z) is var c ? (c.Nx, c.Ny, c.Nz) : default);
            problem.FixDirection(node, dx, dy, dz);
        }

        return sum.Count;
    }

    /// <summary>Una fuerza total (N) repartida por área sobre los triángulos.</summary>
    public static void Force(FemProblem problem, IReadOnlyCollection<int> triangles, double fx, double fy, double fz)
    {
        ArgumentNullException.ThrowIfNull(problem);
        ArgumentNullException.ThrowIfNull(triangles);
        double total = triangles.Sum(t => Triangle(problem.Mesh, t).Area);
        if (total <= 0) throw new InvalidOperationException("La cara no toca la frontera de la malla.");
        foreach (int t in triangles)
        {
            double share = Triangle(problem.Mesh, t).Area / total / 3;
            for (int k = 0; k < 3; k++) problem.AddForce(problem.Mesh.Boundary[3 * t + k], fx * share, fy * share, fz * share);
        }
    }

    /// <summary>
    /// Presión (MPa = N/mm², positiva empujando hacia dentro de la pieza): la fuerza total es p por el área de la cara original, repartida
    /// por área de la escalera y con la normal del triángulo original más cercano.
    /// </summary>
    public static void Pressure(FemProblem problem, IReadOnlyCollection<int> triangles, double pressure, FemFace face)
    {
        ArgumentNullException.ThrowIfNull(problem);
        ArgumentNullException.ThrowIfNull(triangles);
        ArgumentNullException.ThrowIfNull(face);
        double total = triangles.Sum(t => Triangle(problem.Mesh, t).Area);
        if (total <= 0) throw new InvalidOperationException("La cara no toca la frontera de la malla.");
        foreach (int t in triangles)
        {
            var (c, _, a) = Triangle(problem.Mesh, t);
            var (_, nx, ny, nz) = face.Closest(c.X, c.Y, c.Z);
            double f = -pressure * face.Area * a / total / 3;
            for (int k = 0; k < 3; k++) problem.AddForce(problem.Mesh.Boundary[3 * t + k], f * nx, f * ny, f * nz);
        }
    }

    /// <summary>
    /// Un perno que empuja un agujero (aplastamiento): la fuerza F en la dirección d sobre la mitad cargada, radial y en coseno (máxima
    /// donde el radio mira a d y nula a 90°), escalada para que la resultante sea F. El eje pasa por (px, py, pz) con dirección (ax, ay, az).
    /// </summary>
    public static void Bearing(FemProblem problem, IReadOnlyCollection<int> triangles, (double X, double Y, double Z) axisPoint, (double X, double Y, double Z) axis, (double X, double Y, double Z) force)
    {
        ArgumentNullException.ThrowIfNull(problem);
        ArgumentNullException.ThrowIfNull(triangles);
        double an = Math.Sqrt(axis.X * axis.X + axis.Y * axis.Y + axis.Z * axis.Z);
        if (!(an > 0)) throw new InvalidOperationException("El agujero no tiene eje: vuelva a elegir la cara.");
        var (ax, ay, az) = (axis.X / an, axis.Y / an, axis.Z / an);
        // Solo la parte de F normal al eje empuja la pared.
        double along = force.X * ax + force.Y * ay + force.Z * az;
        var (fx, fy, fz) = (force.X - along * ax, force.Y - along * ay, force.Z - along * az);
        double f = Math.Sqrt(fx * fx + fy * fy + fz * fz);
        if (f == 0) return;
        var (dx, dy, dz) = (fx / f, fy / f, fz / f);
        var loads = new List<(int T, double W, double Rx, double Ry, double Rz)>();
        double resultant = 0;
        foreach (int t in triangles)
        {
            var (c, _, a) = Triangle(problem.Mesh, t);
            double rx = c.X - axisPoint.X, ry = c.Y - axisPoint.Y, rz = c.Z - axisPoint.Z, s = rx * ax + ry * ay + rz * az;
            (rx, ry, rz) = (rx - s * ax, ry - s * ay, rz - s * az);
            double rn = Math.Sqrt(rx * rx + ry * ry + rz * rz);
            if (rn == 0) continue;
            (rx, ry, rz) = (rx / rn, ry / rn, rz / rn);
            double cos = rx * dx + ry * dy + rz * dz;
            if (cos <= 0) continue;
            loads.Add((t, a * cos, rx, ry, rz));
            resultant += a * cos * cos;
        }

        if (resultant <= 0) throw new InvalidOperationException("El agujero no tiene mitad cargada en esa dirección.");
        foreach (var (t, w, rx, ry, rz) in loads)
        {
            double share = f * w / resultant / 3;
            for (int k = 0; k < 3; k++) problem.AddForce(problem.Mesh.Boundary[3 * t + k], share * rx, share * ry, share * rz);
        }
        if (along != 0) Force(problem, triangles, along * ax, along * ay, along * az);
    }
}
