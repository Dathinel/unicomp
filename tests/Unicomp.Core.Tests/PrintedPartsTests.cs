// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Numerics;
using Unicomp.Core.Cad.Kernel;
using Unicomp.Core.Fabrication;
using Unicomp.Core.Mechanics;
using Unicomp.Core.Serialization;
using Unicomp.Core.Tests.Cad;
using GVec = Unicomp.Core.Geometry.Vector3;

namespace Unicomp.Core.Tests;

/// <summary>Prueba que necesita el proyecto de las monedas (UNICOMP_MONEDAS o su ruta de siempre); omitida si no está en este equipo.</summary>
public sealed class CoinsFactAttribute : FactAttribute
{
    public CoinsFactAttribute() => Skip = Directory.Exists(Coins.Root) ? null : $"No está el proyecto de las monedas en {Coins.Root}.";
}

internal static class Coins
{
    public static string Root => Environment.GetEnvironmentVariable("UNICOMP_MONEDAS") is { Length: > 0 } r ? r
        : @"D:\cosas uni\Micros\Micros teoria\github\Sensores-Teoria\proyecto-final";

    public static string Data(string name) => Path.Combine(AppContext.BaseDirectory, "Datos", "monedas", name);

    public static PartMesh Mesh(string name) => PartMesh.FromStl(File.ReadAllBytes(Data(name)));
}

/// <summary>Piezas importadas e impresas (rondas M2.1 a M2.4): STL y 3MF, mallas estancas, tandas en la cama, FDM y el nivel 1 de las monedas.</summary>
public class PrintedPartsTests(Xunit.Abstractions.ITestOutputHelper output)
{
    private static PartMesh Cube(float s = 10)
    {
        float[] v = [0, 0, 0, s, 0, 0, s, s, 0, 0, s, 0, 0, 0, s, s, 0, s, s, s, s, 0, s, s];
        uint[] t = [0, 2, 1, 0, 3, 2, 4, 5, 6, 4, 6, 7, 0, 1, 5, 0, 5, 4, 1, 2, 6, 1, 6, 5, 2, 3, 7, 2, 7, 6, 3, 0, 4, 3, 4, 7];
        return new PartMesh(v, t);
    }

    // ---------------- M2.2: STL binario y 3MF

    [Fact]
    public void Binary_stl_of_a_10_mm_cube_reads_back_closed_with_1000_mm3()
    {
        var cube = Cube();
        byte[] stl = cube.ToStl();
        Assert.Equal(84 + 50 * 12, stl.Length);
        Assert.Equal(12u, BitConverter.ToUInt32(stl, 80));
        var back = PartMesh.FromStl(stl);
        Assert.Equal(1000, back.Volume, 0.01);
        Assert.True(back.IsClosed);
        Assert.Equal(0, back.OpenEdges);
        Assert.Equal(8, back.VertexCount);
        // Normales hacia afuera: la escrita en el primer triángulo (cara de abajo, z = 0) apunta a −z.
        Assert.Equal(-1f, BitConverter.ToSingle(stl, 84 + 8));
    }

    [Fact]
    public void An_open_or_inverted_mesh_is_not_closed()
    {
        var cube = Cube();
        var open = new PartMesh(cube.Positions, cube.Triangles[..^3]);
        Assert.False(open.IsClosed);
        Assert.Equal(3, open.OpenEdges);
        // Un espejo invierte los triángulos para que sigan mirando afuera.
        Assert.True(cube.Transformed(Matrix4x4.CreateScale(1, 1, -1)).IsClosed);
        var flipped = new PartMesh(cube.Positions, [.. cube.Triangles.Chunk(3).SelectMany(t => new[] { t[0], t[2], t[1] })]);
        Assert.False(flipped.IsClosed);
        Assert.True(flipped.Volume < 0);
    }

    [Fact]
    public void ThreeMf_writes_the_core_model_and_reads_it_back_placed()
    {
        var cube = Cube();
        var guide = Coins.Mesh("mon_guia_m.stl");
        var move = Matrix4x4.CreateTranslation(100, 50, 0);
        var turn = new Matrix4x4(0, 1, 0, 0, -1, 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1) * Matrix4x4.CreateTranslation(30, 30, 0);
        using var ms = new MemoryStream();
        ThreeMf.Write(ms, [new ThreeMfObject("Cubo", cube, move, "PLA impreso"), new ThreeMfObject("Guía ñ", guide, turn, "PLA impreso")], "prueba");
        ms.Position = 0;
        using (var zip = new System.IO.Compression.ZipArchive(ms, System.IO.Compression.ZipArchiveMode.Read, true))
        {
            Assert.NotNull(zip.GetEntry("[Content_Types].xml"));
            Assert.NotNull(zip.GetEntry("_rels/.rels"));
            var doc = System.Xml.Linq.XDocument.Load(zip.GetEntry("3D/3dmodel.model")!.Open());
            var ns = (System.Xml.Linq.XNamespace)ThreeMf.CoreNamespace;
            Assert.Equal("millimeter", (string?)doc.Root!.Attribute("unit"));
            Assert.Single(doc.Root.Descendants(ns + "basematerials"));
            foreach (var obj in doc.Root.Descendants(ns + "object"))
            {
                int nv = obj.Descendants(ns + "vertex").Count();
                Assert.All(obj.Descendants(ns + "triangle"), t => Assert.All(new[] { "v1", "v2", "v3" }, k => Assert.InRange((int)t.Attribute(k)!, 0, nv - 1)));
            }
        }

        ms.Position = 0;
        var read = ThreeMf.Read(ms);
        Assert.Equal(["Cubo", "Guía ñ"], read.Select(o => o.Name));
        Assert.Equal(new Vector3(100, 50, 0), read[0].Mesh.Min);
        Assert.Equal(1000, read[0].Mesh.Volume, 0.01);
        Assert.Equal(guide.Volume, read[1].Mesh.Volume, guide.Volume * 1e-5);
        Assert.True(read[1].Mesh.IsClosed);
        Assert.Equal(guide.Size.X, read[1].Mesh.Size.Y, 0.001);
    }

    [Fact]
    public void Print_batches_fill_one_bed_before_opening_another()
    {
        var model = new MechanicsModel();
        var big = Cube(100);
        for (int i = 0; i < 6; i++) MechanicsImport.Add(model, new ImportedObject($"Bloque {i}", big, false), "Prueba");
        var batches = PrintBatches.Build(model);
        // 240 útiles: 2 × 2 bloques de 102 mm con 6 de separación por cama.
        Assert.Equal([4, 2], batches.Select(b => b.Items.Count));
        Assert.Equal(["prueba-1", "prueba-2"], batches.Select(b => b.Name));
        Assert.Equal("almacen-de-monedas-pinon", PrintBatches.Slug("Almacén de monedas: piñón"));
        foreach (var b in batches)
            foreach (var it in b.Items)
            {
                var placed = it.Mesh.Transformed(b.Transform(it, model.Printer));
                Assert.InRange(placed.Min.X, 10 - 1e-3, 250);
                Assert.InRange(placed.Max.Y, 10, 250 + 1e-3);
                Assert.Equal(0, placed.Min.Z, 1e-4);
            }
    }

    [Fact]
    public void A_part_that_does_not_fit_the_bed_blocks_the_export()
    {
        var model = new MechanicsModel();
        var part = MechanicsImport.Add(model, new ImportedObject("Viga", Cube(10).Transformed(Matrix4x4.CreateScale(30, 1, 1)), false));
        var checks = new StrengthChecks(model, MechanicsLibraryTests.Materials(), MechanicsLibraryTests.Commercials()).Run();
        Assert.Contains(checks, c => c.Id == $"cama:{part.Id}" && c.Blocks);
        // De pie (construyendo a lo largo de x) cabe en una impresora de 320 de alto.
        model.Printer = model.Printer with { MaxHeight = 320 };
        model.Parts[0] = part with { Print = part.Print! with { BuildDirection = new GVec(1, 0, 0) } };
        Assert.DoesNotContain(new StrengthChecks(model, MechanicsLibraryTests.Materials(), MechanicsLibraryTests.Commercials()).Run(), c => c.Blocks);
    }

    // ---------------- M2.1: importar al .unicomp

    [Fact]
    public void An_imported_part_travels_inside_the_unicomp_and_survives_undo()
    {
        var views = new Sync.CircuitViews(TestCatalog.Create(), new Assembly());
        MechPart? part = null;
        views.EditMechanics("importar", m => part = MechanicsImport.Add(m, MechanicsImport.Checked("Guía", Coins.Mesh("mon_guia_m.stl")), "Monedas"));
        Assert.Equal("mecanica/I1.stl", part!.MeshFile);
        views.EditMechanics("mover", m => m.Parts[0] = m.Parts[0] with { Pose = new Pose(new GVec(5, 0, 0)) });
        views.Undo();
        var mesh = views.Assembly.Mechanics.MeshOf(views.Assembly.Mechanics.Parts[0]);
        Assert.NotNull(mesh);
        using var file = new MemoryStream();
        UnicompFile.Save(file, views.Assembly, null);
        file.Position = 0;
        var back = UnicompFile.Load(file);
        var again = back.Mechanics.MeshOf(back.Mechanics.Parts[0])!;
        Assert.Equal(mesh.TriangleCount, again.TriangleCount);
        Assert.Equal(mesh.Volume, again.Volume, 1e-3);
        Assert.True(again.IsClosed);
        // Un import deshecho no viaja en el archivo.
        views.Undo();
        using var empty = new MemoryStream();
        UnicompFile.Save(empty, views.Assembly, null);
        empty.Position = 0;
        using var zip = new System.IO.Compression.ZipArchive(empty);
        Assert.DoesNotContain(zip.Entries, e => e.FullName.StartsWith("mecanica/", StringComparison.Ordinal));
    }

    [Fact]
    public void A_missing_or_open_mesh_blocks_fabrication()
    {
        var a = new Assembly();
        var part = MechanicsImport.Add(a.Mechanics, new ImportedObject("Rota", new PartMesh(Cube().Positions, Cube().Triangles[..^3]), false));
        var export = new FabricationExport(a.Mechanics, MechanicsLibraryTests.Materials(), MechanicsLibraryTests.Commercials());
        Assert.Contains(export.Blockers(), r => r.Contains("no es estanca", StringComparison.Ordinal));
        a.Mechanics.Meshes.Clear();
        Assert.Contains(export.Blockers(), r => r.Contains("falta su malla", StringComparison.Ordinal));
        Assert.Throws<FabricationBlockedException>(() => export.Write(Path.Combine(Path.GetTempPath(), "unicomp-no-debe-existir")));
        Assert.Equal("I1", part.Id);
    }

    /// <summary>M2.1: todas las mallas de la maqueta (_cache) y del carro (chasis_impreso) cargan estancas.</summary>
    [CoinsFact]
    public void Every_mesh_of_the_coin_project_loads_watertight()
    {
        var files = new[] { "maqueta_impresa/_cache/ens", "maqueta_impresa/_cache/cama", "maqueta_impresa/_cache/barr", "chasis_impreso/salida/stl_sin_membrana", "chasis_impreso/salida/stl_sin_membrana/_ensamble" }
            .SelectMany(d => Directory.GetFiles(Path.Combine(Coins.Root, d), "*.stl")).ToList();
        Assert.True(files.Count >= 400, $"solo {files.Count} STL");
        var bad = new List<string>();
        var repaired = new List<string>();
        foreach (var f in files)
        {
            var obj = MechanicsImport.Read(f).Single();
            if (obj.Repaired) repaired.Add(Path.GetFileName(f));
            if (!obj.Mesh.IsClosed) bad.Add($"{Path.GetFileName(f)}: {obj.Mesh.OpenEdges} aristas abiertas");
        }

        output.WriteLine($"{files.Count} STL; {repaired.Count} reparados por Manifold: {string.Join(", ", repaired)}");
        Assert.True(bad.Count == 0, string.Join("; ", bad));
        // Los «0 abiertos» salen de los STL tal cual salvo estos seis, que llegan con aristas sin pareja y cierra Manifold al importar.
        Assert.Equal(["_comprados_can.stl", "_comprados_vas.stl", "can_balancin.stl", "mon_aleta.stl", "tap_emp_paleta.stl", "tap_pre_plato.stl"], repaired.Order(StringComparer.Ordinal));
    }

    [CoinsFact]
    public void The_coin_3mf_batches_import_one_part_per_object()
    {
        var path = Path.Combine(Coins.Root, "chasis_impreso", "salida", "3mf_sin_membrana", "tanda5_remaches_pasadores.3mf");
        var objects = MechanicsImport.Read(path);
        Assert.Equal(4 + 1 + 4 + 8 + 8 + 2 + 4, objects.Count);
        Assert.All(objects, o => Assert.True(o.Mesh.IsClosed, o.Name));
        Assert.Contains(objects, o => o.Name.StartsWith("remache_37", StringComparison.Ordinal));
        Assert.All(objects, o => Assert.InRange(o.Mesh.Min.X, 0, 260));
    }

    [ManifoldFact]
    public void Manifold_and_the_own_check_agree_on_the_coin_meshes()
    {
        foreach (var name in new[] { "mon_guia_m.stl", "mon_platina_e1.stl", "t_P1-P2_2.stl", "mon_rod_mot_m.stl" })
        {
            var mesh = Coins.Mesh(name);
            using var solid = MeshSolid.FromTriangles(mesh.Positions, mesh.Triangles);
            Assert.Equal(MeshStatus.Ok, solid.Status);
            Assert.True(mesh.IsClosed, name);
            Assert.Equal(solid.Volume, mesh.Volume, mesh.Volume * 1e-5);
        }

        // Una malla rota: la propia comprobación la rechaza y Manifold no la toma por sólido (no la «repara» inventando una tapa).
        var cube = Cube();
        var open = new PartMesh(cube.Positions, cube.Triangles[..^3]);
        using (var solid = MeshSolid.FromTriangles(open.Positions, open.Triangles))
            Assert.NotEqual(MeshStatus.Ok, solid.Status);
        var broken = MechanicsImport.Checked("rota", open);
        Assert.False(broken.Repaired);
        Assert.False(broken.Mesh.IsClosed);
        Assert.Same(open, broken.Mesh);
    }

    // ---------------- M2.3: FDM

    /// <summary>El tubo 16 × 16 de pared 1,6 con hueco octogonal: A = 110,2 mm² e I = 3758 mm⁴ (esfuerzos.py), cortando su malla y con la fórmula.</summary>
    [Fact]
    public void The_16x16_tube_gives_the_area_and_inertia_of_esfuerzos_py()
    {
        var cut = MeshSection.Cut(Coins.Mesh("t_P1-P2_2.stl"), 0, 200);
        Assert.Equal(110.16, cut.A, 0.01);
        Assert.Equal(3758.25, cut.Iu, 0.05);
        Assert.Equal(3758.25, cut.Iv, 0.05);
        Assert.Equal(8, cut.Cu, 1e-6);
        Assert.Equal(-40.5, cut.U0, 1e-6);
        Assert.Equal(400, cut.V0, 1e-6);
        // Con 4 perímetros de 0,42 la pared de 1,6 es toda cáscara: el relleno no cambia nada.
        var printed = cut.Printed(new PrintSettings(new GVec(0, 0, 1), 15, 4, 0.2));
        Assert.Equal(cut.A, printed.A, 1e-9);
        Assert.Equal(cut.Iu, printed.Iu, 1e-9);
        // La fórmula de esfuerzos.py (comun.scad, chaflan_hueco).
        double h = 16.0 / 2 - 1.6, a = 16 * 16 - (2 * h * 2 * h - 4 * 9.0 / 2), i = (Math.Pow(16, 4) - Math.Pow(2 * h, 4)) / 12 + 4 * (81.0 / 36 + 9.0 / 2 * Math.Pow(h - 1, 2));
        Assert.Equal(a, cut.A, 0.01);
        Assert.Equal(i, cut.Iu, 0.05);
    }

    [Fact]
    public void A_thick_printed_section_counts_the_shell_whole_and_the_core_by_its_infill()
    {
        var block = Cube(20);
        var cut = MeshSection.Cut(block, 2, 5);
        Assert.Equal(400, cut.A, 1e-6);
        Assert.Equal(80, cut.Perimeter, 1e-6);
        var p = cut.Printed(new PrintSettings(new GVec(0, 0, 1), 20, 4, 0.2));
        double shell = 80 * 4 * 0.42, core = 400 - shell;
        Assert.Equal(shell + 0.2 * core, p.A, 1e-9);
        Assert.Equal(cut.Iu * (1 - 0.8 * (core / 400) * (core / 400)), p.Iu, 1e-6);
    }

    [Fact]
    public void Fdm_allowables_follow_the_interlayer_strength()
    {
        var lib = MechanicsLibraryTests.Materials();
        var pla = lib.Find("pla-fdm")!;
        Assert.Equal(10, Fdm.Allowable(pla, LoadDuration.ShortTerm), 9);
        Assert.Equal(5, Fdm.Allowable(pla, LoadDuration.Sustained), 9);
        Assert.Equal(3, Fdm.Allowable(pla, LoadDuration.Sustained, claw: true), 9);
        Assert.Equal(10, Fdm.Allowable(lib.Find("petg-fdm")!, LoadDuration.ShortTerm), 9);
        Assert.Equal(33.9 * 30 / 50 / 3, Fdm.Allowable(lib.Find("abs-fdm")!, LoadDuration.ShortTerm), 9);
        Assert.Equal(45, Fdm.MaxLoadedTemperature(pla));
        Assert.True(Fdm.MaxLoadedTemperature(lib.Find("petg-fdm")!) > 45);
    }

    [Fact]
    public void The_print_estimate_is_the_one_of_exportar_py()
    {
        // Cubo de 10: V 1000, A 600, alto 10; 4 perímetros, capa 0,2, 20 %: cáscara = min(1000, 600·4·0,42·0,5 + 600·0,5·4·0,2·0,5) = 624.
        var e = Fdm.Estimate(Cube(), new PrintSettings(new GVec(0, 0, 1), 20, 4, 0.2), 1240, new PrinterSettings());
        double v = 624 + 0.2 * 376;
        Assert.Equal(v / 1000 * 1.24, e.Grams, 9);
        Assert.Equal((v / 10 + 10 / 0.2 * 2.5) / 60, e.Minutes, 9);
        Assert.Equal(1.24, e.SolidGrams, 9);
    }

    [Fact]
    public void On_bed_turns_the_build_direction_up_and_sits_on_z_0()
    {
        var bar = Cube(10).Transformed(Matrix4x4.CreateScale(1, 5, 1));
        var bed = Fdm.OnBed(bar, new PrintSettings(new GVec(0, 1, 0)));
        Assert.Equal(50, bed.Size.Z, 1e-4);
        Assert.Equal(0, bed.Min.Z, 1e-4);
        Assert.Equal(0, (bed.Min.X + bed.Max.X) / 2, 1e-4);
        Assert.Equal(bar.Volume, bed.Volume, 1e-3);
    }

    // ---------------- M2.4: las cinco filas de informes/esfuerzos.md

    /// <summary>Viga continua de libro: dos tramos iguales con carga repartida dan 3wL/8 en las puntas y 5wL/4 en el centro.</summary>
    [Fact]
    public void Continuous_beam_matches_the_three_moment_book_case()
    {
        double w = 2, l = 500, ei = 3500 * 3758.25;
        var r = ContinuousBeam.Solve(2 * l, [0, l, 2 * l], [], w, ei);
        var (end, center) = Formulas.TwoSpanUniformReactions(w, l);
        Assert.Equal(end, r.Reactions[0], 1e-6);
        Assert.Equal(center, r.Reactions[1], 1e-6);
        Assert.Equal(w * l * l / 8, r.Spans[0].MaxMoment, 1e-3);
        // Con solo dos apoyos es la apoyada de siempre: flecha 5wL⁴/384EI.
        var s = ContinuousBeam.Solve(l, [0, l], [], w, ei);
        Assert.Equal(Formulas.SimpleUniform(w, l, 3500, 3758.25).Deflection, s.Spans[0].MaxDeflection, 1e-6);
        // Voladizo: un apoyo en la punta izquierda y otro a 100 mm; la carga de 10 N en la punta libre.
        var c = ContinuousBeam.Solve(300, [0, 100], [(300, 10)], 0, ei);
        Assert.Equal(-20, c.Reactions[0], 1e-6);
        Assert.Equal(30, c.Reactions[1], 1e-6);
        Assert.Equal(2000, c.Spans[1].MaxMoment, 1e-6);
    }

    internal static readonly (double X, double Grams)[] PorticoLoads = PorticoCargas();

    private static (double, double)[] PorticoCargas()
    {
        double alm = 183 + 95 + 25 * (4.8 + 8.0 + 7.1 + 7.4 + 10.0 + 6.0), riel = 530.0 * (-32 + 170) / (39 + 170);
        return [(78.2, alm * (174 - 103.5) / (174 - 78.2)), (174.0, alm * (103.5 - 78.2) / (174 - 78.2)), (200.0, 184), (258.0, 177), (41.5, 12), (20.0, riel / 2), (58.0, riel / 2)];
    }

    private static MechanicsModel Portico()
    {
        var m = new MechanicsModel();
        var tube = MechanicsImport.Add(m, new ImportedObject("Tubo P1-P2", Coins.Mesh("t_P1-P2_2.stl"), false), "Estructura", print: new PrintSettings(new GVec(0, 0, 1), 15, 4, 0.2));
        int i = 0;
        foreach (var (x, g) in PorticoLoads)
            m.Loads.Add(new MechLoad($"L{++i}", LoadKind.Mass, g / 1000, LoadDuration.Sustained) { Point = new GVec((float)x, 0, 0) });
        m.Checks.Add(new StressCheck("V", CheckModel.ContinuousBeam, "Viga del pórtico P1-P2")
        {
            PartId = tube.Id,
            Loads = [.. m.Loads.Select(l => l.Id)],
            Params = new Dictionary<string, Expr> { ["x0"] = -50, ["x1"] = 315, ["s1"] = -50, ["s2"] = 226, ["s3"] = 315, ["sectionAxis"] = Expr.Parse("x"), ["sectionAt"] = 200, ["bend"] = Expr.Parse("z") },
        });
        m.Checks.Add(new StressCheck("C", CheckModel.Euler, "Columna F4-P1") { PartId = tube.Id, From = "V", Params = new Dictionary<string, Expr> { ["support"] = 1, ["k"] = 1, ["length"] = 400, ["sectionAxis"] = Expr.Parse("x"), ["sectionAt"] = 200 } });
        m.Checks.Add(new StressCheck("C2", CheckModel.Euler, "Columna F5-P2") { PartId = tube.Id, From = "V", Params = new Dictionary<string, Expr> { ["support"] = 3, ["k"] = 1, ["length"] = 400, ["sectionAxis"] = Expr.Parse("x"), ["sectionAt"] = 200 } });
        return m;
    }

    private static void Near(double expected, double actual, double rel = 0.02) =>
        Assert.True(Math.Abs(actual - expected) <= rel * Math.Abs(expected), $"{actual} en vez de {expected} (±{rel:P0})");

    /// <summary>Fila 1 (viga P1–puntal 1,43 MPa, flecha 0,29) y fila 2 (columna F4–P1, Pcr 811 N) con la reacción de la viga.</summary>
    [Fact]
    public void Portico_beam_and_column_reproduce_esfuerzos_md()
    {
        var results = new StrengthChecks(Portico(), MechanicsLibraryTests.Materials(), MechanicsLibraryTests.Commercials()).Run();
        var beam = results.Single(r => r.Id == "V");
        Near(1.4291618569850884, beam.Stress);
        Assert.Contains("flecha 0,29 mm", beam.Why, StringComparison.Ordinal);
        Assert.Contains("tramo 2 (89 mm): σ 1,34 MPa", beam.Why, StringComparison.Ordinal);
        Assert.Contains("reacciones 6,4", beam.Why, StringComparison.Ordinal);
        Assert.False(beam.Blocks);
        var column = results.Single(r => r.Id == "C");
        Near(6.4064012652931845, column.Stress);
        Near(811.3974002732359, column.Allowable * column.Target);
        Assert.Contains("a tracción", results.Single(r => r.Id == "C2").Why, StringComparison.Ordinal);
    }

    /// <summary>Fila 3: remaches del colgante b_m del retorno B (4,04 MPa), por el grupo excéntrico con la banda a T = 20 N.</summary>
    [Fact]
    public void Hanger_rivets_of_return_b_reproduce_esfuerzos_md()
    {
        var r = Formulas.BeltResultants([(-110, 439), (90, 439), (11, 344), (-113, 344)], 1);
        Near(0.85, Math.Sqrt(r[2].X * r[2].X + r[2].Y * r[2].Y), 0.01);
        double fx = r[2].X * 20 * 50 / 81, fy = r[2].Y * 20 * 50 / 81;
        var m = new MechanicsModel();
        m.Parts.Add(new MechPart("R", "Remaches del colgante", PartKind.Commercial) { MaterialId = "pla-fdm", Process = Process.Fdm });
        m.Loads.Add(new MechLoad("B", LoadKind.Force, Math.Sqrt(fx * fx + fy * fy), LoadDuration.Sustained) { Point = new GVec(11, 344, 0), Direction = new GVec((float)fx, (float)fy, 0) });
        m.Checks.Add(new StressCheck("K", CheckModel.PrintedRivet, "Colgante b_m")
        {
            PartId = "R",
            Loads = ["B"],
            Params = new Dictionary<string, Expr> { ["uAxis"] = Expr.Parse("x"), ["vAxis"] = Expr.Parse("y"), ["u1"] = 14, ["v1"] = 414, ["u2"] = 26, ["v2"] = 426 },
        });
        var k = new StrengthChecks(m, MechanicsLibraryTests.Materials(), MechanicsLibraryTests.Commercials()).Run().Single(c => c.Id == "K");
        Near(4.0379310744059, k.Stress);
        Assert.Equal(5, k.Allowable, 9);
        Assert.Equal(7.418361744012898, Formulas.RivetShearArea(), 9);
    }

    /// <summary>Fila 4: bajada del retorno A (2,07 MPa), cortando la malla de mon_rod_mot_m en z 425,5 con la raíz en z 426.</summary>
    [Fact]
    public void Return_a_drop_section_reproduces_esfuerzos_md()
    {
        var r = Formulas.BeltResultants([(-110, 439), (90, 439), (11, 344), (-113, 344)], 20);
        var (ax, az) = (r[3].X / 2, r[3].Y / 2);
        var m = new MechanicsModel();
        // El marco de las monedas es z arriba; el de Unicomp, y arriba: (x, y, z) → (x, z, −y).
        var part = MechanicsImport.Add(m, new ImportedObject("Bloque del motriz", Coins.Mesh("mon_rod_mot_m.stl"), false), pose: new Pose(default, -MathF.Sqrt(0.5f), 0, 0, MathF.Sqrt(0.5f)));
        m.Loads.Add(new MechLoad("A", LoadKind.Force, Math.Sqrt(ax * ax + az * az), LoadDuration.Sustained) { Point = new GVec(-113, 344, 53), Direction = new GVec((float)ax, (float)az, 0) });
        m.Checks.Add(new StressCheck("S", CheckModel.MeshSection, "Bajada del retorno A")
        {
            PartId = part.Id,
            Loads = ["A"],
            Params = new Dictionary<string, Expr> { ["axis"] = Expr.Parse("y"), ["at"] = 425.5, ["root"] = 426, ["solid"] = 1 },
        });
        var s = new StrengthChecks(m, MechanicsLibraryTests.Materials(), MechanicsLibraryTests.Commercials()).Run().Single(c => c.Id == "S");
        Near(2.0695516794510835, s.Stress);
        // Con su sección impresa (4 perímetros y 20 % de relleno en un bloque de 18 × 9) trabaja más.
        m.Checks[0] = m.Checks[0] with { Params = new Dictionary<string, Expr>(m.Checks[0].Params) { ["solid"] = 0 } };
        Assert.True(new StrengthChecks(m, MechanicsLibraryTests.Materials(), MechanicsLibraryTests.Commercials()).Run().Single(c => c.Id == "S").Stress > s.Stress * 1.05);
        Assert.Contains("A = 162 mm²", s.Why, StringComparison.Ordinal);
    }

    /// <summary>Fila 5: rosca del M3 de empuje del tensor de monedas (0,57 MPa), con el 608 en su posición de trabajo.</summary>
    [Fact]
    public void Tensioner_screw_thread_reproduces_esfuerzos_md()
    {
        var r = Formulas.BeltResultants([(-110, 439), (90, 439), (11, 344), (-113, 344)], 20);
        double fx = Math.Abs(r[1].X) / 2, a = 21.4 * Math.PI / 180, b = 12 * Math.PI / 180, n = fx / Math.Cos(a);
        var m = new MechanicsModel();
        m.Parts.Add(new MechPart("T", "Bloque del tensor", PartKind.Commercial) { MaterialId = "pla-fdm", Process = Process.Fdm });
        m.Loads.Add(new MechLoad("E", LoadKind.Force, n, LoadDuration.Sustained) { Direction = new GVec((float)Math.Cos(a), (float)-Math.Sin(a), 0) });
        m.Checks.Add(new StressCheck("M3", CheckModel.PlasticThread, "Rosca del M3 de empuje")
        {
            PartId = "T",
            Loads = ["E"],
            Params = new Dictionary<string, Expr> { ["d"] = 3, ["engagement"] = 8.6, ["ax"] = Math.Sin(b), ["ay"] = -Math.Cos(b), ["az"] = 0 },
        });
        var t = new StrengthChecks(m, MechanicsLibraryTests.Materials(), MechanicsLibraryTests.Commercials()).Run().Single(c => c.Id == "M3");
        Near(0.5697622365823186, t.Stress);
        Assert.Contains("9,7 N axial y 14,7 N lateral", t.Why, StringComparison.Ordinal);
    }

    /// <summary>Calor (esfuerzos.py §7): el NEMA 17 a 1,5 W y 7 °C/W queda en 36 °C; el panel sin resistencia (4 W, 10 °C/W) pasa los 45 del PLA.</summary>
    [Fact]
    public void Heat_against_the_loaded_plastic_limit()
    {
        var m = new MechanicsModel();
        m.Parts.Add(new MechPart("J", "Jaula del NEMA", PartKind.Commercial) { MaterialId = "pla-fdm", Process = Process.Fdm });
        m.Loads.Add(new MechLoad("N", LoadKind.Heat, 1.5) { ThermalResistance = 7 });
        m.Loads.Add(new MechLoad("P", LoadKind.Heat, 4) { ThermalResistance = 10 });
        m.Checks.Add(new StressCheck("H1", CheckModel.Heat, "NEMA 17") { PartId = "J", Loads = ["N"] });
        m.Checks.Add(new StressCheck("H2", CheckModel.Heat, "Panel de luz sin resistencia") { PartId = "J", Loads = ["P"] });
        var r = new StrengthChecks(m, MechanicsLibraryTests.Materials(), MechanicsLibraryTests.Commercials()).Run();
        Assert.Equal(35.5, r.Single(c => c.Id == "H1").Stress, 9);
        Assert.False(r.Single(c => c.Id == "H1").Blocks);
        Assert.True(r.Single(c => c.Id == "H2").Blocks);
        m.Parts[0] = m.Parts[0] with { MaterialId = "petg-fdm" };
        Assert.True(new StrengthChecks(m, MechanicsLibraryTests.Materials(), MechanicsLibraryTests.Commercials()).Run().Single(c => c.Id == "H2").Blocks);
    }
}
