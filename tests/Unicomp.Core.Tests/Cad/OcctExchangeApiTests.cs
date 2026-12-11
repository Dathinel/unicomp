// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Cad.Kernel;

namespace Unicomp.Core.Tests.Cad;

/// <summary>API 6 de unicomp_occt (ronda C8): STEP con ensamblaje, nombres, colores y materiales por XCAF, y mallas como forma.</summary>
public class OcctExchangeApiTests
{
    private static OcctKernel K => Kernel.Occt;

    // El antivirus puede tener el archivo recién escrito abierto un momento: un temporal que no se borra no es un fallo.
    private static void Forget(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { }
    }

    private static double[] Move(double x, double y, double z) => [1, 0, 0, x, 0, 1, 0, y, 0, 0, 1, z];

    /// <summary>Motor de prueba: carcasa de 42,3 × 42,3 × 40 negra con la tapa de arriba plateada, eje de Ø5 × 24 de acero y dos tornillos iguales.</summary>
    private static (List<StepNode> Nodes, Solid[] Shapes) Motor()
    {
        var body = K.Box(new Point3d(-21.15, -21.15, 0), 42.3, 42.3, 40);
        var shaft = K.Cylinder(new Point3d(0, 0, 40), new Point3d(0, 0, 1), 2.5, 24);
        var screw = K.Cylinder(new Point3d(0, 0, 0), new Point3d(0, 0, 1), 1.5, 8);
        int top = K.Find(body, SubshapeKind.Face, new Bounds3d(new Point3d(-30, -30, 40), new Point3d(30, 30, 40)))[0];
        var faces = Enumerable.Repeat(-1, K.Count(body, SubshapeKind.Face)).ToArray();
        faces[top - 1] = 0xC8C8C8;
        var nodes = new List<StepNode>
        {
            new(-1, false, "NEMA 17 de prueba", StepNode.Identity),
            new(0, true, "Carcasa", StepNode.Identity) { Shape = body, Color = 0x202020, FaceColors = faces },
            new(0, true, "Eje", StepNode.Identity) { Shape = shaft, Color = 0xB0B0B0, Material = "Acero inoxidable", Density = 7.9 },
            new(0, true, "Tornillo M3", Move(15.5, 15.5, 40)) { Shape = screw, Color = 0x303030 },
            new(0, true, "Tornillo M3", Move(-15.5, -15.5, 40)) { Shape = screw, Color = 0x303030 },
        };
        return (nodes, [body, shaft, screw]);
    }

    [OcctTheory]
    [InlineData(StepSchema.Ap214)]
    [InlineData(StepSchema.Ap242)]
    public void EnsamblajeConNombresColoresYMaterial_VaYVuelveIgual(StepSchema schema)
    {
        string path = Path.Combine(Path.GetTempPath(), $"unicomp-xstep-{schema}-{Guid.NewGuid():N}.step");
        var (nodes, shapes) = Motor();
        try
        {
            K.WriteStepTree(nodes, path, schema);
            Assert.Contains(schema == StepSchema.Ap242 ? "AP242" : "AUTOMOTIVE_DESIGN", File.ReadAllText(path), StringComparison.OrdinalIgnoreCase);
            using var tree = K.ReadStepTree(path);
            var n = tree.Nodes;
            Assert.Equal(5, n.Count);
            Assert.False(n[0].IsPart);
            Assert.Equal("NEMA 17 de prueba", n[0].PartName);
            var parts = n.Where(x => x.IsPart).ToList();
            Assert.All(parts, p => Assert.Equal(0, p.Parent));
            Assert.Equal(["Carcasa", "Eje", "Tornillo M3", "Tornillo M3"], parts.Select(p => p.PartName));
            Assert.Equal([0x202020, 0xB0B0B0, 0x303030, 0x303030], parts.Select(p => p.Color));

            // Los dos tornillos son la misma pieza: una forma y dos instancias en su sitio.
            var screws = parts.Where(p => p.PartName == "Tornillo M3").ToList();
            Assert.Equal(screws[0].Prototype, screws[1].Prototype);
            Assert.NotNull(n[screws[0].Prototype].Shape);
            Assert.Null(screws[1].Shape);
            Assert.Equal(15.5, screws[0].Matrix12[3], 6);
            Assert.Equal(-15.5, screws[1].Matrix12[7], 6);
            Assert.Equal(40, screws[1].Matrix12[11], 6);

            var body = parts[0];
            Assert.Equal(42.3 * 42.3 * 40, K.MassProperties(body.Shape!).Volume, 6);
            Assert.Equal(Math.PI * 2.5 * 2.5 * 24, K.MassProperties(parts[1].Shape!).Volume, 6);
            Assert.NotNull(body.FaceColors);
            Assert.Equal(1, body.FaceColors!.Count(c => c == 0xC8C8C8));
            int silver = body.FaceColors!.ToList().IndexOf(0xC8C8C8) + 1;
            Assert.Equal(40, K.Face(body.Shape!, silver).Centroid.Z, 6);

            Assert.Equal("Acero inoxidable", parts[1].Material);
            Assert.Equal(7.9, parts[1].Density, 6);
        }
        finally
        {
            foreach (var s in shapes) s.Dispose();
            Forget(path);
        }
    }

    /// <summary>
    /// Modo caos, semilla 101: «el kernel tuvo un fallo interno» al exportar a STEP justo tras lanzar el estudio de movimiento o FEA, que
    /// usan el kernel en otro hilo sobre las mismas formas. Cuatro hilos a la vez (STEP, teselar, booleanas, masas) sobre una forma
    /// compartida no dan ningún fallo: el kernel atiende de uno en uno.
    /// </summary>
    [OcctFact]
    public void El_kernel_atiende_de_uno_en_uno_aunque_lo_llamen_varios_hilos()
    {
        string root = Path.Combine(Path.GetTempPath(), "unicomp-xstep-hilos-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(root);
        using var box = K.Box(new Point3d(0, 0, 0), 20, 20, 20);
        using var hole = K.Cylinder(new Point3d(10, 10, -1), new Point3d(0, 0, 1), 4, 22);
        using var shape = K.Combine(BooleanOp.Cut, box, hole);
        string fixed_ = Path.Combine(root, "fijo.step");
        K.WriteStep(shape, fixed_);
        var errors = new System.Collections.Concurrent.ConcurrentBag<string>();
        var until = DateTime.UtcNow.AddSeconds(4);
        void Hammer(Action<int> work)
        {
            for (int i = 0; DateTime.UtcNow < until; i++)
            {
                try { work(i); }
                catch (KernelException e) { errors.Add(e.Message); }
            }
        }
        try
        {
            Parallel.Invoke(
                () => Hammer(i => K.WriteStep(shape, Path.Combine(root, $"a{i % 3}.step"), StepSchema.Ap242)),
                () => Hammer(i => K.WriteStepTree([new(-1, false, "Raíz", StepNode.Identity), new(0, true, "Pieza", StepNode.Identity) { Shape = shape }], Path.Combine(root, $"b{i % 3}.step"))),
                () => Hammer(i => K.Mesh(shape, 0.01 + (i % 5) * 0.02)),
                () => Hammer(i => { using var u = K.Combine(BooleanOp.Fuse, shape, box); K.MassProperties(u); }),
                () => Hammer(i => K.Mesh(shape, 0.5 - (i % 5) * 0.09, 0.2 + (i % 3) * 0.1)),
                () => Hammer(i => { using var cut = K.Section(shape, new Point3d(0, 0, 5 + i % 10), new Point3d(0, 0, 1)); }),
                () => Hammer(i => { using var tree = K.ReadStepTree(fixed_); }),
                () => Hammer(i => K.HiddenLines(shape, new Point3d(1, 1, 1), new Point3d(1, -1, 0))));
            Assert.Empty(errors);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>Modo caos, semilla 101 (pasos 1134, 1238 y 1413): exportar a STEP en una carpeta con tildes, espacios y emojis, y en una ruta de más de 260.</summary>
    [OcctFact]
    public void Exporta_a_rutas_con_tildes_emojis_y_largas()
    {
        string root = Path.Combine(Path.GetTempPath(), "unicomp-xstep-ruta " + Guid.NewGuid().ToString("N")[..8]);
        string deep = Path.Combine(root, "carpeta ñandú 🚀", string.Join(Path.DirectorySeparatorChar, Enumerable.Repeat("subcarpeta con nombre largo ñ 😀", 6)));
        Directory.CreateDirectory(deep);
        using var cube = K.Box(new Point3d(0, 0, 0), 10, 10, 10);
        try
        {
            foreach (string path in new[] { Path.Combine(root, "guardado ñ.step"), Path.Combine(deep, "guardado-13 ñ.step") })
            {
                K.WriteStep(cube, path, StepSchema.Ap242);
                using var back = K.ReadStep(path);
                K.WriteStepTree([new(-1, false, "Raíz", StepNode.Identity), new(0, true, "Cubo", StepNode.Identity) { Shape = cube }], path);
                Assert.True(File.Exists(path));
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [OcctFact]
    public void NombresConTildes_SeConservan()
    {
        string path = Path.Combine(Path.GetTempPath(), $"unicomp-xstep-utf8-{Guid.NewGuid():N}.step");
        using var cube = K.Box(new Point3d(0, 0, 0), 10, 10, 10);
        try
        {
            K.WriteStepTree([new(-1, false, "Ensamble ñandú", StepNode.Identity), new(0, true, "Pieza «añadida» Ø5", Move(1, 2, 3)) { Shape = cube }], path);
            using var tree = K.ReadStepTree(path);
            Assert.Equal("Ensamble ñandú", tree.Nodes[0].PartName);
            Assert.Equal("Pieza «añadida» Ø5", tree.Nodes[1].PartName);
            Assert.Equal(-1, tree.Nodes[1].Color);
        }
        finally
        {
            Forget(path);
        }
    }

    [OcctFact]
    public void ArchivoQueNoEsStep_DaErrorDeLectura()
    {
        string path = Path.Combine(Path.GetTempPath(), $"unicomp-xstep-roto-{Guid.NewGuid():N}.step");
        File.WriteAllText(path, "esto no es un STEP");
        try
        {
            var e = Assert.Throws<KernelException>(() => K.ReadStepTree(path));
            Assert.StartsWith("No se pudo importar", e.Message, StringComparison.Ordinal);
        }
        finally
        {
            Forget(path);
        }
    }

    /// <summary>Cubo de 10 en 12 triángulos hacia fuera.</summary>
    private static (double[] Xyz, int[] Triangles) CubeMesh()
    {
        double[] xyz = [0, 0, 0, 10, 0, 0, 10, 10, 0, 0, 10, 0, 0, 0, 10, 10, 0, 10, 10, 10, 10, 0, 10, 10];
        int[] t = [0, 2, 1, 0, 3, 2, 4, 5, 6, 4, 6, 7, 0, 1, 5, 0, 5, 4, 1, 2, 6, 1, 6, 5, 2, 3, 7, 2, 7, 6, 3, 0, 4, 3, 4, 7];
        return (xyz, t);
    }

    [OcctFact]
    public void MallaCerrada_DaUnSolidoFacetadoValidoConSuVolumen()
    {
        var (xyz, t) = CubeMesh();
        using var solid = K.MeshShape(xyz, t, tessellated: false);
        Assert.Equal(1, K.Count(solid, SubshapeKind.Solid));
        Assert.Equal(12, K.Count(solid, SubshapeKind.Face));
        Assert.Equal(18, K.Count(solid, SubshapeKind.Edge));
        Assert.True(K.IsValid(solid));
        Assert.Equal(1000, K.MassProperties(solid).Volume, 6);
    }

    [OcctFact]
    public void MallaTeselada_SaleEnAp242YVuelve()
    {
        var (xyz, t) = CubeMesh();
        string path = Path.Combine(Path.GetTempPath(), $"unicomp-xstep-tess-{Guid.NewGuid():N}.step");
        using var face = K.MeshShape(xyz, t, tessellated: true);
        try
        {
            K.WriteStepTree([new(-1, true, "Malla", StepNode.Identity) { Shape = face, Color = 0x4080C0 }], path, StepSchema.Ap242);
            Assert.Contains("TESSELLATED", File.ReadAllText(path), StringComparison.Ordinal);
            using var tree = K.ReadStepTree(path);
            var node = Assert.Single(tree.Nodes);
            Assert.Equal("Malla", node.PartName);
            Assert.Equal(0x4080C0, node.Color);
            Assert.Equal(12, K.Mesh(node.Shape!).TriangleCount);
        }
        finally
        {
            Forget(path);
        }
    }

    [OcctFact]
    public void MallaConIndiceFueraDeRango_SeRechaza()
    {
        var (xyz, t) = CubeMesh();
        t[5] = 99;
        Assert.Equal(KernelStatus.InvalidArgument, Assert.Throws<KernelException>(() => K.MeshShape(xyz, t, false)).Status);
    }
}
