// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

namespace Unicomp.Core.Mechanics.Fem;

/// <summary>
/// Voxeliza una malla cerrada (diseno-mecanica.md §5.2, ronda M4.1): 3 × 3 rayos en +z por cada columna de vóxeles, cortados con todos
/// los triángulos; el número de vueltas (la suma de los signos de los cortes) dice qué tramos van por dentro, y lo que esos tramos
/// recorren dentro de cada vóxel es su fracción llena. Los vóxeles con menos del 1 % se dejan fuera y los demás entran con su fracción
/// (rigidez y masa por ella, como el método de las celdas finitas): así una pared de 1,2 mm con vóxeles de 0,5 no pesa ni aguanta como
/// una de 1,5 y el volumen queda a ± 2 % del de la malla. Sirve igual para la teselación de OCCT de una pieza modelada que para un STL importado o una lámina extruida. Los rayos van
/// apenas corridos del centro para no pasar por aristas ni vértices (un corte doble o perdido cambiaría la paridad).
/// </summary>
public static class Voxelizer
{
    /// <summary>Nodos por defecto (§5.2): 60 000, unos 180 000 grados de libertad.</summary>
    public const int DefaultMaxNodes = 60_000;

    // Una retícula más grande que esto no cabe con holgura en memoria (un int por celda y por esquina).
    private const long MaxCells = 24_000_000;

    // Rayos por lado de columna (Sub × Sub por vóxel) y la fracción llena por debajo de la cual el vóxel se deja vacío.
    private const int Sub = 3;
    private const double MinFraction = 0.01;

    /// <summary>
    /// La malla de tetraedros con paso <paramref name="step"/> (mm) o, sin él, el paso más fino que no pase de <paramref name="maxNodes"/>
    /// nodos (se tantea desde el volumen y se corrige con la cuenta real).
    /// </summary>
    public static TetMesh Build(PartMesh mesh, int maxNodes = DefaultMaxNodes, double? step = null, CancellationToken cancel = default)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        if (mesh.TriangleCount == 0) throw new ArgumentException("La malla no tiene triángulos.");
        double volume = Math.Abs(mesh.Volume);
        if (volume <= 0) throw new ArgumentException("La malla no encierra volumen (abierta o con las normales hacia dentro).");
        if (step is { } fixedStep)
        {
            if (!(fixedStep > 0)) throw new ArgumentOutOfRangeException(nameof(step), "El paso tiene que ser positivo.");
            return Voxelize(mesh, fixedStep, cancel);
        }

        if (maxNodes < 100) throw new ArgumentOutOfRangeException(nameof(maxNodes), "Hacen falta al menos 100 nodos.");
        var size = mesh.Size;
        double h = Math.Max(Math.Cbrt(volume / maxNodes), Math.Cbrt((double)size.X * size.Y * size.Z / MaxCells));
        TetMesh? best = null;
        for (int tries = 0; tries < 8; tries++)
        {
            var t = Voxelize(mesh, h, cancel);
            if (t.NodeCount <= maxNodes)
            {
                best = t;
                // Bastante cerca del tope: no vale la pena afinar más.
                if (t.NodeCount > 0.8 * maxNodes) break;
                // Sin nodos (nada llega al 1 % de un vóxel) se parte el paso; multiplicar por ∛0 lo dejaría en 0.
                h = t.NodeCount == 0 ? h / 2 : h * Math.Cbrt((double)t.NodeCount / maxNodes) * 1.01;
                continue;
            }

            if (best is not null) break;
            h *= Math.Cbrt((double)t.NodeCount / maxNodes) * 1.02;
        }

        return best ?? throw new InvalidOperationException("No se encontró un paso que quepa en el número de nodos.");
    }

    private static TetMesh Voxelize(PartMesh mesh, double h, CancellationToken cancel)
    {
        var min = mesh.Min;
        var size = mesh.Size;
        int nx = Math.Max(1, (int)Math.Ceiling(size.X / h - 1e-6)), ny = Math.Max(1, (int)Math.Ceiling(size.Y / h - 1e-6)), nz = Math.Max(1, (int)Math.Ceiling(size.Z / h - 1e-6));
        if ((long)(nx + 1) * (ny + 1) * (nz + 1) > MaxCells * 2) throw new InvalidOperationException("La retícula de vóxeles no cabe en memoria: suba el paso.");
        int[] n = [nx, ny, nz];
        double[] o = [min.X, min.Y, min.Z];
        // Rayos a lo largo de los tres ejes. Un rayo paralelo a una pared solo la muestrea (dentro o fuera); uno que la cruza mide bien
        // lo que el vóxel tiene lleno. Cada vóxel toma el eje con más rayos que lo cruzan a medias (el que corta su superficie).
        var axes = new Dictionary<int, (double Covered, int Partial)>[3];
        Parallel.For(0, 3, a => axes[a] = Cast(mesh, a, h, n, o, cancel));
        var fill = new Dictionary<int, double>();
        foreach (int g in axes[0].Keys.Concat(axes[1].Keys).Concat(axes[2].Keys).Distinct())
        {
            int best = -1, partial = -1;
            double sum = 0;
            int ties = 0;
            for (int a = 0; a < 3; a++)
            {
                // Un eje cuyos rayos no pasaron por el vóxel no sabe nada de él: no entra en la media.
                if (!axes[a].TryGetValue(g, out var hit)) continue;
                var (covered, part) = hit;
                if (part > partial) (best, partial, sum, ties) = (a, part, covered, 1);
                else if (part == partial)
                {
                    sum += covered;
                    ties++;
                }
            }

            double f = sum / ties / (Sub * Sub * h);
            if (best >= 0 && f >= MinFraction) fill[g] = Math.Min(f, 1);
        }

        var filled = fill.Keys.ToArray();
        Array.Sort(filled);
        return Assemble(h, o[0], o[1], o[2], nx, ny, nz, filled, [.. filled.Select(g => fill[g])]);
    }

    /// <summary>
    /// Sub × Sub rayos por columna a lo largo del eje <paramref name="w"/>: por cada vóxel tocado, lo que sus rayos recorren por dentro
    /// (mm, sumado) y cuántos lo cruzan a medias.
    /// </summary>
    private static Dictionary<int, (double Covered, int Partial)> Cast(PartMesh mesh, int w, double h, int[] n, double[] o, CancellationToken cancel)
    {
        int u = (w + 1) % 3, v = (w + 2) % 3;
        int nu = n[u], nv = n[v], nw = n[w];
        // Corrimiento de los rayos: irracional y diminuto, para no caer en aristas ni vértices.
        double eu = h * 1.3e-6 * Math.PI, ev = h * 0.7e-6 * Math.E, hs = h / Sub;
        int su = nu * Sub, sv = nv * Sub;
        var hits = new List<(double W, int Sign)>?[su * sv];
        var tris = mesh.Triangles;
        var p = mesh.Positions;
        for (int t = 0; t < tris.Length; t += 3)
        {
            if ((t & 0xFFF) == 0) cancel.ThrowIfCancellationRequested();
            double au = p[3 * tris[t] + u], av = p[3 * tris[t] + v], aw = p[3 * tris[t] + w];
            double bu = p[3 * tris[t + 1] + u], bv = p[3 * tris[t + 1] + v], bw = p[3 * tris[t + 1] + w];
            double cu = p[3 * tris[t + 2] + u], cv = p[3 * tris[t + 2] + v], cw = p[3 * tris[t + 2] + w];
            double area = (bu - au) * (cv - av) - (bv - av) * (cu - au);
            if (Math.Abs(area) < 1e-18) continue;
            // (u, v, w) es una permutación cíclica de (x, y, z): el signo de la normal en w es el del área.
            int sign = area > 0 ? 1 : -1;
            int i0 = Math.Max(0, (int)Math.Floor((Math.Min(au, Math.Min(bu, cu)) - o[u]) / hs - 0.5)), i1 = Math.Min(su - 1, (int)Math.Ceiling((Math.Max(au, Math.Max(bu, cu)) - o[u]) / hs - 0.5));
            int j0 = Math.Max(0, (int)Math.Floor((Math.Min(av, Math.Min(bv, cv)) - o[v]) / hs - 0.5)), j1 = Math.Min(sv - 1, (int)Math.Ceiling((Math.Max(av, Math.Max(bv, cv)) - o[v]) / hs - 0.5));
            for (int j = j0; j <= j1; j++)
            {
                double y = o[v] + (j + 0.5) * hs + ev;
                for (int i = i0; i <= i1; i++)
                {
                    double x = o[u] + (i + 0.5) * hs + eu;
                    double w0 = ((bu - x) * (cv - y) - (bv - y) * (cu - x)) / area;
                    double w1 = ((cu - x) * (av - y) - (cv - y) * (au - x)) / area;
                    double w2 = 1 - w0 - w1;
                    if (w0 < 0 || w1 < 0 || w2 < 0) continue;
                    (hits[i + su * j] ??= []).Add((w0 * aw + w1 * bw + w2 * cw, sign));
                }
            }
        }

        var cells = new Dictionary<int, (double Covered, int Partial)>();
        Span<int> idx = stackalloc int[3];
        for (int s = 0; s < hits.Length; s++)
        {
            var list = hits[s];
            if (list is null) continue;
            int ci = s % su / Sub, cj = s / su / Sub;
            list.Sort((a, b) => a.W.CompareTo(b.W));
            int winding = 0;
            for (int q = 0; q + 1 < list.Count; q++)
            {
                winding += list[q].Sign;
                if (winding == 0) continue;
                // De list[q] a list[q + 1] el rayo va por dentro: se reparte en los vóxeles que cruza.
                double z0 = list[q].W - o[w], z1 = list[q + 1].W - o[w];
                for (int k = Math.Max(0, (int)(z0 / h)); k < nw && k * h < z1; k++)
                {
                    double len = Math.Max(0, Math.Min(z1, (k + 1) * h) - Math.Max(z0, k * h));
                    if (len <= 0) continue;
                    idx[u] = ci;
                    idx[v] = cj;
                    idx[w] = k;
                    int g = idx[0] + n[0] * (idx[1] + n[1] * idx[2]);
                    var (covered, partial) = cells.GetValueOrDefault(g);
                    cells[g] = (covered + len, partial + (len < h * (1 - 1e-9) ? 1 : 0));
                }
            }
        }

        return cells;
    }

    /// <summary>La malla de una lista de vóxeles llenos (índices de retícula ordenados): numera las esquinas en el orden de la retícula.</summary>
    internal static TetMesh Assemble(double h, double ox, double oy, double oz, int nx, int ny, int nz, int[] voxels, double[]? fractions = null)
    {
        int gx = nx + 1, gy = ny + 1;
        var gridNode = new int[gx * gy * (nz + 1)];
        Array.Fill(gridNode, -1);
        foreach (int g in voxels)
        {
            int i = g % nx, j = g / nx % ny, k = g / (nx * ny);
            for (int c = 0; c < 8; c++) gridNode[i + (c & 1) + gx * (j + (c >> 1 & 1) + gy * (k + (c >> 2 & 1)))] = 0;
        }

        int count = 0;
        for (int g = 0; g < gridNode.Length; g++)
            if (gridNode[g] == 0) gridNode[g] = ++count;
        var nodes = new double[3 * count];
        for (int g = 0; g < gridNode.Length; g++)
        {
            if (gridNode[g] <= 0) continue;
            int n = --gridNode[g];
            nodes[3 * n] = ox + g % gx * h;
            nodes[3 * n + 1] = oy + g / gx % gy * h;
            nodes[3 * n + 2] = oz + g / (gx * gy) * h;
        }

        var voxelNodes = new int[8 * voxels.Length];
        for (int v = 0; v < voxels.Length; v++)
        {
            int g = voxels[v], i = g % nx, j = g / nx % ny, k = g / (nx * ny);
            for (int c = 0; c < 8; c++) voxelNodes[8 * v + c] = gridNode[i + (c & 1) + gx * (j + (c >> 1 & 1) + gy * (k + (c >> 2 & 1)))];
        }

        return new TetMesh(h, ox, oy, oz, nx, ny, nz, voxels, voxelNodes, nodes, fractions ?? [.. Enumerable.Repeat(1.0, voxels.Length)]);
    }

    /// <summary>Una caja de <paramref name="nx"/> × <paramref name="ny"/> × <paramref name="nz"/> vóxeles de lado <paramref name="h"/> desde el origen (pruebas de libro).</summary>
    public static TetMesh Box(int nx, int ny, int nz, double h, double ox = 0, double oy = 0, double oz = 0) =>
        Assemble(h, ox, oy, oz, nx, ny, nz, [.. Enumerable.Range(0, nx * ny * nz)]);

    /// <summary>Una caja de la que se quitan los vóxeles cuyo centro cumple <paramref name="empty"/> (placa con agujero).</summary>
    public static TetMesh Box(int nx, int ny, int nz, double h, Func<double, double, double, bool> empty)
    {
        ArgumentNullException.ThrowIfNull(empty);
        return Assemble(h, 0, 0, 0, nx, ny, nz, [.. Enumerable.Range(0, nx * ny * nz).Where(g => !empty((g % nx + 0.5) * h, (g / nx % ny + 0.5) * h, (g / (nx * ny) + 0.5) * h))]);
    }
}
