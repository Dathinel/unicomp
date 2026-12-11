// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Numerics;
using Unicomp.Core.Cad;
using Unicomp.Core.Cad.Kernel;
using Unicomp.Core.Mechanics;
using Unicomp.Core.Printing;
using Unicomp.Core.Tests.Cad;

namespace Unicomp.Core.Tests.Printing;

/// <summary>Ronda C7 en el CAD: la probeta de calibración, la operación Holgura, las holguras de la impresora como variables y las roscas impresas.</summary>
public class PrintingCadTests(Xunit.Abstractions.ITestOutputHelper output)
{
    private static PartMesh MeshOf(Solid shape)
    {
        var m = Kernel.Occt.Mesh(shape, 0.02, 0.2);
        return PartMesh.FromSoup([.. m.Indices.SelectMany(i => new[] { m.Positions[3 * i], m.Positions[3 * i + 1], m.Positions[3 * i + 2] })]);
    }

    [OcctFact]
    public void The_calibration_coupon_regenerates_with_every_section_and_fits_the_bed()
    {
        var model = new MechanicsModel();
        string id = CalibrationCoupon.AddTo(model);
        var def = model.FindDefinition(id)!;
        var inst = model.Parts.Single(p => p.DefinitionId == id);
        Assert.Equal(Process.Fdm, inst.Process);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var r = new PartRegenerator(Kernel.Occt, new PartCache()).Regenerate(def, PartContext.For(model, inst));
        output.WriteLine($"probeta regenerada en {clock.ElapsedMilliseconds} ms");
        Assert.All(r.Features, f => Assert.True(f.Status == FeatureStatus.Ok, $"{f.FeatureId}: {f.Message}"));
        var body = r.Body!.Shape;
        // Marca, 9 rampas, 6 puentes, 5 paredes, 6 bloques, 6 pasadores, la barra y 4 tuercas: 38 cuerpos sueltos.
        Assert.Equal(1 + 9 + 6 + 5 + 6 + 6 + 1 + 4, Kernel.Occt.Count(body, SubshapeKind.Solid));
        var box = Kernel.Occt.Bounds(body);
        Assert.Equal(0, box.Min.Z, 3);
        Assert.True(box.Size.X < new PrinterSettings().BedWidth - 20 && box.Size.Y < new PrinterSettings().BedDepth - 20, $"{box.Size}");
        // Las rampas: la de 70° sale 8·tan 70° = 22 mm de su pie.
        Assert.Contains(r.Features.SelectMany(f => f.Notes), n => n.Contains("holgura radial 0,3", StringComparison.Ordinal));

        // Impresa tal cual (+z): los voladizos de más de 45° piden soporte, nada más grave.
        var mesh = MeshOf(body);
        var a = BuildAnalysis.Run(mesh, Vector3.UnitZ, model.Printer);
        Assert.True(a.SupportVolume > 0);
        Assert.True(a.Bridges.Count >= 1);
        Assert.Equal(6, CalibrationCoupon.Guide.Count);
    }

    [Fact]
    public void Calibration_results_go_to_the_printer_with_their_date_and_bad_values_are_refused()
    {
        var p = CalibrationCoupon.Apply(new PrinterSettings(), 55, 20, 0.15, 0.1, 0.3, 0.4, "2026-11-16");
        Assert.Equal((55, 20, 0.15, 0.1, 0.3, "2026-11-16"), (p.OverhangAngle, p.MaxBridge, p.SlidingFit, p.PressFit, p.ThreadClearance, p.Calibrated));
        Assert.Throws<ArgumentOutOfRangeException>(() => CalibrationCoupon.Apply(new PrinterSettings(), 95, 20, 0.15, 0.1, 0.3, 0.4, "x"));
    }

    [Fact]
    public void Printer_clearances_are_part_variables_and_reserved_names()
    {
        var model = new MechanicsModel { Printer = new PrinterSettings() with { SlidingFit = 0.25, PressFit = 0.08, ThreadClearance = 0.3 } };
        var part = new PartDefinition { Id = "PD1" };
        part.Variables.Add(new CadVariable("holgura_ajuste", "9"));
        var v = PartRegenerator.Variables(part, PartContext.For(model));
        Assert.Equal(0.25, v.Lookup("holgura_ajuste")!.Value.Value, 9);
        Assert.Equal(0.08, v.Lookup("holgura_apriete")!.Value.Value, 9);
        Assert.Equal(0.3, v.Lookup("holgura_rosca")!.Value.Value, 9);
        Assert.Contains("holgura_ajuste", PartRegenerator.Reserved);
        Assert.Contains("calibrada", PartRegenerator.ReservedMessage("holgura_apriete"), StringComparison.Ordinal);
    }

    [OcctFact]
    public void Clearance_grows_a_hole_and_moves_a_flat_face_back_by_the_printer_fit()
    {
        var b = new PartBuilder { Context = new PartContext([], Printer: new PrinterSettings() with { SlidingFit = 0.3 }) };
        string s = b.Sketch(d =>
        {
            d.Rect(0, 0, 20, 20);
            d.Circle(10, 10, 4);
        });
        b.Extrude(s, 10);
        var before = b.Ok();
        double v0 = PartBuilder.Volume(before);
        int wall = Enumerable.Range(1, before.Body!.Names.Length).First(i => Kernel.Occt.Face(before.Body.Shape, i).Type == SurfaceType.Cylinder);
        int top = Enumerable.Range(1, before.Body.Names.Length).First(i => Kernel.Occt.Face(before.Body.Shape, i) is { Type: SurfaceType.Plane } f && f.Normal.Z > 0.9);
        string c = b.Add(FeatureKinds.Clearance, ("amount", "holgura_ajuste"));
        b.Refs(c, "faces", b.FaceRef(before, wall));
        var r = b.Ok();
        // El agujero pasa de r 4 a 4,3: π(4,3² − 4²)·10.
        Assert.Equal(v0 - Math.PI * (4.3 * 4.3 - 16) * 10, PartBuilder.Volume(r), 1);

        b.Refs(c, "faces", b.FaceRef(before, top));
        b.Set(c, "amount", "-0.5");
        r = b.Ok();
        // La tapa sube 0,5: (400 − π·16)·0,5 más.
        Assert.Equal(v0 + (400 - Math.PI * 16) * 0.5, PartBuilder.Volume(r), 1);
        Assert.Equal(10.5, Kernel.Occt.Bounds(r.Body!.Shape).Max.Z, 3);
    }

    [OcctFact]
    public void A_printed_M3_thread_keeps_the_printer_clearance_within_a_quarter_pitch()
    {
        // La holgura de rosca de partida (0,25) pasa de P/4 = 0,125 en M3: se limita y se dice, no queda en rojo.
        var b = new PartBuilder { Context = new PartContext([], Printer: new PrinterSettings()) };
        string s = b.Sketch(d => d.Rect(0, 0, 10, 10));
        b.Extrude(s, 6);
        string top = b.Add(FeatureKinds.Plane, ("mode", "offset"), ("distance", "6"));
        b.Refs(top, "plane", TopoRef.Origin("xy"));
        string centre = b.Sketch(d => d.Point(5, 5), TopoRef.OfFeature(top, "plane"));
        b.Add(FeatureKinds.Hole, ("sketch", centre), ("size", "M3"), ("type", "tapped"), ("thread", "modeled"), ("end", "throughAll"), ("clearance", "holgura_rosca"));
        var r = b.Ok();
        Assert.Contains(r.Features.SelectMany(f => f.Notes), n => n.Contains("limitada a P/4", StringComparison.Ordinal));
    }

    [OcctFact]
    public void Clearance_thins_a_pin()
    {
        var b = new PartBuilder();
        string s = b.Sketch(d => d.Circle(0, 0, 3));
        b.Extrude(s, 12);
        var before = b.Ok();
        int side = Enumerable.Range(1, before.Body!.Names.Length).First(i => Kernel.Occt.Face(before.Body.Shape, i).Type == SurfaceType.Cylinder);
        string c = b.Add(FeatureKinds.Clearance, ("amount", "0.2"));
        b.Refs(c, "faces", b.FaceRef(before, side));
        var r = b.Ok();
        Assert.Equal(Math.PI * 2.8 * 2.8 * 12, PartBuilder.Volume(r), 1);
    }

    [OcctFact]
    public void Clearance_refuses_a_convex_fillet_instead_of_grooving_the_part()
    {
        var b = new PartBuilder();
        string s = b.Sketch(d => d.Rect(0, 0, 30, 20));
        b.Extrude(s, 10);
        var box = b.Ok();
        string f = b.Add(FeatureKinds.Fillet, ("radius", "3"));
        b.Refs(f, "faces", b.FaceRef(box, PartBuilder.FacesOf(box, "cap-end")[0]));
        var filleted = b.Ok();
        int round = PartBuilder.FacesOf(filleted, "fillet")[0];
        string c = b.Add(FeatureKinds.Clearance, ("amount", "0.2"));
        b.Refs(c, "faces", b.FaceRef(filleted, round));
        var r = b.Regenerate();
        // El tubo de r − 0,2 a r + 1 alrededor del eje del redondeo le abriría una ranura a la caja: se rechaza.
        var result = r.Features.Single(x => x.FeatureId == c);
        Assert.NotEqual(FeatureStatus.Ok, result.Status);
        Assert.Contains("cara entera", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_small_printed_thread_and_one_without_clearance_are_flagged()
    {
        var part = new PartDefinition { Id = "PD1" };
        part.Features.Add(new Feature("F1", FeatureKinds.Hole) { Name = "Agujero M4", Params = new Dictionary<string, string> { ["size"] = "M4", ["type"] = "tapped", ["thread"] = "modeled" } });
        part.Features.Add(new Feature("F2", FeatureKinds.Hole) { Name = "Agujero M8", Params = new Dictionary<string, string> { ["size"] = "M8", ["type"] = "tapped", ["thread"] = "modeled", ["clearance"] = "holgura_rosca" } });
        float[] v = [0, 0, 0, 10, 0, 0, 10, 10, 0, 0, 10, 0, 0, 0, 10, 10, 0, 10, 10, 10, 10, 0, 10, 10];
        uint[] t = [0, 2, 1, 0, 3, 2, 4, 5, 6, 4, 6, 7, 0, 1, 5, 0, 5, 4, 1, 2, 6, 1, 6, 5, 2, 3, 7, 2, 7, 6, 3, 0, 4, 3, 4, 7];
        var mesh = new PartMesh(v, t);
        var report = Printability.Check(mesh, BuildAnalysis.Run(mesh, Vector3.UnitZ, new PrinterSettings()), new PrinterSettings(), null, part);
        var threads = report.Issues.Where(i => i.Code == "thread").Select(i => i.Text).ToList();
        Assert.Equal(2, threads.Count);
        Assert.Contains(threads, x => x.Contains("M4", StringComparison.Ordinal) && x.Contains("inserto térmico", StringComparison.Ordinal));
        Assert.Contains(threads, x => x.Contains("holgura_rosca", StringComparison.Ordinal));
        Assert.False(report.Blocks);
    }

    [Fact]
    public void An_empty_mesh_or_a_zero_cell_does_not_crash_the_analysis()
    {
        var empty = new PartMesh([], []);
        var printer = new PrinterSettings();
        var r = AutoOrient.Run(empty, Vector3.UnitZ, printer);
        Assert.False(r.Current.Analysis.NeedsSupport);
        Assert.NotNull(Printability.Check(empty, r.Current.Analysis, printer));
        Assert.Throws<ArgumentOutOfRangeException>(() => BuildAnalysis.Run(empty, Vector3.UnitZ, printer, cell: 0));
    }

    [Fact]
    public void Thin_walls_gaps_bed_size_and_open_meshes_are_reported()
    {
        // Dos láminas de 0,3 × 20 × 10 separadas 0,1: pared fina (menos que la boquilla) y hueco que se cierra.
        static float[] Box(float x0, float x1) => [x0, 0, 0, x1, 0, 0, x1, 20, 0, x0, 20, 0, x0, 0, 10, x1, 0, 10, x1, 20, 10, x0, 20, 10];
        uint[] t = [0, 2, 1, 0, 3, 2, 4, 5, 6, 4, 6, 7, 0, 1, 5, 0, 5, 4, 1, 2, 6, 1, 6, 5, 2, 3, 7, 2, 7, 6, 3, 0, 4, 3, 4, 7];
        var two = new PartMesh([.. Box(0, 0.3f), .. Box(0.4f, 0.7f)], [.. t, .. t.Select(i => i + 8)]);
        var printer = new PrinterSettings() with { BedWidth = 20, BedDepth = 20 };
        var report = Printability.Check(two, BuildAnalysis.Run(two, Vector3.UnitZ, printer), printer);
        Assert.Contains(report.Issues, i => i.Code == "wall" && i.Text.Contains("no se imprime", StringComparison.Ordinal));
        Assert.Contains(report.Issues, i => i.Code == "gap");
        Assert.Equal(0.1, report.MinGap, 3);
        Assert.Contains(report.Issues, i => i.Code == "size" && i.Level == PrintIssueLevel.Blocker);
        var open = new PartMesh(two.Positions, two.Triangles[..^3]);
        Assert.True(Printability.Check(open, BuildAnalysis.Run(open, Vector3.UnitZ, new PrinterSettings()), new PrinterSettings()).Blocks);
    }
}
