// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

namespace Unicomp.Core.Mechanics.Fem;

/// <summary>
/// Precondicionador multimalla geométrico para el gradiente conjugado (§5.2, «más adelante IC(0)»: se pasó directamente a multimalla, que
/// en una retícula de vóxeles sale casi solo). Cada nivel es la retícula al doble de paso (<see cref="TetMesh.Coarsen"/>), con su rigidez
/// rediscretizada con las fracciones medias; la prolongación es la interpolación lineal de Kuhn del nivel grueso en los nodos finos y la
/// restricción, su traspuesta. Un ciclo en V con 2 + 2 barridos de Jacobi por bloques amortiguado (ω = 0,6) en cada nivel y 30 en el más
/// grueso; los apoyos pasan a los nodos gruesos que coinciden con nodos finos apoyados, y en cada nivel las correcciones se proyectan.
/// Es simétrico (los mismos barridos antes y después), como pide el gradiente conjugado. Con Jacobi solo, una viga esbelta de 60 000 nodos
/// pasaba de 5000 iteraciones; con esto baja a unas decenas.
/// </summary>
internal sealed class Multigrid
{
    private const double Omega = 0.6;
    private const int Smooth = 2, CoarseSweeps = 30, MinNodes = 2000, MaxLevels = 6;

    private sealed class Level
    {
        public required TetMesh Mesh { get; init; }
        public required SymmetricBlockMatrix K { get; init; }
        public required Dictionary<int, double[]> Projector { get; init; }
        public required double[] Jacobi { get; init; }
        // Del nivel más grueso a este: 4 nodos gruesos y sus pesos por nodo de este nivel.
        public int[]? FromCoarse { get; set; }
        public double[]? Weights { get; set; }
        public double[] R = [], Z = [], T = [];
    }

    private readonly List<Level> _levels;

    private Multigrid(List<Level> levels) => _levels = levels;

    /// <summary>La jerarquía, o null si la malla es tan chica que Jacobi basta.</summary>
    public static Multigrid? Build(TetMesh mesh, double e, double nu, SymmetricBlockMatrix k, Dictionary<int, double[]> projector)
    {
        if (mesh.NodeCount < 2 * MinNodes) return null;
        var levels = new List<Level> { Make(mesh, k, projector) };
        while (levels.Count < MaxLevels && levels[^1].Mesh.NodeCount > MinNodes && levels[^1].Mesh.Coarsen() is { } coarse && coarse.NodeCount < levels[^1].Mesh.NodeCount)
        {
            var fine = levels[^1];
            var cp = CoarseProjector(fine, coarse);
            var level = Make(coarse, FemProblem.Assemble(coarse, e, nu), cp);
            Link(fine, coarse);
            levels.Add(level);
        }

        return levels.Count > 1 ? new Multigrid(levels) : null;
    }

    private static Level Make(TetMesh mesh, SymmetricBlockMatrix k, Dictionary<int, double[]> projector)
    {
        int n = 3 * mesh.NodeCount;
        return new Level { Mesh = mesh, K = k, Projector = projector, Jacobi = FemProblem.Preconditioner(k, projector), R = new double[n], Z = new double[n], T = new double[n] };
    }

    /// <summary>Los apoyos del nivel grueso: los de los nodos finos que caen justo en un nodo grueso.</summary>
    private static Dictionary<int, double[]> CoarseProjector(Level fine, TetMesh coarse)
    {
        var p = new Dictionary<int, double[]>();
        Span<int> nodes = stackalloc int[4];
        Span<double> w = stackalloc double[4];
        foreach (var (node, m) in fine.Projector)
        {
            var (x, y, z) = fine.Mesh.Node(node);
            double fx = (x - coarse.Origin.X) / coarse.H, fy = (y - coarse.Origin.Y) / coarse.H, fz = (z - coarse.Origin.Z) / coarse.H;
            if (Math.Abs(fx - Math.Round(fx)) > 1e-6 || Math.Abs(fy - Math.Round(fy)) > 1e-6 || Math.Abs(fz - Math.Round(fz)) > 1e-6) continue;
            if (!coarse.Locate(x, y, z, out int voxel, out double s, out double t, out double u)) continue;
            coarse.Weights(voxel, s, t, u, nodes, w);
            for (int i = 0; i < 4; i++)
                if (w[i] > 1 - 1e-6) p[nodes[i]] = m;
        }

        return p;
    }

    /// <summary>La interpolación del nivel grueso en cada nodo del fino.</summary>
    private static void Link(Level fine, TetMesh coarse)
    {
        int n = fine.Mesh.NodeCount;
        var idx = new int[4 * n];
        var w = new double[4 * n];
        Parallel.For(0, n, node =>
        {
            var (x, y, z) = fine.Mesh.Node(node);
            if (!coarse.Locate(x, y, z, out int voxel, out double s, out double t, out double u)) return;
            coarse.Weights(voxel, s, t, u, idx.AsSpan(4 * node, 4), w.AsSpan(4 * node, 4));
        });
        fine.FromCoarse = idx;
        fine.Weights = w;
    }

    /// <summary>z ≈ K⁻¹·r con un ciclo en V (r y z con los apoyos ya proyectados).</summary>
    public void Apply(double[] r, double[] z)
    {
        Cycle(0, r, z);
        FemProblem.Project(_levels[0].Projector, z);
    }

    private void Cycle(int l, double[] r, double[] z)
    {
        var level = _levels[l];
        Array.Clear(z);
        if (l == _levels.Count - 1)
        {
            for (int i = 0; i < CoarseSweeps; i++) Sweep(level, r, z);
            return;
        }

        for (int i = 0; i < Smooth; i++) Sweep(level, r, z);
        // Residuo, restringido al grueso.
        level.K.Multiply(z, level.T);
        for (int i = 0; i < r.Length; i++) level.T[i] = r[i] - level.T[i];
        FemProblem.Project(level.Projector, level.T);
        var coarse = _levels[l + 1];
        Array.Clear(coarse.R);
        var idx = level.FromCoarse!;
        var w = level.Weights!;
        for (int node = 0; node < level.Mesh.NodeCount; node++)
            for (int k = 0; k < 4; k++)
            {
                double wk = w[4 * node + k];
                if (wk == 0) continue;
                int c = idx[4 * node + k];
                coarse.R[3 * c] += wk * level.T[3 * node];
                coarse.R[3 * c + 1] += wk * level.T[3 * node + 1];
                coarse.R[3 * c + 2] += wk * level.T[3 * node + 2];
            }
        FemProblem.Project(coarse.Projector, coarse.R);
        Cycle(l + 1, coarse.R, coarse.Z);
        // Prolongación de la corrección.
        Parallel.For(0, level.Mesh.NodeCount, node =>
        {
            for (int k = 0; k < 4; k++)
            {
                double wk = w[4 * node + k];
                if (wk == 0) continue;
                int c = idx[4 * node + k];
                z[3 * node] += wk * coarse.Z[3 * c];
                z[3 * node + 1] += wk * coarse.Z[3 * c + 1];
                z[3 * node + 2] += wk * coarse.Z[3 * c + 2];
            }
        });
        FemProblem.Project(level.Projector, z);
        for (int i = 0; i < Smooth; i++) Sweep(level, r, z);
    }

    /// <summary>z ← z + ω·P·D⁻¹·P·(r − K·z): Jacobi por bloques amortiguado, con los apoyos.</summary>
    private static void Sweep(Level level, double[] r, double[] z)
    {
        level.K.Multiply(z, level.T);
        for (int i = 0; i < r.Length; i++) level.T[i] = r[i] - level.T[i];
        FemProblem.Project(level.Projector, level.T);
        FemProblem.Apply(level.Jacobi, level.T, level.T);
        FemProblem.Project(level.Projector, level.T);
        for (int i = 0; i < z.Length; i++) z[i] += Omega * level.T[i];
    }
}
