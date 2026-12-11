// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Mechanics.Fem;
using Xunit.Abstractions;

namespace Unicomp.Core.Tests;

/// <summary>Solo corre con UNICOMP_MEDIR_FEM=1 (tarda): los tiempos de la tabla de §5.2 para experimentos.md §18.</summary>
public sealed class FemTimingFactAttribute : FactAttribute
{
    public FemTimingFactAttribute() => Skip = Environment.GetEnvironmentVariable("UNICOMP_MEDIR_FEM") == "1" ? null : "Medición: UNICOMP_MEDIR_FEM=1.";
}

/// <summary>
/// Tamaños y tiempos del nivel 2 (diseno-mecanica.md §5.2, ronda M4.2): un cilindro de Ø 20 × 80 mm en voladizo (empotrado en una base, 100 N
/// de lado en la otra) con 10 000, 60 000 y 200 000 nodos; voxelizada desde su malla, como una pieza del montaje.
/// </summary>
public class FemTimingTests(ITestOutputHelper output)
{
    [FemTimingFact]
    public void Sizes_and_times_of_the_table()
    {
        var mesh = FemTests.Cylinder(10, 80, 96);
        foreach (int nodes in new[] { 10_000, 60_000, 200_000 })
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var tets = Voxelizer.Build(mesh, nodes);
            var voxelize = clock.Elapsed;
            var p = new FemProblem(tets, 3500, 0.35);
            FemBoundary.Fix(p, FemBoundary.Select(tets, (c, n) => c.Z < tets.Origin.Z + 1e-6 && n.Z < -0.9));
            FemBoundary.Force(p, FemBoundary.Select(tets, (c, n) => c.Z > tets.Origin.Z + tets.Nz * tets.H - tets.H && n.Z > 0.9), 0, -100, 0);
            var s = p.Solve();
            output.WriteLine(string.Create(Mechanics.SpanishNumbers.Culture,
                $"| {tets.NodeCount} | {3 * tets.NodeCount} | {s.NonZeros / 1e6:0.0} M | {s.MatrixBytes / 1e6:0} MB | {s.Iterations} | {voxelize.TotalSeconds:0.00} s | {s.AssembleTime.TotalSeconds:0.00} s | {s.SolveTime.TotalSeconds:0.0} s | {Environment.ProcessorCount} |"));
            Assert.True(s.Converged);
        }
    }
}
