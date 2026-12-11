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
using Unicomp.Core.Serialization;
using Unicomp.Core.Tests.Cad;

namespace Unicomp.Core.Tests;

public partial class DrawingTests
{
    // ---------------- M3.4 sobre las piezas de la estación y las monedas ----------------

    [Fact]
    public void A_coin_node_drawing_places_its_four_views_inside_the_frame()
    {
        var m = Coins.Value.Mechanics;
        var node = m.Parts.First(p => p.Kind == PartKind.Imported && p.Group == "Estructura: nodos");
        var ctx = Context(m);
        var sheet = new DrawingSheet("H1", node.Id) { Fields = new TitleBlockFields { Number = "UC-N1", Author = "dlz" } };
        var page = DrawingBuilder.Build(ctx, sheet);
        Assert.Equal(4, page.Views.Count);
        Assert.Contains(page.Dimensions, d => d.AutoKey == "front:W");
        Assert.Contains(page.Dimensions, d => d.AutoKey == "top:T");
        Assert.Empty(page.Orphans);
        var (fx, fy, fw, fh) = SheetFormat.Frame(page.Paper);
        Assert.All(page.Views, v => Assert.True(v.Min.X >= fx && v.Max.X <= fx + fw && v.Min.Y >= fy + TitleBlock.Height && v.Max.Y <= fy + fh, v.Name));
    }

    [Fact]
    public void A_station_wall_drawing_has_its_dimensions_and_title_block()
    {
        var m = Station.Value.Mechanics;
        var wall = m.Parts.First(p => p.Kind == PartKind.Sheet && p.Name.StartsWith("Muro largo", StringComparison.Ordinal));
        var ctx = Context(m);
        var profile = wall.Profile!.Evaluate(StrengthChecks.Variables(m, wall));
        var (pmin, pmax) = profile.Bounds();
        var sheet = new DrawingSheet("H1", wall.Id) { Fields = new TitleBlockFields { Number = "UC-P1", Author = "dlz" } };
        var page = DrawingBuilder.Build(ctx, sheet);
        var w = page.Dimensions.Single(d => d.AutoKey == "front:W");
        Assert.Equal(pmax.X - pmin.X, w.Value, 2);
        Assert.Equal(pmax.Y - pmin.Y, page.Dimensions.Single(d => d.AutoKey == "front:H").Value, 2);
        // El espesor del cajetín es el de la pieza: el mismo que la cota de la planta y la masa.
        double real = StrengthChecks.RealThickness(m, wall);
        Assert.Equal(real, page.Dimensions.Single(d => d.AutoKey == "top:T").Value, 2);
        Assert.StartsWith(real.ToString("0.##", SpanishNumbers.Culture) + " mm", page.Title.Thickness, StringComparison.Ordinal);
        Assert.Equal(wall.Quantity.ToString(System.Globalization.CultureInfo.InvariantCulture), page.Title.Quantity);
        Assert.Equal("MDF", page.Title.Material.Split(' ')[0]);
        Assert.Equal("Corte láser", page.Title.Process);
        // Fija el acomodo del muro largo: el formato más pequeño (A4) a la mayor escala de ISO 5455 que cabe con la isométrica.
        Assert.Equal((PaperSize.A4, 0.5), (page.Paper, page.Scale));
        AssertFirstAngle(page);
        // Las ranuras de encaje van en una nota con su holgura.
        Assert.Contains(page.Content.Texts, t => t.Value.Contains("Ranuras de encaje", StringComparison.Ordinal));
        byte[] pdf = DrawingPdf.Write([page]);
        Assert.StartsWith("%PDF-1.4", Encoding.ASCII.GetString(pdf, 0, 8), StringComparison.Ordinal);
    }

    /// <summary>Primer diedro (ISO 5456-2) en la página compuesta: la planta debajo del alzado y con sus mismas x; la lateral izquierda a su derecha y con sus mismas y.</summary>
    private static void AssertFirstAngle(DrawingPage page)
    {
        var front = page.Views.Single(v => v.Name == "front");
        if (page.Views.FirstOrDefault(v => v.Name == "top") is { } top)
        {
            Assert.True(top.Max.Y < front.Min.Y, "la planta no va debajo del alzado");
            Assert.Equal(front.Origin.X, top.Origin.X, 6);
            Assert.Equal(front.Scale, top.Scale, 9);
        }
        if (page.Views.FirstOrDefault(v => v.Name is "left" or "section") is { } side)
        {
            Assert.True(side.Min.X > front.Max.X, "la lateral no va a la derecha del alzado");
            Assert.Equal(front.Origin.Y, side.Origin.Y, 6);
        }
    }

    [Fact]
    public void A_stock_drawing_dimensions_its_length_and_its_section()
    {
        var m = Station.Value.Mechanics;
        var mast = m.Parts.First(p => p.Kind == PartKind.Stock);
        var page = DrawingBuilder.Build(Context(m), new DrawingSheet("H1", mast.Id));
        Assert.Equal(["front", "section"], page.Views.Select(v => v.Name).Order(StringComparer.Ordinal));
        Assert.Contains(page.Dimensions, d => d.AutoKey == "front:W" && Math.Abs(d.Value - mast.Length) < 0.01);
        Assert.Contains(page.Dimensions, d => d.AutoKey == "front:H" && d.Text().StartsWith('Ø'));
        Assert.Equal(2, page.Dimensions.Count(d => d.Kind == DimensionKind.Diameter && d.View == "section"));
        AssertFirstAngle(page);
        // La sección A–A lleva su traza en el alzado (ISO 128-44): dos tramos gruesos en los extremos, sus flechas y dos letras A.
        var front = page.Views.Single(v => v.Name == "front");
        bool Near(double x, double y) => x > front.Min.X && x < front.Max.X + 12 && y > front.Min.Y - 10 && y < front.Max.Y + 10;
        Assert.Equal(2, page.Content.Texts.Count(t => t.Value == "A" && Near(t.X, t.Y)));
        Assert.Equal(2, page.Content.Polylines.Count(p => p.Layer == Layer.Visible && p.Vertices.Count == 2 && Math.Abs(p.Vertices[0].X - p.Vertices[1].X) < 1e-9 && Near(p.Vertices[0].X, p.Vertices[0].Y)
            && (p.Vertices.Max(v => v.Y) <= front.Min.Y + 1e-9 || p.Vertices.Min(v => v.Y) >= front.Max.Y - 1e-9)));
    }

    [OcctFact]
    public void A_modeled_drawing_reads_its_dimensions_from_the_sketch_and_the_extrusion()
    {
        var (ctx, part, s) = ModeledPlate();
        var page = DrawingBuilder.Build(ctx, new DrawingSheet("H1", "M1"));
        var dia = Assert.Single(page.Dimensions, d => d.Kind == DimensionKind.Diameter);
        Assert.Equal($"sk:{s}:K1", dia.AutoKey);
        Assert.Equal("Ø10", dia.Text());
        // La profundidad de la extrusión sale una vez, en la planta.
        Assert.Single(page.Dimensions, d => d.AutoKey!.StartsWith("ex:", StringComparison.Ordinal));
        Assert.Equal(40 * 30 * 6 - Math.PI * 25 * 6, DrawingBuilder.Mass(ctx, part)!.Value / 2.7 * 1000, 0);
    }

    [OcctFact]
    public void The_extrusion_depth_is_dimensioned_from_its_expression_at_the_profile()
    {
        // distance = «T*2» con T = 3 (el espesor de la instancia): la cota sale de la intención de diseño, 6, y no de la caja.
        var b = new PartBuilder { Context = new Unicomp.Core.Cad.PartContext([], Thickness: 3) };
        string s = b.Sketch(d => d.Rect(10, 5, 40, 30));
        b.Extrude(s, 0, ("distance", "T*2"));
        var result = b.Ok();
        var m = new MechanicsModel();
        m.PartDefinitions.Add(b.Part);
        var part = new MechPart("M1", "Placa", PartKind.Modeled) { DefinitionId = b.Part.Id, MaterialId = "al-6061-t6", NominalThickness = 3 };
        m.Parts.Add(part);
        var dims = PartViews.DesignDimensions(b.Part, result, m, part);
        var depth = Assert.Single(dims, d => d.Depth);
        Assert.Equal(6, depth.Value, 9);
        // Arranca en el perfil (su esquina en 10, 5), no en el origen del plano.
        Assert.Equal((10.0, 5.0, 0.0), (depth.A.X, depth.A.Y, depth.A.Z));
        var ctx = new DrawingContext { Model = m, Materials = MechanicsLibraryTests.Materials(), Commercials = MechanicsLibraryTests.Commercials(), Kernel = Kernel.Occt, Modeled = _ => result };
        var page = DrawingBuilder.Build(ctx, new DrawingSheet("H1", "M1"));
        Assert.Equal(6, Assert.Single(page.Dimensions, d => d.AutoKey!.StartsWith("ex:", StringComparison.Ordinal)).Value, 9);
    }

    [OcctFact]
    public void A_modeled_hole_dimension_is_anchored_to_its_sketch_circle()
    {
        var (ctx, part, s) = ModeledPlate();
        var page = DrawingBuilder.Build(ctx, new DrawingSheet("H1", "M1"));
        // En el alzado la circunferencia del agujero lleva el nombre de su entidad de boceto, no su posición.
        var names = PartViews.RoundNames(ctx, part, new DrawingSheet("H1", "M1"), PartViews.Build(ctx, part, new DrawingSheet("H1", "M1")));
        Assert.Contains(names["front"], n => n.Name.StartsWith(s + ".", StringComparison.Ordinal) && Math.Abs(n.R - 5) < 1e-9);
        Assert.NotNull(page);
    }

    // ---------------- M3.4: cotas automáticas, edición y huérfanas ----------------

    private static MechPart Plate(double width, params (double X, double Y)[] holes) => new("P1", "Placa", PartKind.Sheet)
    {
        MaterialId = "mdf", NominalThickness = 3, Process = Process.Laser, Finish = "Lijado",
        Profile = new SheetProfile
        {
            Paths = [new ProfilePath(Layer.Cut, true, [new(0, 0), new(width, 0), new(width, 50), new(0, 50)])],
            Circles = [.. holes.Select(h => new ProfileCircle(Layer.Cut, h.X, h.Y, 3))],
        },
    };

    private static (MechanicsModel, DrawingContext) PlateModel(MechPart part)
    {
        var m = new MechanicsModel();
        m.Parts.Add(part);
        return (m, Context(m));
    }

    [Fact]
    public void Automatic_dimensions_follow_the_part_and_edited_ones_survive_while_their_edge_exists()
    {
        var (m, ctx) = PlateModel(Plate(100, (20, 25), (80, 25)));
        var sheet = new DrawingSheet("H1", "P1");
        var page = DrawingBuilder.Build(ctx, sheet);
        Assert.Equal(100, page.Dimensions.Single(d => d.AutoKey == "front:W").Value, 9);
        Assert.Equal(50, page.Dimensions.Single(d => d.AutoKey == "front:H").Value, 9);
        Assert.Equal("2× Ø6", page.Dimensions.Single(d => d.Kind == DimensionKind.Diameter).Text());
        Assert.Equal([20.0, 80.0], page.Dimensions.Where(d => d.AutoKey!.StartsWith("front:x:", StringComparison.Ordinal)).Select(d => d.Value).Order());
        Assert.Equal(25, page.Dimensions.Single(d => d.AutoKey!.StartsWith("front:y:", StringComparison.Ordinal)).Value, 9);

        // El alumno mueve la cota del agujero de 80 y le pone tolerancia; borra el diámetro.
        var x80 = page.Dimensions.Single(d => d.AutoKey == "front:x:pc2");
        sheet = AutoDimensions.Move(sheet, x80, 30);
        sheet = AutoDimensions.SetTolerance(sheet, page.Dimensions.Single(d => d.AutoKey == "front:x:pc2"), "±0.1");
        sheet = AutoDimensions.Delete(sheet, page.Dimensions.Single(d => d.Kind == DimensionKind.Diameter));
        m.Sheets.Add(sheet);

        // La pieza se alarga a 120: la automática del ancho la sigue; la movida se queda en su sitio (el agujero no se movió).
        m.Parts[0] = Plate(120, (20, 25), (80, 25));
        page = DrawingBuilder.Build(ctx, sheet);
        Assert.Equal(120, page.Dimensions.Single(d => d.AutoKey == "front:W").Value, 9);
        var moved = page.Dimensions.Single(d => d.AutoKey == "front:x:pc2");
        Assert.True(moved.Manual);
        Assert.False(moved.Orphan);
        Assert.Equal(30, moved.Offset, 9);
        Assert.Equal("80 ±0,1", moved.Text());
        Assert.DoesNotContain(page.Dimensions, d => d.Kind == DimensionKind.Diameter);
        Assert.Empty(page.Orphans);

        // Se quita el agujero de 80: la cota movida queda huérfana, en rojo, y bloquea el plano.
        m.Parts[0] = Plate(120, (20, 25));
        page = DrawingBuilder.Build(ctx, sheet);
        Assert.True(page.Dimensions.Single(d => d.AutoKey == "front:x:pc2").Orphan);
        Assert.Single(page.Orphans);
        Assert.NotEmpty(page.Errors.Polylines);
        Assert.StartsWith("La cota 80 ±0,1 de la vista «Alzado»", page.Orphans[0], StringComparison.Ordinal);

        // Restaurar las automáticas devuelve el diámetro y quita la huérfana.
        sheet = AutoDimensions.RestoreAutomatic(sheet);
        page = DrawingBuilder.Build(ctx, sheet);
        Assert.Empty(page.Orphans);
        Assert.Equal("Ø6", page.Dimensions.Single(d => d.Kind == DimensionKind.Diameter).Text());
    }

    [Fact]
    public void A_touched_or_deleted_dimension_follows_its_hole_when_the_hole_moves()
    {
        var (m, ctx) = PlateModel(Plate(100, (20, 25), (80, 25)));
        var sheet = new DrawingSheet("H1", "P1");
        var page = DrawingBuilder.Build(ctx, sheet);
        // La cota del agujero 2 (el círculo 2 del perfil) con tolerancia, y el diámetro borrado.
        sheet = AutoDimensions.SetTolerance(sheet, page.Dimensions.Single(d => d.AutoKey == "front:x:pc2"), "±0.1");
        sheet = AutoDimensions.Delete(sheet, page.Dimensions.Single(d => d.Kind == DimensionKind.Diameter));
        Assert.Equal("front:dia:pc1", Assert.Single(sheet.Suppressed));

        // Un cambio paramétrico normal: el agujero pasa de 80 a 70. La cota lo sigue (vale 70, no queda huérfana) y el diámetro no vuelve.
        m.Parts[0] = Plate(100, (20, 25), (70, 25));
        page = DrawingBuilder.Build(ctx, sheet);
        var x = page.Dimensions.Single(d => d.AutoKey == "front:x:pc2");
        Assert.False(x.Orphan);
        Assert.Equal(70, x.Value, 9);
        Assert.Equal("70 ±0,1", x.Text());
        Assert.Empty(page.Orphans);
        Assert.DoesNotContain(page.Dimensions, d => d.Kind == DimensionKind.Diameter);
    }

    [Fact]
    public void A_dimension_dragged_to_the_other_side_stays_there_when_dragged_again()
    {
        var (m, ctx) = PlateModel(Plate(100, (20, 25), (80, 25)));
        var sheet = new DrawingSheet("H1", "P1");
        var page = DrawingBuilder.Build(ctx, sheet);
        foreach (string key in new[] { "front:W", "front:x:pc1" })
        {
            var d = page.Dimensions.Single(x => x.AutoKey == key);
            Assert.Equal("below", d.Side);
            // Arriba, a 20 mm; luego otra vez arriba, a 12: sigue arriba (antes volvía abajo, y la W nunca podía subir).
            sheet = AutoDimensions.Move(sheet, d, 20, "above");
            var up = DrawingBuilder.Build(ctx, sheet).Dimensions.Single(x => x.AutoKey == key);
            Assert.Equal(("above", 20.0), (up.Side, up.Offset));
            sheet = AutoDimensions.Move(sheet, up, 12);
            page = DrawingBuilder.Build(ctx, sheet);
            Assert.Equal(("above", 12.0), (page.Dimensions.Single(x => x.AutoKey == key).Side, page.Dimensions.Single(x => x.AutoKey == key).Offset));
        }
        // Las verticales, igual: la H a la izquierda y de vuelta.
        var h = page.Dimensions.Single(x => x.AutoKey == "front:H");
        sheet = AutoDimensions.Move(sheet, h, 15, "left");
        Assert.Equal("left", DrawingBuilder.Build(ctx, sheet).Dimensions.Single(x => x.AutoKey == "front:H").Side);
        Assert.Throws<ArgumentOutOfRangeException>(() => AutoDimensions.Move(sheet, h, 15, "arriba"));
        m.Sheets.Add(sheet);
        Assert.Null(m.SheetProblem());
    }

    [Fact]
    public void Changing_the_title_block_reuses_the_projected_views()
    {
        var (m, _) = PlateModel(Plate(100, (20, 25)));
        var cache = new ViewCache();
        var ctx = new DrawingContext { Model = m, Materials = MechanicsLibraryTests.Materials(), Commercials = MechanicsLibraryTests.Commercials(), Cache = cache };
        var sheet = new DrawingSheet("H1", "P1");
        var first = DrawingBuilder.Build(ctx, sheet);
        var second = DrawingBuilder.Build(ctx, sheet with { Fields = new TitleBlockFields { Title = "Otra", Author = "dlz" } });
        Assert.Equal(1, cache.Hits);
        Assert.Equal(first.Dimensions.Count, second.Dimensions.Count);
        // Otra pieza (más ancha) no sale de la caché.
        m.Parts[0] = Plate(120, (20, 25));
        Assert.Equal(120, DrawingBuilder.Build(ctx, sheet).Dimensions.Single(d => d.AutoKey == "front:W").Value, 9);
        Assert.Equal(1, cache.Hits);
    }

    [Theory]
    [InlineData(PaperSize.A4)]
    [InlineData(PaperSize.A3)]
    public void Many_notes_stay_inside_the_frame_and_off_the_views(PaperSize paper)
    {
        var (_, ctx) = PlateModel(Plate(100, (20, 25)));
        string notes = string.Join("\n", Enumerable.Range(1, 16).Select(i => $"Nota de prueba número {i}, con texto bastante largo para que ocupe casi todo el ancho de la franja de notas."));
        var page = DrawingBuilder.Build(ctx, new DrawingSheet("H1", "P1") { Paper = paper, Notes = notes, Roughness = 3.2 });
        var (fx, fy, fw, fh) = SheetFormat.Frame(page.Paper);
        var noteTexts = page.Content.Texts.Where(t => t.Value.Contains("Nota de prueba", StringComparison.Ordinal) || t.Value == "Notas").ToList();
        Assert.Equal(17, noteTexts.Count);
        Assert.All(noteTexts, t => Assert.True(t.Y > fy + 1 && t.Y < fy + fh && t.X >= fx, $"nota fuera del recuadro en ({t.X}, {t.Y})"));
        foreach (var v in page.Views)
            Assert.DoesNotContain(noteTexts, t => t.Y > v.Min.Y - 1 && t.Y < v.Max.Y + 1 && t.X > v.Min.X - 1 && t.X < v.Max.X + 1);
    }

    [Fact]
    public void A_dimension_on_a_view_that_is_turned_off_neither_shows_nor_blocks()
    {
        var (m, ctx) = PlateModel(Plate(100, (20, 25)));
        var sheet = ReadySheet("P1");
        var t = DrawingBuilder.Build(ctx, sheet).Dimensions.Single(d => d.AutoKey == "top:T");
        sheet = AutoDimensions.SetTolerance(sheet, t, "±0.05");
        sheet = AutoDimensions.Add(sheet, "top", DimensionKind.Horizontal, "ext:xmin", "ext:xmax");
        m.Sheets.Add(sheet);
        var lib = MechanicsLibraryTests.Materials();
        var off = sheet with { TopView = false };
        var page = DrawingBuilder.Build(ctx, off);
        Assert.DoesNotContain(page.Dimensions, d => d.View == "top");
        Assert.Empty(DrawingQuestions.Blockers(m, off, lib, MechanicsLibraryTests.Commercials(), page));
        // Al volver a encender la vista, vuelven.
        Assert.Equal(2, DrawingBuilder.Build(ctx, sheet).Dimensions.Count(d => d.View == "top" && d.Manual));
    }

    [Fact]
    public void Sheets_with_bad_values_are_refused_when_reading_montaje_json()
    {
        var (m, _) = PlateModel(Plate(100, (20, 25)));
        var a = new Assembly();
        a.Mechanics.Parts.Add(m.Parts[0]);
        a.Mechanics.Sheets.Add(new DrawingSheet("H1", "P1") { Scale = 0.5 });
        string json = AssemblyJson.Write(a);
        Assert.Equal(json, AssemblyJson.Write(AssemblyJson.Read(json)));
        foreach (var (from, to) in new[] { ("\"scale\": 0.5", "\"scale\": 0"), ("\"scale\": 0.5", "\"scale\": -2"), ("\"front\": \"z\"", "\"front\": \"q\""), ("\"partId\": \"P1\"", "\"partId\": \"P9\"") })
        {
            Assert.Contains(from, json, StringComparison.Ordinal);
            var ex = Assert.Throws<System.Text.Json.JsonException>(() => AssemblyJson.Read(json.Replace(from, to, StringComparison.Ordinal)));
            Assert.Contains("plano", ex.Message, StringComparison.Ordinal);
        }
        a.Mechanics.Sheets.Add(new DrawingSheet("H2", "P1"));
        Assert.Throws<System.Text.Json.JsonException>(() => AssemblyJson.Read(AssemblyJson.Write(a)));
        a.Mechanics.Sheets[1] = new DrawingSheet("H1", null);
        Assert.Throws<System.Text.Json.JsonException>(() => AssemblyJson.Read(AssemblyJson.Write(a)));
    }

    [Fact]
    public void A_manual_dimension_between_two_holes_is_kept_and_saved_in_montaje_json()
    {
        var (m, ctx) = PlateModel(Plate(100, (20, 25), (80, 25)));
        var sheet = AutoDimensions.Add(new DrawingSheet("H1", "P1"), "front", DimensionKind.Horizontal, ViewFeatures.CircleAnchor(20, 25, 3), ViewFeatures.CircleAnchor(80, 25, 3));
        sheet = sheet with { Dimensions = [sheet.Dimensions[0] with { Tolerance = "+0.1/0" }] };
        m.Sheets.Add(sheet);
        var page = DrawingBuilder.Build(ctx, sheet);
        var d = page.Dimensions.Single(x => x.Id == "D1");
        Assert.Equal(60, d.Value, 9);
        Assert.Equal("60 +0,1/0", d.Text());

        var a = new Assembly();
        a.Mechanics.Parts.Add(m.Parts[0]);
        a.Mechanics.Sheets.Add(sheet);
        string json = AssemblyJson.Write(a);
        var back = AssemblyJson.Read(json);
        Assert.Equal(json, AssemblyJson.Write(back));
        Assert.Equal(sheet.Dimensions[0].Anchors, back.Mechanics.Sheets[0].Dimensions[0].Anchors);
        Assert.Throws<System.Text.Json.JsonException>(() => AssemblyJson.Read(json.Replace("\"suppressed\": []", "\"suppressed\": null", StringComparison.Ordinal)));
    }

    [Fact]
    public void The_drawing_carries_no_personal_data_and_its_dxf_has_the_drawing_layers()
    {
        var (m, ctx) = PlateModel(Plate(100, (20, 25), (80, 25)));
        var sheet = new DrawingSheet("H1", "P1") { Fields = new TitleBlockFields { Title = "Placa", Number = "UC-P1", Author = "dlz" }, Roughness = 3.2 };
        var page = DrawingBuilder.Build(ctx, sheet);
        string pdf = Ascii(DrawingPdf.Write([page]));
        string dxf = DrawingPdf.Dxf(page);
        foreach (string personal in new[] { Environment.UserName, Environment.MachineName })
        {
            if (personal.Length < 3) continue;
            Assert.DoesNotContain(personal, pdf, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(personal, dxf, StringComparison.OrdinalIgnoreCase);
        }
        Assert.Contains("(dlz) Tj", pdf, StringComparison.Ordinal);
        Assert.Contains("(Ra 3,2  Lijado) Tj", pdf, StringComparison.Ordinal);
        foreach (string layer in new[] { "CONTORNO", "OCULTA", "EJES", "COTAS", "MARCO" }) Assert.Contains("\r\n  2\r\n" + layer + "\r\n", dxf, StringComparison.Ordinal);
        Assert.Contains("\r\n  6\r\nCENTER\r\n", dxf, StringComparison.Ordinal);
        Assert.Contains("\r\n  0\r\nSOLID\r\n", dxf, StringComparison.Ordinal);
        // Las circunferencias del agujero van como CIRCLE, en la capa del contorno.
        Assert.Contains("CIRCLE\r\n  8\r\nCONTORNO", dxf, StringComparison.Ordinal);
    }
}
