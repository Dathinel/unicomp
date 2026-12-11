// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.IO.Compression;
using System.Numerics;
using System.Text;
using Unicomp.Core.Fabrication;
using Unicomp.Core.Mechanics;
using Unicomp.Core.Serialization;
using GVec = Unicomp.Core.Geometry.Vector3;

namespace Unicomp.Core.Tests;

/// <summary>Lo que la revisión de M2 encontró: mallas fuera del historial, 3MF de laminadores y espejados, calor sin verificar, cambio de plástico, uniones huérfanas y vigas.</summary>
public class PrintedPartsReviewTests
{
    private static PartMesh Cube(float s = 10)
    {
        float[] v = [0, 0, 0, s, 0, 0, s, s, 0, 0, s, 0, 0, 0, s, s, 0, s, s, s, s, 0, s, s];
        uint[] t = [0, 2, 1, 0, 3, 2, 4, 5, 6, 4, 6, 7, 0, 1, 5, 0, 5, 4, 1, 2, 6, 1, 6, 5, 2, 3, 7, 2, 7, 6, 3, 0, 4, 3, 4, 7];
        return new PartMesh(v, t);
    }

    private static List<CheckResult> Run(MechanicsModel m) => new StrengthChecks(m, MechanicsLibraryTests.Materials(), MechanicsLibraryTests.Commercials()).Run();

    [Fact]
    public void Import_undo_import_undo_redo_keeps_the_second_mesh()
    {
        var views = new Sync.CircuitViews(TestCatalog.Create(), new Assembly());
        views.EditMechanics("importar A", m => MechanicsImport.Add(m, new ImportedObject("A", Cube(10), false)));
        views.Undo();
        MechPart? b = null;
        views.EditMechanics("importar B", m => b = MechanicsImport.Add(m, new ImportedObject("B", Cube(20), false)));
        Assert.NotEqual("mecanica/I1.stl", b!.MeshFile);
        views.Undo();
        views.Redo();
        var m = views.Assembly.Mechanics;
        Assert.Equal(8000, m.MeshOf(m.Parts.Single())!.Volume, 1e-3);
        // Y el primero, rehecho a mano en otra rama, sigue con la suya.
        views.Undo();
        views.EditMechanics("importar A otra vez", mm => MechanicsImport.Add(mm, new ImportedObject("A", Cube(10), false)));
        Assert.Equal(1000, views.Assembly.Mechanics.MeshOf(views.Assembly.Mechanics.Parts.Single())!.Volume, 1e-3);
    }

    [Fact]
    public void A_mirrored_3mf_item_reads_closed_with_positive_volume()
    {
        using var ms = new MemoryStream();
        ThreeMf.Write(ms, [new ThreeMfObject("Espejo", Cube(), Matrix4x4.CreateScale(-1, 1, 1) * Matrix4x4.CreateTranslation(50, 0, 0))]);
        ms.Position = 0;
        var read = ThreeMf.Read(ms).Single();
        Assert.Equal(1000, read.Mesh.Volume, 1e-3);
        Assert.True(read.Mesh.IsClosed);
        Assert.Equal(new Vector3(40, 0, 0), read.Mesh.Min);
    }

    /// <summary>Como guardan Bambu Studio, Orca y Creality Print: el objeto del build hecho de componentes en 3D/Objects/*.model (p:path), uno espejado.</summary>
    [Fact]
    public void A_slicer_3mf_with_objects_in_other_files_reads_back()
    {
        const string core = ThreeMf.CoreNamespace, prod = "http://schemas.microsoft.com/3dmanufacturing/production/2015/06";
        var cube = Cube();
        var mesh = new StringBuilder("<mesh><vertices>");
        for (int i = 0; i < cube.VertexCount; i++)
            mesh.Append(System.Globalization.CultureInfo.InvariantCulture, $"<vertex x=\"{cube.Vertex(i).X}\" y=\"{cube.Vertex(i).Y}\" z=\"{cube.Vertex(i).Z}\"/>");
        mesh.Append("</vertices><triangles>");
        for (int t = 0; t < cube.Triangles.Length; t += 3)
            mesh.Append(System.Globalization.CultureInfo.InvariantCulture, $"<triangle v1=\"{cube.Triangles[t]}\" v2=\"{cube.Triangles[t + 1]}\" v3=\"{cube.Triangles[t + 2]}\"/>");
        mesh.Append("</triangles></mesh>");
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
        {
            void Entry(string path, string text)
            {
                using var w = new StreamWriter(zip.CreateEntry(path).Open(), new UTF8Encoding(false));
                w.Write(text);
            }

            Entry("[Content_Types].xml", "<?xml version=\"1.0\"?><Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"/>");
            Entry("3D/3dmodel.model", $"<?xml version=\"1.0\" encoding=\"UTF-8\"?><model unit=\"millimeter\" xml:lang=\"en-US\" xmlns=\"{core}\" xmlns:p=\"{prod}\" requiredextensions=\"p\">"
                + "<metadata name=\"Application\">BambuStudio-01.10</metadata><resources>"
                + "<object id=\"2\" p:UUID=\"00000001-61cb-4c03-9d28-80fed5dfa1dc\" type=\"model\" name=\"Soporte\"><components>"
                + "<component p:path=\"/3D/Objects/object_1.model\" objectid=\"1\" transform=\"1 0 0 0 1 0 0 0 1 0 0 0\"/>"
                + "<component p:path=\"/3D/Objects/object_1.model\" objectid=\"1\" transform=\"-1 0 0 0 1 0 0 0 1 -5 0 0\"/>"
                + "</components></object></resources><build><item objectid=\"2\" transform=\"1 0 0 0 1 0 0 0 1 128 128 0\" printable=\"1\"/></build></model>");
            Entry("3D/Objects/object_1.model", $"<?xml version=\"1.0\" encoding=\"UTF-8\"?><model unit=\"millimeter\" xmlns=\"{core}\"><resources>"
                + $"<object id=\"1\" type=\"model\">{mesh}</object></resources><build/></model>");
        }

        ms.Position = 0;
        var read = ThreeMf.Read(ms).Single();
        Assert.Equal("Soporte", read.Name);
        Assert.Equal(2000, read.Mesh.Volume, 1e-3);
        Assert.True(read.Mesh.IsClosed);
        Assert.Equal(new Vector3(113, 128, 0), read.Mesh.Min);
    }

    [Fact]
    public void Heat_on_petg_or_abs_below_their_limit_is_amber_because_the_limit_is_not_verified()
    {
        var m = new MechanicsModel();
        m.Parts.Add(new MechPart("J", "Jaula", PartKind.Commercial) { MaterialId = "petg-fdm", Process = Process.Fdm });
        m.Loads.Add(new MechLoad("N", LoadKind.Heat, 1.5) { ThermalResistance = 7 });
        m.Checks.Add(new StressCheck("H", CheckModel.Heat, "NEMA 17") { PartId = "J", Loads = ["N"] });
        var petg = Run(m).Single(c => c.Id == "H");
        Assert.Equal(CheckStatus.Warning, petg.Status);
        Assert.Contains("sin verificar", petg.Why, StringComparison.Ordinal);
        m.Parts[0] = m.Parts[0] with { MaterialId = "abs-fdm" };
        Assert.Equal(CheckStatus.Warning, Run(m).Single(c => c.Id == "H").Status);
    }

    [Fact]
    public void Changing_a_plastic_reaches_imported_and_commercial_printed_parts()
    {
        var m = new MechanicsModel();
        var imported = MechanicsImport.Add(m, new ImportedObject("Guía", Cube(), false));
        m.Parts.Add(new MechPart("C1", "Cuna_carro", PartKind.Commercial) { MaterialId = "pla-fdm", Process = Process.Fdm, DefinitionId = "Cuna_carro" });
        m.Parts.Add(new MechPart("C2", "Tapa en PETG", PartKind.Commercial) { MaterialId = "petg-fdm", Process = Process.Fdm });
        Assert.Equal(2, new PartChange("C1", "abs-fdm").Apply(m, ChangeScope.SameMaterial));
        Assert.Equal(["abs-fdm", "abs-fdm", "petg-fdm"], m.Parts.Select(p => p.MaterialId));
        Assert.Equal(imported.Id, m.Parts[0].Id);
    }

    [Fact]
    public void A_joint_to_a_missing_part_is_red_and_the_rest_still_runs()
    {
        var m = new MechanicsModel();
        m.Parts.Add(new MechPart("B", "623", PartKind.Commercial) { DefinitionId = "623-2Z" });
        m.Joints.Add(new MechJoint("J1", JointKind.Bearing, ["B", "NoEsta"]));
        m.Joints.Add(new MechJoint("J2", JointKind.Slot, ["NoEsta", "B"]));
        m.Loads.Add(new MechLoad("N", LoadKind.Heat, 1.5) { ThermalResistance = 7 });
        m.Parts.Add(new MechPart("J", "Jaula", PartKind.Commercial) { MaterialId = "pla-fdm", Process = Process.Fdm });
        m.Checks.Add(new StressCheck("H", CheckModel.Heat, "NEMA 17") { PartId = "J", Loads = ["N"] });
        var r = Run(m);
        Assert.Contains(r, c => c.Id == "asiento:J1" && c.Blocks && c.Why.Contains("NoEsta", StringComparison.Ordinal));
        Assert.Contains(r, c => c.Id == "encaje:J2" && c.Blocks);
        Assert.Contains(r, c => c.Id == "H" && !c.Blocks);
    }

    [Fact]
    public void Without_a_seat_only_the_shaft_is_checked_and_it_says_so()
    {
        var m = new MechanicsModel();
        m.Parts.Add(new MechPart("B", "625", PartKind.Commercial) { DefinitionId = "625-2Z" });
        m.Parts.Add(new MechPart("H", "Alojamiento", PartKind.Commercial) { MaterialId = "pla-fdm", Process = Process.Fdm });
        m.Joints.Add(new MechJoint("J", JointKind.Bearing, ["B", "H"]) { Params = new Dictionary<string, Expr> { ["shaft"] = 5 } });
        var seat = Run(m).Single(c => c.Id == "asiento:J");
        Assert.False(seat.Blocks);
        Assert.Contains("solo el eje", seat.Why, StringComparison.Ordinal);
    }

    [Fact]
    public void A_beam_load_or_support_outside_the_beam_is_red_with_its_name()
    {
        var m = new MechanicsModel();
        m.Parts.Add(new MechPart("T", "Tubo", PartKind.Stock) { MaterialId = "pla-fdm", Process = Process.Fdm, Section = new StockSection(SectionShape.Rod, 10), Length = 300 });
        m.Loads.Add(new MechLoad("Lejos", LoadKind.Force, 10) { Point = new GVec(400, 0, 0) });
        m.Checks.Add(new StressCheck("V", CheckModel.ContinuousBeam, "Viga")
        {
            PartId = "T", Loads = ["Lejos"], Params = new Dictionary<string, Expr> { ["x0"] = 0, ["x1"] = 300, ["s1"] = 0, ["s2"] = 300 },
        });
        var beam = Run(m).Single(c => c.Id == "V");
        Assert.True(beam.Blocks);
        Assert.Contains("«Lejos»", beam.Why, StringComparison.Ordinal);
        m.Loads[0] = m.Loads[0] with { Point = new GVec(150, 0, 0) };
        m.Checks[0] = m.Checks[0] with { Params = new Dictionary<string, Expr>(m.Checks[0].Params) { ["s2"] = 350 } };
        Assert.Contains("s2", Run(m).Single(c => c.Id == "V").Why, StringComparison.Ordinal);
        Assert.Throws<ArgumentOutOfRangeException>(() => ContinuousBeam.Solve(100, [0, 100], [(120, 5)], 0, 1e6));
    }

    [Fact]
    public void A_column_with_zero_force_and_no_reaction_is_missing_data_not_green()
    {
        var m = new MechanicsModel();
        m.Parts.Add(new MechPart("T", "Puntal", PartKind.Stock) { MaterialId = "pla-fdm", Process = Process.Fdm, Section = new StockSection(SectionShape.Rod, 10), Length = 300 });
        m.Checks.Add(new StressCheck("P", CheckModel.Euler, "Puntal") { PartId = "T", Params = new Dictionary<string, Expr> { ["force"] = 0, ["k"] = 1, ["length"] = 300 } });
        Assert.True(Run(m).Single(c => c.Id == "P").Blocks);
        m.Checks[0] = m.Checks[0] with { Params = new Dictionary<string, Expr>(m.Checks[0].Params) { ["force"] = -5 } };
        var pulled = Run(m).Single(c => c.Id == "P");
        Assert.False(pulled.Blocks);
        Assert.Equal("parámetro «force»", pulled.Source);
    }

    [Fact]
    public void Nesting_blockers_name_the_part_and_each_process_is_tried()
    {
        var m = new MechanicsModel();
        var big = MechanicsImport.Add(m, new ImportedObject("Viga larguísima", Cube(10).Transformed(Matrix4x4.CreateScale(30, 1, 1)), false));
        var reasons = new FabricationExport(m, MechanicsLibraryTests.Materials(), MechanicsLibraryTests.Commercials()).Blockers();
        Assert.Contains(reasons, r => r.StartsWith("«Viga larguísima» no cabe", StringComparison.Ordinal));
        Assert.DoesNotContain(reasons, r => r.StartsWith(big.Id + " ", StringComparison.Ordinal));
    }

    [Fact]
    public void Brim_and_spacing_set_the_footprint_like_exportar_py()
    {
        var m = new MechanicsModel();
        var print = new PrintSettings(new GVec(0, 0, 1)) { Brim = 5, Spacing = 9 };
        // 4 cubos de 50 mm: con 52 + 9 por pieza caben 4 en 240; uno con brim de 10 ocupa 10 más y deja la fila en 3.
        for (int i = 0; i < 4; i++) MechanicsImport.Add(m, new ImportedObject($"C{i}", Cube(50), false), "G", print: print);
        Assert.Equal(4, PrintBatches.Build(m)[0].Items.Count(it => it.Y == 0));
        m.Parts[0] = m.Parts[0] with { Print = print with { Brim = 10 } };
        var first = PrintBatches.Build(m)[0];
        Assert.Equal(62, first.Items.Single(it => it.PartId == m.Parts[0].Id).W, 1e-3);
        Assert.Equal(3, first.Items.Count(it => it.Y == 0));
    }

    [Fact]
    public void The_bed_mesh_and_the_stl_are_computed_once_per_mesh()
    {
        var cube = Cube();
        var print = new PrintSettings(new GVec(1, 0, 0));
        Assert.Same(Fdm.OnBed(cube, print), Fdm.OnBed(cube, print with { Infill = 40 }));
        Assert.NotSame(Fdm.OnBed(cube, print), Fdm.OnBed(cube, null));
        var a = cube.ToStl("a");
        var b = cube.ToStl("b");
        Assert.Equal((byte)'a', a[0]);
        Assert.Equal(a[84..], b[84..]);
        Assert.Same(MechanicsMesh.FromPartMesh(cube, Vector4.One), MechanicsMesh.FromPartMesh(cube, Vector4.One));
    }

    /// <summary>El autoguardado toma el montaje en el hilo de la interfaz y lo comprime en otro: lo que cambie entre tanto no entra.</summary>
    [Fact]
    public void A_prepared_save_writes_the_assembly_as_it_was()
    {
        var a = new Assembly();
        MechanicsImport.Add(a.Mechanics, new ImportedObject("A", Cube(), false));
        var write = UnicompFile.Prepare(a, null);
        MechanicsImport.Add(a.Mechanics, new ImportedObject("B", Cube(20), false));
        a.Mechanics.Meshes.Clear();
        using var ms = new MemoryStream();
        write(ms);
        ms.Position = 0;
        var back = UnicompFile.Load(ms);
        Assert.Equal(["A"], back.Mechanics.Parts.Select(p => p.Name));
        Assert.Equal(1000, back.Mechanics.MeshOf(back.Mechanics.Parts[0])!.Volume, 1e-3);
    }

    [Fact]
    public void Alternatives_report_only_the_reds_the_change_adds()
    {
        var m = new MechanicsModel();
        MechanicsImport.Add(m, new ImportedObject("Rota", new PartMesh(Cube().Positions, Cube().Triangles[..^3]), false));
        var good = MechanicsImport.Add(m, new ImportedObject("Buena", Cube(), false));
        var alternatives = MechanicsAlternatives.For(m, good.Id, MechanicsLibraryTests.Materials(), MechanicsLibraryTests.Commercials());
        Assert.NotEmpty(alternatives);
        Assert.All(alternatives, a => Assert.True(a.Ok, a.Text));
    }
}
