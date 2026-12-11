// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text;
using Unicomp.Core.Drawings;
using Unicomp.Core.Fabrication;
using Unicomp.Core.Mechanics;

namespace Unicomp.Core.Tests;

/// <summary>Lo que la revisión de planos del 16-nov encontró: cotas huérfanas con NaN, una lineal de una sola ancla y el cajetín contra la lista de materiales.</summary>
public partial class DrawingTests
{
    private static void AssertFinite(DrawingPage page)
    {
        foreach (var d in new[] { page.Content, page.Errors })
        {
            Assert.All(d.Polylines.SelectMany(p => p.Vertices), v => Assert.True(double.IsFinite(v.X) && double.IsFinite(v.Y)));
            Assert.All(d.Texts, t => Assert.True(double.IsFinite(t.X) && double.IsFinite(t.Y), t.Value));
        }
        Assert.All(page.DimensionBoxes, b => Assert.True(double.IsFinite(b.Value.Item1.X + b.Value.Item1.Y + b.Value.Item2.X + b.Value.Item2.Y), b.Key));
        Assert.DoesNotContain("NaN", Encoding.ASCII.GetString(DrawingPdf.Write([page], showErrors: true)), StringComparison.Ordinal);
    }

    [Fact]
    public void An_orphan_linear_dimension_is_drawn_where_it_was_without_nan()
    {
        var (m, ctx) = PlateModel(Plate(120, (20, 25), (80, 25)));
        var sheet = new DrawingSheet("H1", "P1");
        var page = DrawingBuilder.Build(ctx, sheet);
        sheet = AutoDimensions.Move(sheet, page.Dimensions.Single(d => d.AutoKey == "front:x:pc2"), 30);
        m.Parts[0] = Plate(120, (20, 25));
        page = DrawingBuilder.Build(ctx, sheet);
        var orphan = page.Dimensions.Single(d => d.AutoKey == "front:x:pc2");
        Assert.True(orphan.Orphan);
        // De la esquina al centro que tenía el agujero: 80 mm, en rojo.
        Assert.Equal(80, Math.Abs(orphan.B.X - orphan.A.X), 6);
        Assert.NotEmpty(page.Errors.Polylines);
        AssertFinite(page);
    }

    [Fact]
    public void A_linear_dimension_between_two_anchors_on_the_same_line_has_no_nan()
    {
        // Las dos anclas en x = 0: la cota mide 0 y no tiene dirección propia.
        var (_, ctx) = PlateModel(Plate(100, (20, 25)));
        var sheet = AutoDimensions.Add(new DrawingSheet("H1", "P1"), "front", DimensionKind.Horizontal, "ext:xmin", "ext:ymin");
        var page = DrawingBuilder.Build(ctx, sheet);
        Assert.Equal(0, page.Dimensions.Single(d => d.Id == "D1").Value, 9);
        AssertFinite(page);
    }

    [Theory]
    [InlineData("ext:xmin")]
    [InlineData("c:20,25,3")]
    public void A_linear_dimension_with_a_single_anchor_is_an_orphan_and_does_not_throw(string anchor)
    {
        var (_, ctx) = PlateModel(Plate(100, (20, 25)));
        var sheet = AutoDimensions.Add(new DrawingSheet("H1", "P1"), "front", DimensionKind.Horizontal, anchor);
        var page = DrawingBuilder.Build(ctx, sheet);
        Assert.True(page.Dimensions.Single(d => d.Id == "D1").Orphan);
        Assert.Single(page.Orphans);
        AssertFinite(page);
    }

    [Fact]
    public void A_null_anchor_is_refused_when_reading_montaje_json()
    {
        var (m, _) = PlateModel(Plate(100, (20, 25)));
        var a = new Unicomp.Core.Serialization.Assembly();
        a.Mechanics.Parts.Add(m.Parts[0]);
        a.Mechanics.Sheets.Add(AutoDimensions.Add(new DrawingSheet("H1", "P1"), "front", DimensionKind.Horizontal, "ext:xmin", "ext:xmax"));
        string json = Unicomp.Core.Serialization.AssemblyJson.Write(a);
        Assert.Contains("\"ext:xmin\"", json, StringComparison.Ordinal);
        Assert.Throws<System.Text.Json.JsonException>(() => Unicomp.Core.Serialization.AssemblyJson.Read(json.Replace("\"ext:xmin\"", "null", StringComparison.Ordinal)));
    }

    [Fact]
    public void The_title_block_of_a_printed_part_weighs_what_the_bill_of_materials_says()
    {
        float[] v = [0, 0, 0, 30, 0, 0, 30, 30, 0, 0, 30, 0, 0, 0, 30, 30, 0, 30, 30, 30, 30, 0, 30, 30];
        uint[] t = [0, 2, 1, 0, 3, 2, 4, 5, 6, 4, 6, 7, 0, 1, 5, 0, 5, 4, 1, 2, 6, 1, 6, 5, 2, 3, 7, 2, 7, 6, 3, 0, 4, 3, 4, 7];
        var m = new MechanicsModel();
        var part = new MechPart("I1", "Cubo", PartKind.Imported)
        {
            Process = Process.Fdm, MaterialId = "pla-fdm", MeshFile = "mecanica/I1.stl", Print = new PrintSettings(new Unicomp.Core.Geometry.Vector3(0, 0, 1), 20, 2, 0.2),
        };
        m.Parts.Add(part);
        m.Meshes[part.MeshFile] = new PartMesh(v, t);
        var ctx = Context(m);
        double listed = MechanicsBom.Build(m, ctx.Materials, ctx.Commercials).Single(l => l.Group == "Piezas impresas").MassGrams!.Value;
        double solid = 27000 * ctx.Materials.Find("pla-fdm")!.Density * 1e-6;
        Assert.True(listed < 0.8 * solid);
        Assert.Equal(listed, DrawingBuilder.Mass(ctx, part)!.Value, 9);
        // Y cambia con el relleno, que es lo que pregunta el diálogo antes de exportar.
        m.Parts[0] = part with { Print = part.Print with { Infill = 100 } };
        Assert.True(DrawingBuilder.Mass(ctx, m.Parts[0])!.Value > listed * 1.2);
    }

    [Fact]
    public void The_title_block_of_a_catalog_profile_takes_its_material_and_mass_from_the_library()
    {
        var m = Coins.Value.Mechanics;
        var ctx = Context(m);
        var bar = m.Parts.First(p => p.Kind == PartKind.Stock && p.DefinitionId == "varilla-8" && p.Section is null && p.MaterialId is null);
        var line = MechanicsBom.Build(m, ctx.Materials, ctx.Commercials).Single(l => l.Group == "Perfiles" && l.Quantity == bar.Quantity && l.Detail.Contains("600", StringComparison.Ordinal));
        var sheet = new DrawingSheet("H1", bar.Id);
        var page = DrawingBuilder.Build(ctx, sheet);
        Assert.StartsWith("Acero", page.Title.Material, StringComparison.Ordinal);
        Assert.Equal((line.MassGrams!.Value / bar.Quantity).ToString("0.#", SpanishNumbers.Culture) + " g", page.Title.Mass);
        Assert.DoesNotContain(DrawingQuestions.Missing(m, sheet, ctx.Materials, ctx.Commercials), q => q.Field == DrawingQuestions.Material);
    }

    [Fact]
    public void A_tube_with_a_wall_thicker_than_its_radius_weighs_like_a_solid_bar()
    {
        var m = new MechanicsModel();
        var solid = new MechPart("P1", "Barra", PartKind.Stock) { MaterialId = "acero-1020-hr", Section = new StockSection(SectionShape.Rod, D: 10), Length = 100 };
        var tube = solid with { Id = "P2", Section = new StockSection(SectionShape.Tube, D: 10, Wall: 8) };
        m.Parts.AddRange([solid, tube]);
        var ctx = Context(m);
        Assert.Equal(DrawingBuilder.Mass(ctx, solid)!.Value, DrawingBuilder.Mass(ctx, tube)!.Value, 9);
    }
}
