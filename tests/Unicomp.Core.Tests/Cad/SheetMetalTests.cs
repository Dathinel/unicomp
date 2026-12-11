// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Cad;
using Unicomp.Core.Cad.Kernel;
using Unicomp.Core.Fabrication;

namespace Unicomp.Core.Tests.Cad;

/// <summary>
/// Ronda C5 (diseno-cad.md §5.2): chapa doblada contra el desarrollo de libro. BA = θ·(R + K·T); con cotas exteriores en arista viva,
/// largo plano = suma de cotas − BD por doblez, BD = 2·(R + T)·tan(θ/2) − BA (Machinery's Handbook, «Bend allowance»).
/// </summary>
public sealed class SheetMetalTests
{
    private static PartBuilder Plate(double w, double h, double t = 1, string? material = "aluminio-5052-h32")
    {
        var b = new PartBuilder { Context = new PartContext([], t) { MaterialId = material } };
        b.Part.Name = "Soporte";
        string s = b.Sketch(d => d.Rect(0, 0, w, h));
        b.Add(FeatureKinds.BaseFlange, ("sketch", s), ("radius", "1"), ("kFactor", "0.44"));
        return b;
    }

    /// <summary>La arista entre la cara de arriba de la chapa y el lado N de su contorno.</summary>
    private static TopoRef Edge(PartBuilder b, PartResult r, string region, int side, string cap = "sheet-top")
    {
        int top = PartBuilder.FacesOf(r, cap, region).Single();
        int edgeFace = PartBuilder.FacesOf(r, "sheet-edge", $"{region}.e{side}").Single();
        return b.EdgeRef(r, PartBuilder.EdgeBetween(r, top, edgeFace));
    }

    [OcctFact]
    public void Aluminium_bracket_of_1_mm_gives_the_book_flat_length_with_k_044()
    {
        // L de 40 × 25 (cotas exteriores) por 30 de ancho, T = 1, R = 1, K = 0,44, 90°.
        var b = Plate(38, 30);
        var r0 = b.Ok();
        string fl = b.Add(FeatureKinds.EdgeFlange, ("length", "25"), ("angle", "90"));
        b.Refs(fl, "edges", Edge(b, r0, "P1", 1));
        var r = b.Ok();

        double ba = Math.PI / 2 * (1 + 0.44 * 1), bd = 2 * (1 + 1) * Math.Tan(Math.PI / 4) - ba;
        Assert.Equal(2.2619467, ba, 6);
        var flat = Assert.Single(r.Flats);
        var (min, max) = flat.Drawing.Bounds();
        Assert.Equal(40 + 25 - bd, max.X - min.X, 6);
        Assert.Equal(63.262, max.X - min.X, 3); // la cifra de libro, sin pasar por la fórmula
        Assert.Equal(30, max.Y - min.Y, 6);
        var bend = Assert.Single(flat.Bends);
        Assert.Equal((90.0, 1.0, 0.44), (bend.Angle, bend.Radius, bend.K));
        Assert.Equal(ba, bend.Allowance, 9);
        Assert.Equal(bd, bend.Deduction, 9);
        // La línea de doblez, en el centro de la zona: a 38 + BA/2 del borde.
        Assert.Equal(38 + ba / 2, bend.A.X, 6);
        Assert.Single(flat.Drawing.Polylines, p => p.Layer == Layer.Fold);

        // El 3D: 40 de largo exterior y 25 de alto, con el volumen de las tres partes (plano, cuarto de tubo y ala).
        var k = Kernel.Occt;
        var bb = k.Bounds(r.Body!.Shape);
        Assert.Equal(40, bb.Size.X, 6);
        Assert.Equal(25, bb.Size.Z, 6);
        double v = 38 * 30 + Math.PI / 4 * (4 - 1) * 30 + 23 * 30;
        Assert.Equal(v, PartBuilder.Volume(r), 1e-6 * v);
        Assert.True(k.IsValid(r.Body.Shape));
    }

    [OcctFact]
    public void A_notch_cut_into_the_edge_blocks_instead_of_going_out_uncut()
    {
        // Una muesca de esquina hecha después: el contorno del desarrollo es el analítico, así que tiene que avisar y bloquear.
        var b = Plate(38, 30);
        var r0 = b.Ok();
        string fl = b.Add(FeatureKinds.EdgeFlange, ("length", "25"));
        b.Refs(fl, "edges", Edge(b, r0, "P1", 1));
        Assert.Empty(b.Ok().Flats[0].Issues);
        string s = b.Sketch(d => d.Rect(-2, -2, 8, 8));
        b.Add(FeatureKinds.Extrude, ("sketch", s), ("op", "cut"), ("end", "throughAll"));
        Assert.Contains(b.Ok().Flats[0].Issues, x => x.Contains("llega al borde", StringComparison.Ordinal));
    }

    [OcctFact]
    public void An_obtuse_flange_measured_outside_uses_the_virtual_sharp()
    {
        // 120°, R 1, T 1, K 0,44: por fuera hasta la arista viva, (R + T)·tan 60° = 3,464; la base por fuera mide 38 + 3,464.
        var b = Plate(38, 30);
        var r0 = b.Ok();
        string fl = b.Add(FeatureKinds.EdgeFlange, ("length", "25"), ("angle", "120"));
        b.Refs(fl, "edges", Edge(b, r0, "P1", 1));
        var flat = Assert.Single(b.Ok().Flats);
        var (min, max) = flat.Drawing.Bounds();
        double sharp = 2 * Math.Sqrt(3), bd = 2 * sharp - 2 * Math.PI / 3 * 1.44;
        Assert.Equal(38 + sharp + 25 - bd, max.X - min.X, 6);
        Assert.Equal(62.552, max.X - min.X, 3);
    }

    [Fact]
    public void Sheet_table_gives_k_and_minimum_radius_per_material_with_its_source()
    {
        var table = SheetTable.Default;
        Assert.Equal(0.44, table.DefaultK);
        Assert.Equal(0.44, table.K("aluminio-5052-h32", 1.5, 1), 9);
        Assert.Equal(0.44, table.K("material-sin-fila", 1, 1), 9);
        Assert.Equal(1.0, table.MinRadius("aluminio-5052-h32", 1));
        Assert.Null(table.MinRadius("mdf", 3));
        // Más gruesa que la tabla (último escalón 3 mm → 3,5): el mismo R/T, no el radio de 3 mm.
        Assert.Equal(3.5 * 6 / 3, table.MinRadius("aluminio-5052-h32", 6)!.Value, 9);
        Assert.All(table.File.Materials, m => Assert.False(string.IsNullOrWhiteSpace(m.Source)));
        // Cada material de la tabla está en materiales.json.
        var materials = MechanicsLibraryTests.Materials();
        Assert.All(table.File.Materials, m => Assert.True(materials.Find(m.MaterialId) is not null, m.MaterialId));
    }

    [OcctFact]
    public void Flange_without_k_takes_it_from_the_table_and_a_tight_radius_goes_amber()
    {
        var b = new PartBuilder { Context = new PartContext([], 1) { MaterialId = "aluminio-5052-h32" } };
        string s = b.Sketch(d => d.Rect(0, 0, 38, 30));
        string bf = b.Add(FeatureKinds.BaseFlange, ("sketch", s), ("radius", "1.5"));
        var r0 = b.Ok();
        string fl = b.Add(FeatureKinds.EdgeFlange, ("length", "25"));
        b.Refs(fl, "edges", Edge(b, r0, "P1", 1));
        var bend = Assert.Single(b.Ok().Flats[0].Bends);
        Assert.Equal((1.5, 0.44), (bend.Radius, bend.K));
        b.Set(bf, "radius", "0.5");
        var r = b.Regenerate();
        Assert.Equal(FeatureStatus.Warning, r.Of(bf)!.Status);
        Assert.Contains("se agrieta", r.Of(bf)!.Message, StringComparison.Ordinal);
    }

    [OcctFact]
    public void U_channel_and_a_hem_sum_their_allowances()
    {
        var b = Plate(50, 20, 1.5);
        var r0 = b.Ok();
        string fl = b.Add(FeatureKinds.EdgeFlange, ("length", "15"), ("angle", "90"), ("lengthRef", "tangent"));
        b.Refs(fl, "edges", Edge(b, r0, "P1", 1), Edge(b, r0, "P1", 3));
        var r1 = b.Ok();
        // Dos alas de 15 tangentes: 50 + 2·(BA + 15).
        double ba = Math.PI / 2 * (1 + 0.44 * 1.5);
        var (min, max) = r1.Flats[0].Drawing.Bounds();
        Assert.Equal(50 + 2 * (ba + 15), max.X - min.X, 6);
        Assert.Equal(2, r1.Flats[0].Bends.Count);

        // Dobladillo cerrado de 6 en el borde de abajo: 180°, R mínima de modelado, BA = π·(R + K·T).
        string hem = b.Add(FeatureKinds.Hem, ("length", "6"));
        b.Refs(hem, "edges", Edge(b, r1, "P1", 0));
        var r = b.Ok();
        var hb = r.Flats[0].Bends.Single(x => x.Feature == hem);
        Assert.Equal(180, hb.Angle, 9);
        double rad = 0.05 * 1.5, straight = 6 - rad - 1.5;
        var (hmin, hmax) = r.Flats[0].Drawing.Bounds();
        Assert.Equal(20 + Math.PI * (rad + 0.44 * 1.5) + straight, hmax.Y - hmin.Y, 6);
        // Un dobladillo no tiene arista viva: sin BD en la tabla (antes salía tan(90°) ≈ 1,6·10¹⁶).
        Assert.True(double.IsNaN(hb.Deduction));
        Assert.Contains(Unicomp.Core.Drawings.DrawingBuilder.BendTable(r.Flats), x => x.Contains("180°", StringComparison.Ordinal) && x.Contains("BD —", StringComparison.Ordinal));
    }

    [OcctFact]
    public void Sketched_bend_keeps_the_flat_and_folds_the_smaller_side()
    {
        var b = Plate(60, 30);
        string line = b.Sketch(d => d.Line(40, -5, 40, 35));
        b.Add(FeatureKinds.SketchBend, ("sketch", line), ("angle", "90"));
        var r = b.Ok();
        var flat = Assert.Single(r.Flats);
        var (min, max) = flat.Drawing.Bounds();
        Assert.Equal(60, max.X - min.X, 6);
        Assert.Equal(40, Assert.Single(flat.Bends).A.X, 6);
        double ba = Math.PI / 2 * 1.44;
        var bb = Kernel.Occt.Bounds(r.Body!.Shape);
        // La parte de x < 40 − BA/2 queda; la otra (20 − BA/2 de largo plano) sube.
        Assert.Equal(40 - ba / 2 + 2, bb.Size.X, 6);
        Assert.Equal(2 + 20 - ba / 2, bb.Size.Z, 6);
        double v = (60 - ba) * 30 + Math.PI / 4 * 3 * 30;
        Assert.Equal(v, PartBuilder.Volume(r), 1e-6 * v);
    }

    [OcctFact]
    public void A_hole_after_the_flange_reaches_the_flat_and_too_close_to_the_bend_is_an_issue()
    {
        var b = Plate(38, 30);
        var r0 = b.Ok();
        string fl = b.Add(FeatureKinds.EdgeFlange, ("length", "25"));
        b.Refs(fl, "edges", Edge(b, r0, "P1", 1));
        string s = b.Sketch(d => d.Circle(10, 15, 2));
        string cut = b.Add(FeatureKinds.Extrude, ("sketch", s), ("op", "cut"), ("end", "throughAll"));
        var r = b.Ok();
        Assert.Single(r.Flats[0].Drawing.Circles, c => Math.Abs(c.R - 2) < 1e-6 && Math.Abs(c.X - 10) < 1e-6);
        Assert.Empty(r.Flats[0].Issues);
        b.Part.Features.Remove(b[cut]);
        b.Part.Features.Remove(b[s]);
        string near = b.Sketch(d => d.Circle(35, 15, 1));
        b.Add(FeatureKinds.Extrude, ("sketch", near), ("op", "cut"), ("end", "throughAll"));
        Assert.Contains(b.Ok().Flats[0].Issues, x => x.Contains("2T + R", StringComparison.Ordinal));
    }

    [OcctFact]
    public void A_hole_in_the_flange_near_the_bend_is_measured_in_the_flange_frame()
    {
        // El marco del ala (0..30 × 0..23) se solapa con el de la base (0..38 × 0..30): el agujero se lleva al desarrollo con el del ala.
        var b = Plate(38, 30);
        var r0 = b.Ok();
        string fl = b.Add(FeatureKinds.EdgeFlange, ("length", "25"));
        b.Refs(fl, "edges", Edge(b, r0, "P1", 1));
        string s = b.Sketch(d => d.Circle(15, 1.2, 0.5), new TopoRef { Feature = fl, Role = "sheet-panel", Entity = "F1" });
        b.Add(FeatureKinds.Extrude, ("sketch", s), ("op", "cut"), ("distance", "T"), ("reverse", "true"));
        var flat = Assert.Single(b.Ok().Flats);
        double ba = Math.PI / 2 * 1.44;
        // En el desarrollo, el centro cae a 38 + BA + 1,2 del borde izquierdo.
        Assert.Single(flat.Drawing.Circles, c => Math.Abs(c.X - (38 + ba + 1.2)) < 1e-6 && Math.Abs(c.R - 0.5) < 1e-6);
        Assert.Contains(flat.Issues, x => x.Contains("2T + R", StringComparison.Ordinal));
    }

    [OcctFact]
    public void The_drawing_of_the_bracket_carries_its_flat_view_and_bend_table()
    {
        var b = Plate(38, 30);
        var r0 = b.Ok();
        string fl = b.Add(FeatureKinds.EdgeFlange, ("length", "25"));
        b.Refs(fl, "edges", Edge(b, r0, "P1", 1));
        var r = b.Ok();
        var m = new Unicomp.Core.Mechanics.MechanicsModel();
        m.PartDefinitions.Add(b.Part);
        m.Parts.Add(new Unicomp.Core.Mechanics.MechPart("M1", "Soporte", Unicomp.Core.Mechanics.PartKind.Modeled) { DefinitionId = b.Part.Id, MaterialId = "aluminio-5052-h32", NominalThickness = 1 });
        var ctx = new Unicomp.Core.Drawings.DrawingContext { Model = m, Materials = MechanicsLibraryTests.Materials(), Commercials = MechanicsLibraryTests.Commercials(), Kernel = Kernel.Occt, Modeled = _ => r };
        var page = Unicomp.Core.Drawings.DrawingBuilder.Build(ctx, new Unicomp.Core.Drawings.DrawingSheet("H1", "M1"));
        var flat = Assert.Single(page.Views, v => v.Name == "iso");
        Assert.True(flat.Max.X - flat.Min.X > 60 * flat.Scale - 1e-6, $"{flat.Min} {flat.Max} {flat.Scale}");
        var text = string.Join("\n", page.Content.Texts.Select(t => t.Value));
        Assert.Contains("Desarrollo", text, StringComparison.Ordinal);
        Assert.Contains("Tabla de dobleces", text, StringComparison.Ordinal);
        Assert.Contains("D1: arriba 90°, R 1 mm, K 0,44, BA 2,262 mm", text, StringComparison.Ordinal);
    }

    [OcctFact]
    public void Flatten_shows_the_flat_body_and_keeps_the_bend_table()
    {
        var b = Plate(38, 30);
        var r0 = b.Ok();
        string fl = b.Add(FeatureKinds.EdgeFlange, ("length", "25"));
        b.Refs(fl, "edges", Edge(b, r0, "P1", 1));
        b.Add(FeatureKinds.Flatten);
        var r = b.Ok();
        var bb = Kernel.Occt.Bounds(r.Body!.Shape);
        Assert.Equal(63.2619, bb.Size.X, 3);
        Assert.Equal(1, bb.Size.Z, 6);
        Assert.Single(Assert.Single(r.Flats).Bends);
    }
}
