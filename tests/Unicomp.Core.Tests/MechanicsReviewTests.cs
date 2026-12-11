// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.IO.Compression;
using System.Text;
using Unicomp.Core.Drawings;
using Unicomp.Core.Fabrication;
using Unicomp.Core.Mechanics;
using Unicomp.Core.Cad.Kernel;
using GVec = Unicomp.Core.Geometry.Vector3;

namespace Unicomp.Core.Tests;

/// <summary>Lo que la revisión de mecánica y fabricación del 16-nov encontró (hipótesis de lectura, cada una reproducida aquí antes de arreglarla).</summary>
public class MechanicsReviewTests
{
    private static readonly MaterialLibrary Materials = MechanicsLibraryTests.Materials();
    private static readonly CommercialLibrary Commercials = MechanicsLibraryTests.Commercials();

    private static PartMesh Cube(float s = 10)
    {
        float[] v = [0, 0, 0, s, 0, 0, s, s, 0, 0, s, 0, 0, 0, s, s, 0, s, s, s, s, 0, s, s];
        uint[] t = [0, 2, 1, 0, 3, 2, 4, 5, 6, 4, 6, 7, 0, 1, 5, 0, 5, 4, 1, 2, 6, 1, 6, 5, 2, 3, 7, 2, 7, 6, 3, 0, 4, 3, 4, 7];
        return new PartMesh(v, t);
    }

    private static List<CheckResult> Run(MechanicsModel m) => new StrengthChecks(m, Materials, Commercials).Run();

    private static MechPart Bar(string id = "P1") => new(id, "Barra", PartKind.Stock) { MaterialId = "acero-1020-hr", Section = new StockSection(SectionShape.Rod, D: 10), Length = 200 };

    // ---------------- Perfil rectangular ----------------

    [Theory]
    [InlineData(SectionShape.Rect, 0, 16 * 12 * 200)]
    [InlineData(SectionShape.RectTube, 1.5, (16 * 12 - 13 * 9) * 200)]
    public void A_rectangular_profile_has_its_mesh_along_y(SectionShape shape, double wall, double volume)
    {
        var p = new MechPart("P1", "Tubo 16 × 12", PartKind.Stock) { MaterialId = "acero-1020-hr", Section = new StockSection(shape, B: 16, H: 12, Wall: wall), Length = 200 };
        var mesh = MechanicsMesh.Build(p, new MechanicsModel(), Commercials)!;
        Assert.NotEmpty(mesh.Indices);
        var (min, max) = (mesh.Positions.Aggregate(System.Numerics.Vector3.Min), mesh.Positions.Aggregate(System.Numerics.Vector3.Max));
        Assert.Equal((0.016f, 0.2f, 0.012f), ((max - min).X, (max - min).Y, (max - min).Z));
        Assert.Equal(0, min.Y, 6);
        // Cerrada y con las normales hacia fuera: el volumen por divergencia es el del perfil.
        double v = 0;
        for (int i = 0; i < mesh.Indices.Count; i += 3)
        {
            var (a, b, c) = (mesh.Positions[(int)mesh.Indices[i]], mesh.Positions[(int)mesh.Indices[i + 1]], mesh.Positions[(int)mesh.Indices[i + 2]]);
            v += System.Numerics.Vector3.Dot(a, System.Numerics.Vector3.Cross(b, c)) / 6;
            Assert.True(System.Numerics.Vector3.Dot(mesh.Normals[(int)mesh.Indices[i]], System.Numerics.Vector3.Cross(b - a, c - a)) > 0);
        }
        Assert.Equal(volume, v * 1e9, 0);
    }

    // ---------------- Fabricación ----------------

    [Fact]
    public void Two_printed_parts_with_the_same_name_export_two_stl_files()
    {
        var m = new MechanicsModel();
        MechanicsImport.Add(m, new ImportedObject("Soporte", Cube(10), false));
        MechanicsImport.Add(m, new ImportedObject("Soporte", Cube(20), false));
        string dir = Path.Combine(Path.GetTempPath(), "unicomp-rev-" + Guid.NewGuid().ToString("N"));
        try
        {
            var files = new FabricationExport(m, Materials, Commercials) { Interference = new InterferenceReport() }.Write(dir);
            var stl = files.Where(f => f.Path.EndsWith(".stl", StringComparison.Ordinal)).Select(f => f.Path).ToList();
            Assert.Equal(2, stl.Distinct(StringComparer.OrdinalIgnoreCase).Count());
            Assert.Equal([1000.0, 8000.0], stl.Select(f => Math.Round(PartMesh.FromStl(File.ReadAllBytes(f)).Volume)).Order());
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void The_laser_svg_keeps_the_glue_layer_and_reads_it_back()
    {
        var d = new Drawing2D();
        d.Polylines.Add(new Polyline(Layer.Cut, [new(0, 0), new(40, 0), new(40, 20), new(0, 20)], true));
        d.Polylines.Add(new Polyline(Layer.Glue, [new(5, 5), new(35, 5)], false));
        string svg = LaserSvgWriter.Write(d, 60, 40, "");
        Assert.Contains("id=\"pegante\"", svg, StringComparison.Ordinal);
        var back = Assert.Single(SheetImport.FromSvg(svg));
        Assert.Single(back.Drawing.Polylines, p => p.Layer == Layer.Glue);
        Assert.DoesNotContain(back.Drawing.Polylines, p => p.Layer == Layer.Engrave);
    }

    [Theory]
    [InlineData("100pt", 100 * 25.4 / 72)]
    [InlineData(" 100mm ", 100)]
    [InlineData("10pc", 10 * 25.4 / 6)]
    [InlineData("2in", 50.8)]
    [InlineData("96px", 25.4)]
    [InlineData("96", 25.4)]
    public void Svg_lengths_accept_every_absolute_css_unit(string width, double mm)
    {
        // Un círculo en el centro de un viewBox de 100: su centro cae a la mitad del ancho declarado.
        var part = Assert.Single(SheetImport.FromSvg($"<svg xmlns='http://www.w3.org/2000/svg' width='{width}' height='{width}' viewBox='0 0 100 100'><circle cx='50' cy='50' r='10' stroke='red'/></svg>"));
        var (min, max) = part.Drawing.Bounds();
        Assert.Equal(mm * 0.2, max.X - min.X, 6);
    }

    [Fact]
    public void A_dxf_text_with_default_alignment_stays_at_its_insertion_point()
    {
        string dxf = string.Join("\n",
            "0", "SECTION", "2", "ENTITIES",
            "0", "LWPOLYLINE", "8", "CORTE", "90", "4", "70", "1", "10", "100", "20", "100", "10", "200", "20", "100", "10", "200", "20", "150", "10", "100", "20", "150",
            "0", "TEXT", "8", "GRABADO", "10", "150", "20", "125", "40", "5", "1", "A1", "72", "0", "11", "0.0", "21", "0.0",
            "0", "ENDSEC", "0", "EOF", "");
        var text = Assert.Single(Assert.Single(SheetImport.FromDxf(dxf)).Drawing.Texts);
        Assert.Equal("A1", text.Value);
    }

    [Fact]
    public void A_3mf_component_without_objectid_is_invalid_data()
    {
        const string model = """
            <?xml version="1.0" encoding="UTF-8"?>
            <model unit="millimeter" xmlns="http://schemas.microsoft.com/3dmanufacturing/core/2015/02">
              <resources><object id="1" type="model"><components><component transform="1 0 0 0 1 0 0 0 1 0 0 0"/></components></object></resources>
              <build><item objectid="1"/></build>
            </model>
            """;
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
        {
            using var w = new StreamWriter(zip.CreateEntry("3D/3dmodel.model").Open(), new UTF8Encoding(false));
            w.Write(model);
        }
        ms.Position = 0;
        Assert.Throws<InvalidDataException>(() => ThreeMf.Read(ms));
    }

    // ---------------- Tolerancias y expresiones ----------------

    [Fact]
    public void A_combined_fit_is_a_valid_tolerance_next_to_a_dimension()
    {
        // 8 H7/k6: agujero +0,015/0 y eje +0,010/+0,001.
        Assert.Equal("H7/k6 (+0,015/0 / +0,01/+0,001)", ToleranceText.Format("H7/k6", 8));
        Assert.True(ToleranceText.IsValid("H7/g6", 8));
        Assert.False(ToleranceText.IsValid("H7/zz9", 8));
    }

    [Theory]
    [InlineData("±NaN")]
    [InlineData("±Infinity")]
    [InlineData("+Infinity/-Infinity")]
    [InlineData("NaN/NaN")]
    public void A_tolerance_that_is_not_a_finite_number_is_rejected(string text) => Assert.False(ToleranceText.IsValid(text, 10));

    [Theory]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    [InlineData("-Infinity")]
    [InlineData("1e999")]
    public void An_expression_is_never_a_non_finite_constant(string text)
    {
        Assert.Throws<FormatException>(() => Expr.Parse(text));
        Assert.Throws<ArgumentOutOfRangeException>(() => Expr.Of(double.NaN));
    }

    [Fact]
    public void A_profile_uses_a_variable_by_identifier_and_also_in_its_texts()
    {
        var withText = new SheetProfile { Texts = [new ProfileText(Layer.Engrave, Expr.Parse("L / 2"), Expr.Of(10), 4, "A1")] };
        Assert.True(withText.Uses("L"));
        var other = new SheetProfile { Circles = [new ProfileCircle(Layer.Cut, Expr.Parse("Largo / 2"), 0, 3)] };
        Assert.False(other.Uses("L"));
        Assert.True(other.Uses("Largo"));
    }

    // ---------------- Nivel 1 ----------------

    [Fact]
    public void A_beam_with_two_supports_at_the_same_place_is_rejected()
    {
        var ok = ContinuousBeam.Solve(100, [0, 100], [(50, 10)], 0, 1e6);
        Assert.Equal(250, ok.Spans.Single().MaxMoment, 6);
        Assert.Throws<ArgumentException>(() => ContinuousBeam.Solve(100, [0, 0, 100], [(50, 10)], 0, 1e6));
    }

    [Fact]
    public void A_cantilever_pushed_the_other_way_is_just_as_stressed()
    {
        CheckResult With(double force)
        {
            var m = new MechanicsModel();
            m.Parts.Add(Bar());
            m.Loads.Add(new MechLoad("L1", LoadKind.Force, force) { PartId = "P1", Point = new GVec(0, 200, 0) });
            m.Checks.Add(new StressCheck("C1", CheckModel.Cantilever, "Voladizo") { PartId = "P1", Loads = ["L1"], Params = new Dictionary<string, Expr> { ["x0"] = 0 } });
            return Run(m).Single(c => c.Id == "C1");
        }

        var push = With(2000);
        var pull = With(-2000);
        Assert.Equal(CheckStatus.Fail, push.Status);
        Assert.Equal(CheckStatus.Fail, pull.Status);
        Assert.Equal(push.Fs, pull.Fs, 9);
        Assert.Equal(push.Stress, pull.Stress, 9);
    }

    [Fact]
    public void A_load_below_the_clamp_does_not_count_in_the_cantilever()
    {
        var m = new MechanicsModel();
        m.Parts.Add(Bar());
        m.Loads.Add(new MechLoad("L1", LoadKind.Force, 10) { PartId = "P1", Point = new GVec(0, 200, 0) });
        m.Loads.Add(new MechLoad("L2", LoadKind.Force, 500) { PartId = "P1", Point = new GVec(0, 20, 0) });
        m.Checks.Add(new StressCheck("C1", CheckModel.Cantilever, "Voladizo") { PartId = "P1", Loads = ["L1", "L2"], Params = new Dictionary<string, Expr> { ["x0"] = 100 } });
        var c = Run(m).Single(c => c.Id == "C1");
        Assert.Contains("con 10 N", c.Why, StringComparison.Ordinal);
    }

    [Fact]
    public void An_axial_check_in_compression_reads_like_one_in_tension()
    {
        CheckResult With(double force)
        {
            var m = new MechanicsModel();
            m.Parts.Add(Bar());
            m.Checks.Add(new StressCheck("C1", CheckModel.Axial, "Axial") { PartId = "P1", Params = new Dictionary<string, Expr> { ["force"] = force } });
            return Run(m).Single(c => c.Id == "C1");
        }

        Assert.Equal(CheckStatus.Pass, With(1000).Status);
        Assert.Equal(CheckStatus.Pass, With(-1000).Status);
        Assert.Equal(With(1000).Fs, With(-1000).Fs, 9);
        Assert.Equal(CheckStatus.Fail, With(-1e6).Status);
    }

    [Fact]
    public void A_bearing_joint_without_parts_is_red_and_without_seat_and_shaft_warns()
    {
        var m = new MechanicsModel();
        m.Parts.Add(new MechPart("B1", "Rodamiento", PartKind.Commercial) { DefinitionId = "608-2Z" });
        m.Parts.Add(new MechPart("H1", "Alojamiento", PartKind.Imported));
        m.Joints.Add(new MechJoint("J1", JointKind.Bearing, ["B1"]));
        m.Joints.Add(new MechJoint("J2", JointKind.Bearing, ["B1", "H1"]));
        var checks = Run(m);
        Assert.Equal(CheckStatus.Fail, checks.Single(c => c.Id == "asiento:J1").Status);
        var unchecked2 = checks.Single(c => c.Id == "asiento:J2");
        Assert.Equal(CheckStatus.Warning, unchecked2.Status);
        Assert.Contains("no se comprueba", unchecked2.Why, StringComparison.Ordinal);
    }

    // ---------------- Alternativas ----------------

    [Fact]
    public void Changing_the_profile_of_a_part_with_its_own_section_changes_what_is_checked()
    {
        var m = StationMechanics.Mdf().Mechanics;
        var before = m.Parts.Single(p => p.Name == "Pincho del rotor 1");
        Assert.NotNull(before.Section);
        var rows = MechanicsAlternatives.For(m, before.Id, Materials, Commercials);
        var steel = rows.First(r => r.Change.DefinitionId == "varilla-8");
        double now = MechanicsBom.Build(m, Materials, Commercials).Where(l => l.Group == "Perfiles").Sum(l => l.MassGrams ?? 0);
        steel.Change.Apply(m, ChangeScope.Part);
        var after = m.Parts.Single(p => p.Id == before.Id);
        // La pieza queda siendo la varilla de la biblioteca: su sección y su material, no los del pincho.
        var prof = Commercials.Profiles.Single(p => p.Id == "varilla-8");
        Assert.Equal(prof.MaterialId, after.MaterialId ?? prof.MaterialId);
        Assert.Null(after.Section);
        Assert.True(MechanicsBom.Build(m, Materials, Commercials).Where(l => l.Group == "Perfiles").Sum(l => l.MassGrams ?? 0) > now + 10);
    }

    // ---------------- Ensamblaje ----------------

    [Theory]
    [InlineData(0)]
    [InlineData(180)]
    public void An_angle_mate_of_0_or_180_degrees_takes_two_turns_like_a_parallel(double degrees)
    {
        var m = AssemblySolverTests.Model(AssemblySolverTests.Part("A"), AssemblySolverTests.Part("B", 30, 0, 0, "", (System.Numerics.Vector3.UnitX, 8)));
        m.Mates.Add(new Mate("F", MateKind.Fixed, MateRef.AxisY("A")));
        m.Mates.Add(new Mate("M", MateKind.Angle, MateRef.AxisY("A"), MateRef.AxisY("B")) { Value = degrees });
        var solved = AssemblySolver.Solve(m);
        Assert.True(solved.Converged);
        Assert.Equal(4, solved.FreedomOf("B")!.Degrees);
        var y = solved.Frames["B"].Rotate(new Point3d(0, 1, 0));
        Assert.Equal(degrees == 0 ? 1 : -1, y.Y, 6);
    }

    [Fact]
    public void A_distance_plot_from_a_point_to_a_plane_measures_to_the_plane()
    {
        var m = AssemblySolverTests.Model(AssemblySolverTests.Part("A"), AssemblySolverTests.Part("B", 30, 10, 0));
        var study = new MotionStudy("E1", "Estudio")
        {
            Steps = 1,
            Plot = new MotionPlot(PlotKind.Distance, new MateRef("B", MateGeometry.Point, default, new Point3d(0, 0, 1)), MateRef.PlaneY("A")),
        };
        Assert.Equal(10, MotionRunner.Run(m, study).Plot[0], 6);
        // Y a un eje: el Y de A, a 30 mm.
        study = study with { Plot = study.Plot with { B = MateRef.AxisY("A") } };
        Assert.Equal(30, MotionRunner.Run(m, study).Plot[0], 6);
    }

    [Fact]
    public void A_mate_on_a_mesh_face_is_lost_when_the_part_has_no_mesh_left()
    {
        var m = AssemblySolverTests.Model(AssemblySolverTests.Part("P"), AssemblySolverTests.Part("Q"));
        m.Mates.Add(new Mate("C", MateKind.Coincident, new MateRef("P", MateGeometry.Plane, default, new Point3d(0, 0, 1)) { MeshFace = 1 }, MateRef.PlaneY("Q")));
        MateRefresh.Apply(m, MateRefresh.Resolver(m, Commercials, _ => null));
        Assert.True(m.Mates[0].A.Lost);
    }

    // ---------------- FDM sin ajustes ----------------

    [Fact]
    public void A_printed_part_without_settings_uses_the_default_ones_everywhere()
    {
        var m = new MechanicsModel();
        m.Parts.Add(new MechPart("I1", "Cubo", PartKind.Imported) { Process = Process.Fdm, MaterialId = "pla-fdm", MeshFile = "mecanica/I1.stl" });
        m.Meshes["mecanica/I1.stl"] = Cube(30);
        var def = DrawingQuestions.PrintOf(m.Parts[0]);
        Assert.Equal(def, PrintBatches.Build(m).Single().Print);
        var est = MechanicsBom.Printed(m, m.Parts[0], Materials);
        Assert.NotNull(est);
        var line = MechanicsBom.Build(m, Materials, Commercials).Single();
        Assert.Equal("Piezas impresas", line.Group);
        Assert.Equal(est.Value.Grams, line.MassGrams!.Value, 9);
    }
}
