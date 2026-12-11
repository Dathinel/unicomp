// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

namespace Unicomp.Core.Mechanics.Fem;

/// <summary>
/// Malla de tetraedros de una pieza (diseno-mecanica.md §5.2, ronda M4.1): vóxeles de lado H en una retícula que empieza en Origin, cada
/// vóxel lleno partido en los 6 tetraedros de Kuhn (los caminos de la esquina 0 a la 7 por las aristas, uno por orden de los ejes), que
/// son conformes entre vecinos porque todos los vóxeles se parten igual. Los nodos son las esquinas de los vóxeles llenos, numerados en
/// el orden de la retícula (x, luego y, luego z): así un nodo solo se une con los de número mayor por desplazamientos sin componentes
/// negativas, y la matriz del triángulo superior tiene como mucho 8 bloques por fila. En mm, en el marco de la pieza.
/// </summary>
public sealed class TetMesh
{
    /// <summary>Esquinas del vóxel: bit 0 = +x, bit 1 = +y, bit 2 = +z.</summary>
    public static readonly int[][] Kuhn = BuildKuhn();

    internal TetMesh(double h, double ox, double oy, double oz, int nx, int ny, int nz, int[] voxels, int[] voxelNodes, double[] nodes, double[] fractions)
    {
        H = h;
        Origin = (ox, oy, oz);
        (Nx, Ny, Nz) = (nx, ny, nz);
        Voxels = voxels;
        VoxelNodes = voxelNodes;
        Nodes = nodes;
        Fractions = fractions;
        _voxelOf = new int[nx * ny * nz];
        Array.Fill(_voxelOf, -1);
        for (int v = 0; v < voxels.Length; v++) _voxelOf[voxels[v]] = v;
        Boundary = BuildBoundary();
        Layers = MeasureLayers();
    }

    private readonly int[] _voxelOf;

    public double H { get; }
    public (double X, double Y, double Z) Origin { get; }
    public int Nx { get; }
    public int Ny { get; }
    public int Nz { get; }

    /// <summary>Índice en la retícula (i + Nx·(j + Ny·k)) de cada vóxel lleno.</summary>
    public int[] Voxels { get; }

    /// <summary>Los 8 nodos de cada vóxel lleno, por esquina.</summary>
    public int[] VoxelNodes { get; }

    /// <summary>x, y, z de cada nodo (mm).</summary>
    public double[] Nodes { get; }

    public int NodeCount => Nodes.Length / 3;
    public int TetCount => 6 * Voxels.Length;
    /// <summary>Fracción llena de cada vóxel (1 en una caja): su rigidez y su masa van por ella.</summary>
    public double[] Fractions { get; }

    public double Volume => Fractions.Sum() * H * H * H;

    /// <summary>Triángulos de la frontera (3 nodos cada uno, normal hacia fuera): las caras de vóxel que dan a un vóxel vacío, partidas como sus tetraedros.</summary>
    public int[] Boundary { get; }

    /// <summary>
    /// Capas de elementos en el espesor: el percentil 5 del menor de los tres tramos llenos (en x, y y z) que pasan por cada vóxel. El
    /// diseño pide al menos 3 (§5.2); con menos, la flexión sale aún más rígida.
    /// </summary>
    public double Layers { get; }

    public double MinThickness => Layers * H;

    public (double X, double Y, double Z) Node(int n) => (Nodes[3 * n], Nodes[3 * n + 1], Nodes[3 * n + 2]);

    /// <summary>El vóxel lleno en (i, j, k), o −1.</summary>
    public int VoxelAt(int i, int j, int k) => i < 0 || j < 0 || k < 0 || i >= Nx || j >= Ny || k >= Nz ? -1 : _voxelOf[i + Nx * (j + Ny * k)];

    public (int I, int J, int K) Cell(int voxel)
    {
        int g = Voxels[voxel];
        return (g % Nx, g / Nx % Ny, g / (Nx * Ny));
    }

    /// <summary>
    /// El valor en un punto de un campo por nodos (<paramref name="stride"/> componentes por nodo, se lee la <paramref name="component"/>), con la
    /// interpolación lineal exacta del tetraedro de Kuhn que lo contiene. Un punto fuera de los vóxeles llenos (la superficie real queda a
    /// menos de un vóxel de la escalera) toma el vóxel lleno más cercano. NaN si no hay ninguno a menos de 2 vóxeles.
    /// </summary>
    public double Sample(ReadOnlySpan<double> field, int stride, int component, double x, double y, double z)
    {
        if (!Locate(x, y, z, out int voxel, out double s, out double t, out double u)) return double.NaN;
        return Interpolate(field, stride, component, voxel, s, t, u);
    }

    /// <summary>El vóxel de un punto (o el lleno más cercano) y sus coordenadas locales en [0, 1].</summary>
    public bool Locate(double x, double y, double z, out int voxel, out double s, out double t, out double u)
    {
        double fx = (x - Origin.X) / H, fy = (y - Origin.Y) / H, fz = (z - Origin.Z) / H;
        int i = (int)Math.Floor(fx), j = (int)Math.Floor(fy), k = (int)Math.Floor(fz);
        voxel = VoxelAt(i, j, k);
        if (voxel < 0)
        {
            double best = double.MaxValue;
            for (int r = 1; r <= 2 && voxel < 0; r++)
                for (int dk = -r; dk <= r; dk++)
                    for (int dj = -r; dj <= r; dj++)
                        for (int di = -r; di <= r; di++)
                        {
                            int v = VoxelAt(i + di, j + dj, k + dk);
                            if (v < 0) continue;
                            double cx = i + di + 0.5 - fx, cy = j + dj + 0.5 - fy, cz = k + dk + 0.5 - fz, d = cx * cx + cy * cy + cz * cz;
                            if (d < best) (best, voxel) = (d, v);
                        }
            if (voxel < 0)
            {
                s = t = u = 0;
                return false;
            }
            (i, j, k) = Cell(voxel);
        }

        s = Math.Clamp(fx - i, 0, 1);
        t = Math.Clamp(fy - j, 0, 1);
        u = Math.Clamp(fz - k, 0, 1);
        return true;
    }

    /// <summary>Interpolación en el tetraedro de Kuhn de las coordenadas locales: el que las ordena de mayor a menor.</summary>
    public double Interpolate(ReadOnlySpan<double> field, int stride, int component, int voxel, double s, double t, double u)
    {
        Span<int> nodes = stackalloc int[4];
        Span<double> w = stackalloc double[4];
        Weights(voxel, s, t, u, nodes, w);
        double v = 0;
        for (int k = 0; k < 4; k++) v += w[k] * field[stride * nodes[k] + component];
        return v;
    }

    /// <summary>Los 4 nodos del tetraedro de Kuhn que contiene las coordenadas locales y sus pesos (baricéntricas).</summary>
    public void Weights(int voxel, double s, double t, double u, Span<int> nodes, Span<double> weights)
    {
        Span<double> c = [s, t, u];
        Span<int> axis = [0, 1, 2];
        // Orden de mayor a menor (tres elementos).
        if (c[axis[0]] < c[axis[1]]) (axis[0], axis[1]) = (axis[1], axis[0]);
        if (c[axis[1]] < c[axis[2]]) (axis[1], axis[2]) = (axis[2], axis[1]);
        if (c[axis[0]] < c[axis[1]]) (axis[0], axis[1]) = (axis[1], axis[0]);
        int a = 1 << axis[0], ab = a | 1 << axis[1];
        int o = 8 * voxel;
        double ca = c[axis[0]], cb = c[axis[1]], cc = c[axis[2]];
        (nodes[0], nodes[1], nodes[2], nodes[3]) = (VoxelNodes[o], VoxelNodes[o + a], VoxelNodes[o + ab], VoxelNodes[o + 7]);
        (weights[0], weights[1], weights[2], weights[3]) = (1 - ca, ca - cb, cb - cc, cc);
    }

    /// <summary>
    /// La retícula al doble de paso (para el multigrid): un vóxel grueso está lleno si lo está alguno de sus 8 hijos y su fracción es la
    /// media de las de ellos. Mismo origen; null si ya no se puede engrosar.
    /// </summary>
    public TetMesh? Coarsen()
    {
        if (Nx < 2 && Ny < 2 && Nz < 2) return null;
        int cx = (Nx + 1) / 2, cy = (Ny + 1) / 2, cz = (Nz + 1) / 2;
        var fill = new Dictionary<int, double>();
        for (int v = 0; v < Voxels.Length; v++)
        {
            var (i, j, k) = Cell(v);
            int g = i / 2 + cx * (j / 2 + cy * (k / 2));
            fill[g] = fill.GetValueOrDefault(g) + Fractions[v] / 8;
        }
        var voxels = fill.Keys.ToArray();
        Array.Sort(voxels);
        return Voxelizer.Assemble(2 * H, Origin.X, Origin.Y, Origin.Z, cx, cy, cz, voxels, [.. voxels.Select(g => fill[g])]);
    }

    private static int[][] BuildKuhn()
    {
        int[][] perms = [[0, 1, 2], [0, 2, 1], [1, 0, 2], [1, 2, 0], [2, 0, 1], [2, 1, 0]];
        var tets = new int[6][];
        for (int p = 0; p < 6; p++)
        {
            int a = 1 << perms[p][0], b = a | 1 << perms[p][1];
            int[] tet = [0, a, b, 7];
            // Orientación positiva (volumen con signo > 0): se cambian las dos últimas si hace falta.
            if (SignedVolume(tet) < 0) (tet[2], tet[3]) = (tet[3], tet[2]);
            tets[p] = tet;
        }

        return tets;
    }

    internal static (double X, double Y, double Z) Corner(int c) => (c & 1, c >> 1 & 1, c >> 2 & 1);

    private static double SignedVolume(int[] tet)
    {
        var (x0, y0, z0) = Corner(tet[0]);
        var (x1, y1, z1) = Corner(tet[1]);
        var (x2, y2, z2) = Corner(tet[2]);
        var (x3, y3, z3) = Corner(tet[3]);
        double ax = x1 - x0, ay = y1 - y0, az = z1 - z0, bx = x2 - x0, by = y2 - y0, bz = z2 - z0, cx = x3 - x0, cy = y3 - y0, cz = z3 - z0;
        return (ax * (by * cz - bz * cy) - ay * (bx * cz - bz * cx) + az * (bx * cy - by * cx)) / 6;
    }

    private int[] BuildBoundary()
    {
        var tris = new List<int>();
        Span<int> step = [1, 2, 4];
        for (int v = 0; v < Voxels.Length; v++)
        {
            var (i, j, k) = Cell(v);
            for (int d = 0; d < 3; d++)
                for (int side = 0; side < 2; side++)
                {
                    int ni = i + (d == 0 ? 2 * side - 1 : 0), nj = j + (d == 1 ? 2 * side - 1 : 0), nk = k + (d == 2 ? 2 * side - 1 : 0);
                    if (VoxelAt(ni, nj, nk) >= 0) continue;
                    int u = d == 0 ? 1 : 0, w = d == 2 ? 1 : 2;
                    int c00 = side * step[d], c10 = c00 | step[u], c01 = c00 | step[w], c11 = c10 | step[w];
                    // e_u × e_w: +z para (x, y), −y para (x, z) y +x para (y, z); hacia fuera es +e_d si side = 1.
                    bool positive = d != 1;
                    bool flip = positive != (side == 1);
                    int n00 = VoxelNodes[8 * v + c00], n10 = VoxelNodes[8 * v + c10], n01 = VoxelNodes[8 * v + c01], n11 = VoxelNodes[8 * v + c11];
                    if (!flip) tris.AddRange([n00, n10, n11, n00, n11, n01]);
                    else tris.AddRange([n00, n11, n10, n00, n01, n11]);
                }
        }

        return [.. tris];
    }

    private double MeasureLayers()
    {
        if (Voxels.Length == 0) return 0;
        var thin = new int[Voxels.Length];
        Array.Fill(thin, int.MaxValue);
        // Tramos llenos a lo largo de cada eje: cada vóxel guarda el más corto de los tres que lo cruzan.
        for (int axis = 0; axis < 3; axis++)
        {
            int n = axis == 0 ? Nx : axis == 1 ? Ny : Nz;
            var run = new List<int>();
            for (int v = 0; v < Voxels.Length; v++)
            {
                var (i, j, k) = Cell(v);
                int prev = axis == 0 ? VoxelAt(i - 1, j, k) : axis == 1 ? VoxelAt(i, j - 1, k) : VoxelAt(i, j, k - 1);
                if (prev >= 0) continue;
                run.Clear();
                for (int s = axis == 0 ? i : axis == 1 ? j : k; s < n; s++)
                {
                    int w = axis == 0 ? VoxelAt(s, j, k) : axis == 1 ? VoxelAt(i, s, k) : VoxelAt(i, j, s);
                    if (w < 0) break;
                    run.Add(w);
                }

                foreach (int w in run) thin[w] = Math.Min(thin[w], run.Count);
            }
        }

        Array.Sort(thin);
        return thin[(int)(0.05 * (thin.Length - 1))];
    }
}
