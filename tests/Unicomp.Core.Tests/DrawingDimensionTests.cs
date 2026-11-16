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
        var sheet = new DrawingSheet("H1", wall.Id) { Fields = new TitleBlockFields { Number = "UC-P1", Author = "dlz" }, MeasuredThickness = 3.05 };
        var page = DrawingBuilder.Build(ctx, sheet);
        var w = page.Dimensions.Single(d => d.AutoKey == "front:W");
        Assert.Equal(pmax.X - pmin.X, w.Value, 2);
        Assert.Equal(pmax.Y - pmin.Y, page.Dimensions.Single(d => d.AutoKey == "front:H").Value, 2);
        Assert.Equal(3, page.Dimensions.Single(d => d.AutoKey == "top:T").Value, 2);
        Assert.Equal("MDF", page.Title.Material.Split(' ')[0]);
        Assert.Contains("3,05 mm", page.Title.Thickness, StringComparison.Ordinal);
        Assert.Equal("Corte láser", page.Title.Process);
        Assert.True(page.Scale is 1 or 0.5);
        // Las ranuras de encaje van en una nota con su holgura.
        Assert.Contains(page.Content.Texts, t => t.Value.Contains("Ranuras de encaje", StringComparison.Ordinal));
        byte[] pdf = DrawingPdf.Write([page]);
        Assert.StartsWith("%PDF-1.4", Encoding.ASCII.GetString(pdf, 0, 8), StringComparison.Ordinal);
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
        var x80 = page.Dimensions.Single(d => d.AutoKey == "front:x:80");
        sheet = AutoDimensions.Move(sheet, x80, 30);
        sheet = AutoDimensions.SetTolerance(sheet, page.Dimensions.Single(d => d.AutoKey == "front:x:80"), "±0.1");
        sheet = AutoDimensions.Delete(sheet, page.Dimensions.Single(d => d.Kind == DimensionKind.Diameter));
        m.Sheets.Add(sheet);

        // La pieza se alarga a 120: la automática del ancho la sigue; la movida se queda en su sitio (el agujero no se movió).
        m.Parts[0] = Plate(120, (20, 25), (80, 25));
        page = DrawingBuilder.Build(ctx, sheet);
        Assert.Equal(120, page.Dimensions.Single(d => d.AutoKey == "front:W").Value, 9);
        var moved = page.Dimensions.Single(d => d.AutoKey == "front:x:80");
        Assert.True(moved.Manual);
        Assert.False(moved.Orphan);
        Assert.Equal(30, moved.Offset, 9);
        Assert.Equal("80 ±0,1", moved.Text());
        Assert.DoesNotContain(page.Dimensions, d => d.Kind == DimensionKind.Diameter);
        Assert.Empty(page.Orphans);

        // Se quita el agujero de 80: la cota movida queda huérfana, en rojo, y bloquea el plano.
        m.Parts[0] = Plate(120, (20, 25));
        page = DrawingBuilder.Build(ctx, sheet);
        Assert.True(page.Dimensions.Single(d => d.AutoKey == "front:x:80").Orphan);
        Assert.Single(page.Orphans);
        Assert.NotEmpty(page.Errors.Polylines);
        Assert.StartsWith("Cota front:x:80", page.Orphans[0], StringComparison.Ordinal);

        // Restaurar las automáticas devuelve el diámetro y quita la huérfana.
        sheet = AutoDimensions.RestoreAutomatic(sheet);
        page = DrawingBuilder.Build(ctx, sheet);
        Assert.Empty(page.Orphans);
        Assert.Equal("Ø6", page.Dimensions.Single(d => d.Kind == DimensionKind.Diameter).Text());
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
