// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Diagnostics;
using Unicomp.Core.Mechanics;
using Unicomp.Core.Mechanics.Fem;
using Unicomp.Core.Serialization;
using Xunit.Abstractions;

namespace Unicomp.Core.Tests;

/// <summary>Pruebas de libro del nivel 2 (ronda M4): cilindro de Lamé, viga en tres puntos y volumen de las piezas de las monedas.</summary>
public class FemBookTests(ITestOutputHelper output)
{
    private const double Steel = 200_000, SteelNu = 0.3;

    /// <summary>
    /// Lamé: σθ(r) = A + B/r², A = p·a²/(b²−a²), B = A·b². En deformación plana,
    /// u(r) = (1+ν)·[(1−2ν)·A·r+B/r]/E, de donde u(b) = 2·p·a²·b·(1−ν²)/(E·(b²−a²)).
    /// Fuente: Cambridge, Engineering Tripos 2005, Paper 2, pregunta 3(a):
    /// https://teaching.eng.cam.ac.uk/system/files/P2A2005Q3C007.pdf.
    /// </summary>
    [Fact]
    public void Thick_cylinder_matches_Lame_in_plane_strain()
    {
        const double inner = 10, outer = 20, length = 20, h = 0.5, pressure = 10;
        var mesh = Voxelizer.Box(40, 40, 40, h, (x, y, _) =>
            x * x + y * y < inner * inner || x * x + y * y > outer * outer);
        var problem = new FemProblem(mesh, Steel, SteelNu);
        FemBoundary.Slide(problem, FemBoundary.Select(mesh, (c, n) => c.X < 1e-9 && n.X < -0.9));
        FemBoundary.Slide(problem, FemBoundary.Select(mesh, (c, n) => c.Y < 1e-9 && n.Y < -0.9));
        FemBoundary.Slide(problem, FemBoundary.Select(mesh, (c, n) => c.Z < 1e-9 && n.Z < -0.9));
        FemBoundary.Slide(problem, FemBoundary.Select(mesh, (c, n) => c.Z > length - 1e-9 && n.Z > 0.9));
        var face = InnerQuarterCylinder(inner, length);
        var hole = FemBoundary.Select(mesh, (c, n) =>
            c.X * n.X + c.Y * n.Y < -1e-9 && c.X > 1e-9 && c.Y > 1e-9 &&
            c.X * c.X + c.Y * c.Y < (inner + h) * (inner + h));
        Assert.NotEmpty(hole);
        FemBoundary.Pressure(problem, hole, pressure, face);
        var solution = problem.Solve();
        Assert.True(solution.Converged, $"Lamé: residuo {solution.Residual:G6}");

        var outside = FemBoundary.Nodes(mesh, FemBoundary.Select(mesh, (c, n) =>
            c.X * n.X + c.Y * n.Y > 1e-9 &&
            c.X * c.X + c.Y * c.Y > (outer - h) * (outer - h)));
        Assert.NotEmpty(outside);
        double displacement = outside.Average(i =>
        {
            var (x, y, _) = mesh.Node(i);
            return (x * solution.Displacements[3 * i] + y * solution.Displacements[3 * i + 1]) / Math.Sqrt(x * x + y * y);
        });
        double bookDisplacement = 2 * pressure * inner * inner * outer * (1 - SteelNu * SteelNu) /
            (Steel * (outer * outer - inner * inner));
        double a = pressure * inner * inner / (outer * outer - inner * inner), b = a * outer * outer;
        var ring = Enumerable.Range(0, mesh.NodeCount).Where(i =>
        {
            var (x, y, _) = mesh.Node(i);
            double r = Math.Sqrt(x * x + y * y);
            return r >= inner + h && r <= inner + 2 * h;
        }).ToArray();
        Assert.NotEmpty(ring);
        var stresses = ring.Select(i =>
        {
            var (x, y, _) = mesh.Node(i);
            double r = Math.Sqrt(x * x + y * y);
            double actual = FemSolution.Normal(solution.NodeStress.AsSpan(6 * i, 6), -y / r, x / r, 0);
            double book = a + b / (r * r);
            return (Node: i, Actual: actual, Book: book, Error: actual / book - 1);
        }).ToArray();
        var worst = stresses.MaxBy(s => Math.Abs(s.Error));
        output.WriteLine($"Lamé: u(b) medio {displacement:G9} mm; libro {bookDisplacement:G9} mm; error {displacement / bookDisplacement - 1:P4}");
        output.WriteLine($"Lamé: σθ(a) de libro {a + b / (inner * inner):G9} MPa; anillo [{inner + h}, {inner + 2 * h}] mm, {ring.Length} nodos");
        output.WriteLine($"Lamé: σθ media {stresses.Average(s => s.Actual):G9} MPa; libro medio {stresses.Average(s => s.Book):G9} MPa; peor nodo {worst.Node}: {worst.Actual:G9} frente a {worst.Book:G9} MPa, error {worst.Error:P4}");
        output.WriteLine($"Lamé: {mesh.NodeCount} nodos, {solution.Iterations} iteraciones, {solution.SolveTime.TotalSeconds:F3} s de resolución");
        Assert.InRange(displacement / bookDisplacement - 1, -0.05, 0.05);
        // La media del anillo contra la de libro: nodo a nodo, la escalera del agujero da picos de ± 20 % (el peor sale arriba).
        Assert.InRange(stresses.Average(s => s.Actual) / stresses.Average(s => s.Book) - 1, -0.05, 0.05);
    }

    private static FemFace InnerQuarterCylinder(double radius, double length)
    {
        const int segments = 128;
        var triangles = new List<double>();
        for (int j = 0; j < segments; j++)
        {
            double a = Math.PI / 2 * j / segments, b = Math.PI / 2 * (j + 1) / segments;
            double x0 = radius * Math.Cos(a), y0 = radius * Math.Sin(a);
            double x1 = radius * Math.Cos(b), y1 = radius * Math.Sin(b);
            // Normal hacia el eje: hacia fuera del material del tubo.
            triangles.AddRange([x0, y0, 0, x1, y1, length, x1, y1, 0]);
            triangles.AddRange([x0, y0, 0, x0, y0, length, x1, y1, length]);
        }
        return new FemFace([.. triangles]);
    }

    /// <summary>
    /// Viga simplemente apoyada, carga central: δ = P·L³/(48·E·I), σx = M·c/I, M = P·L/4, I = b·h³/12.
    /// Fuente: NCEES, FE Reference Handbook 9.5, Mechanics of Materials, Simply Supported Beam Slopes and Deflections:
    /// https://www.cee.msstate.edu/wp-content/uploads/NCEES-FE-REference-Handbook-9-5.pdf.
    /// </summary>
    [Fact]
    public void Three_point_bending_matches_the_simply_supported_beam()
    {
        const double length = 120, width = 10, depth = 8, force = 200, h = 1;
        var mesh = Voxelizer.Box(120, 8, 10, h);
        var problem = new FemProblem(mesh, Steel, SteelNu);
        foreach (int i in Enumerable.Range(0, mesh.NodeCount))
        {
            var (x, y, _) = mesh.Node(i);
            if (y == 0 && (x == 0 || x == length)) problem.FixDirection(i, 0, 1, 0);
        }
        int origin = FemTests.Closest(mesh, 0, 0, width / 2);
        problem.FixDirection(origin, 1, 0, 0);
        problem.FixDirection(origin, 0, 0, 1);
        // Sin esto la viga gira alrededor de y (la vertical) sobre el nodo de origen.
        problem.FixDirection(FemTests.Closest(mesh, length, 0, width / 2), 0, 0, 1);
        Assert.Null(problem.Unrestrained());
        var load = Enumerable.Range(0, mesh.NodeCount).Where(i =>
            mesh.Node(i) is var q && q.X == length / 2 && q.Y == depth).ToArray();
        Assert.NotEmpty(load);
        foreach (int i in load) problem.AddForce(i, 0, -force / load.Length, 0);
        var solution = problem.Solve();
        Assert.True(solution.Converged, $"Tres puntos: residuo {solution.Residual:G6}");
        var neutral = Enumerable.Range(0, mesh.NodeCount).Where(i =>
            mesh.Node(i) is var q && q.X == length / 2 && q.Y == depth / 2).ToArray();
        var bottom = Enumerable.Range(0, mesh.NodeCount).Where(i =>
            mesh.Node(i) is var q && q.X == length / 2 && q.Y == 0).ToArray();
        Assert.NotEmpty(neutral);
        Assert.NotEmpty(bottom);
        double inertia = width * depth * depth * depth / 12;
        double bookDeflection = force * length * length * length / (48 * Steel * inertia);
        double deflection = -neutral.Average(i => solution.Displacements[3 * i + 1]);
        double bookStress = force * length / 4 * (depth / 2) / inertia;
        double stress = bottom.Average(i => solution.NodeStress[6 * i]);
        output.WriteLine($"Tres puntos: δ {deflection:G9} mm; libro {bookDeflection:G9} mm; error {deflection / bookDeflection - 1:P4}");
        output.WriteLine($"Tres puntos: σx inferior media {stress:G9} MPa; libro {bookStress:G9} MPa; error {stress / bookStress - 1:P4}");
        output.WriteLine($"Tres puntos: {mesh.NodeCount} nodos, {solution.Iterations} iteraciones, {solution.SolveTime.TotalSeconds:F3} s de resolución");
        Assert.InRange(deflection / bookDeflection - 1, -0.10, 0.03);
        Assert.InRange(stress / bookStress - 1, -0.15, 0.15);
    }

    /// <summary>
    /// Conservación de volumen: V de vóxeles = N·h³, comparado con |Σ a·(b×c)/6| de la malla cerrada, error máximo 2 %.
    /// Fuente: teorema de la divergencia aplicado a una superficie triangular orientada (la fórmula de PartMesh.Volume);
    /// geometrías de guias/monedas-mecanica.unicomp, igual que CoinsMechanicsTests.
    /// </summary>
    [Fact]
    public void Every_watertight_imported_coin_part_preserves_its_volume()
    {
        var clock = Stopwatch.StartNew();
        string path = Path.Combine(Path.GetDirectoryName(MechanicsLibraryTests.BuildFile("x"))!, "..", "guias", CoinsMechanics.File);
        using var stream = File.OpenRead(path);
        var model = UnicompFile.Load(stream).Mechanics;
        var errors = new List<(string Name, double Book, double Actual, double Error)>();
        foreach (var part in model.Parts.Where(p => p.Kind == PartKind.Imported))
        {
            var mesh = model.MeshOf(part);
            if (mesh?.IsClosed != true) continue;
            var voxels = Voxelizer.Build(mesh, 8_000);
            double book = Math.Abs(mesh.Volume), error = voxels.Volume / book - 1;
            errors.Add(($"{part.Name} ({part.Id})", book, voxels.Volume, error));
        }
        clock.Stop();
        Assert.NotEmpty(errors);
        var worst = errors.MaxBy(e => Math.Abs(e.Error));
        output.WriteLine($"Monedas: {errors.Count} piezas estancas; peor error {worst.Error:P4}, {worst.Name}, volumen {worst.Actual:G9} frente a {worst.Book:G9} mm³");
        output.WriteLine($"Monedas: error absoluto medio {errors.Average(e => Math.Abs(e.Error)):P4}; tiempo total {clock.Elapsed.TotalSeconds:F3} s");
        var failures = errors.Where(e => !double.IsFinite(e.Error) || Math.Abs(e.Error) > 0.02).ToArray();
        Assert.True(failures.Length == 0, "Volumen fuera de ±2 %:" + Environment.NewLine +
            string.Join(Environment.NewLine, failures.Select(e => $"{e.Name}: {e.Actual:G9} frente a {e.Book:G9} mm³, error {e.Error:P4}")));
    }
}
