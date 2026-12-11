// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Cad.Kernel;

namespace Unicomp.App.Shell;

/// <summary>Autoprueba del kernel del CAD en el exe AOT (diseno-cad.md C0.2): carga OCCT y Manifold desde occt\ y manifold\ junto al exe.</summary>
internal sealed partial class MainWindow
{
    /// <summary>
    /// Cubo de 10 con redondeo de 1 (997,854 mm³ ± 0,01 %), STEP de ida y vuelta en <c>dist\autoprueba-kernel.step</c>,
    /// una booleana típica cronometrada y una unión de Manifold. Devuelve las líneas del informe con los tiempos.
    /// </summary>
    private static string SelfTestKernel(string dist)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        OcctKernel kernel = OcctKernel.Create();
        double first = clock.Elapsed.TotalMilliseconds;

        using Solid cube = kernel.Box(new Point3d(0, 0, 0), 10, 10, 10);
        int edge = kernel.Find(cube, SubshapeKind.Edge, new Bounds3d(new Point3d(10, 10, 0), new Point3d(10, 10, 10)))[0];
        using Solid rounded = kernel.Fillet(cube, [edge], 1);
        double volume = kernel.MassProperties(rounded).Volume;
        double expected = 1000 - (1 - Math.PI / 4) * 10;
        if (Math.Abs(volume - expected) > expected * 1e-4) throw new InvalidDataException($"Autoprueba: el redondeo dio {volume} mm³ y debía dar {expected:0.000}.");

        string step = Path.Combine(dist, "autoprueba-kernel.step");
        kernel.WriteStep(rounded, step);
        using Solid back = kernel.ReadStep(step);
        double stepVolume = kernel.MassProperties(back).Volume;
        if (Math.Abs(stepVolume - volume) > volume * 1e-6) throw new InvalidDataException($"Autoprueba: el STEP volvió con {stepVolume} mm³ en vez de {volume}.");

        // Booleana típica: placa de 80×60×5 menos 4 taladros de M3 y un hueco, como una tapa de caja.
        clock.Restart();
        using Solid plate = kernel.Box(new Point3d(0, 0, 0), 80, 60, 5);
        Solid part = kernel.Copy(plate);
        foreach (var (x, y) in new[] { (5.0, 5.0), (75.0, 5.0), (75.0, 55.0), (5.0, 55.0) })
        {
            using Solid drill = kernel.Cylinder(new Point3d(x, y, -1), new Point3d(0, 0, 1), 1.6, 7);
            using Solid previous = part;
            part = kernel.Combine(BooleanOp.Cut, previous, drill);
        }
        using (Solid window = kernel.Box(new Point3d(20, 20, -1), 40, 20, 7))
        using (Solid previous = part)
            part = kernel.Combine(BooleanOp.Cut, previous, window);
        double booleans = clock.Elapsed.TotalMilliseconds / 5;
        int triangles = kernel.Mesh(part).TriangleCount;
        part.Dispose();

        float[] a = [0, 0, 0, 2, 0, 0, 0, 2, 0, 0, 0, 2];
        uint[] tetra = [0, 2, 1, 0, 1, 3, 1, 2, 3, 0, 3, 2];
        using MeshSolid m1 = MeshSolid.FromTriangles(a, tetra);
        using MeshSolid m2 = m1.Translate(0.5, 0.5, 0.5);
        using MeshSolid union = m1.Union(m2);
        if (union.Status != MeshStatus.Ok || union.Volume <= m1.Volume) throw new InvalidDataException("Autoprueba: la unión de Manifold no es estanca.");

        return $"kernel: {kernel.Version}, carga {OcctKernel.LoadTime?.TotalMilliseconds ?? first:0} ms, redondeo {volume:0.000} mm3, step ida y vuelta {stepVolume:0.000} mm3, booleana {booleans:0.0} ms, tapa {triangles} triangulos, manifold {union.Volume:0.000} mm3\n";
    }
}
