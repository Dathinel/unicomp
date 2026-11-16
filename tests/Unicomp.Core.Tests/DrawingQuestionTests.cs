using Unicomp.Core.Drawings;
using Unicomp.Core.Mechanics;

namespace Unicomp.Core.Tests;

public partial class DrawingTests
{
    // ---------------- M3.7: antes de exportar ----------------

    [Fact]
    public void Exporting_without_material_asks_for_it_and_with_everything_filled_it_asks_nothing()
    {
        var part = Plate(100, (20, 25)) with { MaterialId = null, Finish = "" };
        var (m, ctx) = PlateModel(part);
        var lib = MechanicsLibraryTests.Materials();
        m.Sheets.Add(new DrawingSheet("H1", "P1"));
        var q = DrawingQuestions.Missing(m, m.Sheets[0], lib);
        Assert.Equal([DrawingQuestions.Material, DrawingQuestions.Thickness, DrawingQuestions.Finish, DrawingQuestions.Quantity, DrawingQuestions.Tolerance, DrawingQuestions.Title, DrawingQuestions.Number, DrawingQuestions.Author], q.Select(x => x.Field));
        Assert.Equal("3", q.Single(x => x.Field == DrawingQuestions.Thickness).Proposed);
        Assert.Equal("ISO 2768-m", q.Single(x => x.Field == DrawingQuestions.Tolerance).Proposed);
        // El alias no se propone desde el perfil del equipo.
        Assert.Equal("", q.Single(x => x.Field == DrawingQuestions.Author).Proposed);
        Assert.NotEmpty(DrawingQuestions.Blockers(m, m.Sheets[0], lib, null));

        var errors = DrawingQuestions.Apply(m, "H1", new Dictionary<string, string>
        {
            [DrawingQuestions.Material] = "mdf", [DrawingQuestions.Thickness] = "3,05", [DrawingQuestions.Finish] = "Lijado", [DrawingQuestions.Quantity] = "2",
            [DrawingQuestions.Tolerance] = "ISO 2768-m", [DrawingQuestions.Title] = "Placa", [DrawingQuestions.Number] = "UC-P1", [DrawingQuestions.Author] = "dlz",
        }, lib);
        Assert.Empty(errors);
        Assert.Empty(DrawingQuestions.Missing(m, m.Sheets[0], lib));
        Assert.Empty(DrawingQuestions.Blockers(m, m.Sheets[0], lib, DrawingBuilder.Build(ctx, m.Sheets[0])));
        Assert.Equal("mdf", m.Parts[0].MaterialId);
        Assert.Equal(3.05, m.Sheets[0].MeasuredThickness);
        Assert.Equal(2, m.Sheets[0].Quantity);

        Assert.Single(DrawingQuestions.Apply(m, "H1", new Dictionary<string, string> { [DrawingQuestions.Quantity] = "dos" }, lib));
        Assert.Single(DrawingQuestions.Apply(m, "H1", new Dictionary<string, string> { [DrawingQuestions.Material] = "unobtanio" }, lib));
    }

    [Fact]
    public void An_orphan_dimension_blocks_the_export_with_its_reason()
    {
        var (m, ctx) = PlateModel(Plate(100, (20, 25), (80, 25)));
        var sheet = new DrawingSheet("H1", "P1")
        {
            Fields = new TitleBlockFields { Title = "Placa", Number = "UC-P1", Author = "dlz" }, MeasuredThickness = 3, Quantity = 1, GeneralTolerance = "ISO 2768-m",
        };
        sheet = AutoDimensions.Add(sheet, "front", DimensionKind.Diameter, ViewFeatures.CircleAnchor(80, 25, 3));
        m.Sheets.Add(sheet);
        var lib = MechanicsLibraryTests.Materials();
        Assert.Empty(DrawingQuestions.Blockers(m, sheet, lib, DrawingBuilder.Build(ctx, sheet)));
        m.Parts[0] = Plate(100, (20, 25));
        var blockers = DrawingQuestions.Blockers(m, sheet, lib, DrawingBuilder.Build(ctx, sheet));
        Assert.StartsWith("Cota D1", Assert.Single(blockers), StringComparison.Ordinal);
    }
}
