using System.Numerics;
using Unicomp.Core.Drawings;
using Unicomp.Core.Fabrication;
using Unicomp.Core.Mechanics;

namespace Unicomp.Core.Tests;

public partial class DrawingTests
{
    /// <summary>Aparta una sola pieza 5 m en +x: lo que hará el explosionado de C4 por el eje de su unión.</summary>
    private sealed class Pull(string partId) : IExplodedLayout
    {
        public Vector3 Offset(MechPart part, int copy) => part.Id == partId ? new Vector3(5000, 0, 0) : Vector3.Zero;
    }

    [Fact]
    public void The_station_assembly_drawing_has_a_parts_list_and_one_balloon_per_reference()
    {
        var m = Station.Value.Mechanics;
        var ctx = Context(m);
        var rows = AssemblyDrawing.PartsList(ctx);
        Assert.Equal(m.Parts.Count(p => !(p.Kind == PartKind.Commercial && p.DefinitionId is not null)) + m.Parts.Where(p => p.Kind == PartKind.Commercial && p.DefinitionId is not null).Select(p => p.DefinitionId).Distinct().Count(), rows.Count);
        Assert.Equal(m.Parts.Sum(p => p.Quantity), rows.Sum(r => r.Quantity));
        Assert.Equal(Enumerable.Range(1, rows.Count), rows.Select(r => r.Number));

        var page = DrawingBuilder.Build(ctx, new DrawingSheet("H9", null));
        Assert.Equal("Plano de conjunto", page.Title.DocumentType);
        // Un globo de Ø10 por referencia con geometría, con su número dentro.
        int balloons = page.Content.Circles.Count(c => c.Layer == Layer.Thin && Math.Abs(c.R - AssemblyDrawing.BalloonRadius) < 1e-9);
        Assert.Equal(rows.Count(r => r.PartIds.Any(id => PartViews.Mesh(ctx, m.Parts.First(p => p.Id == id)) is not null)), balloons);
        foreach (var h in new[] { "N.º", "Cant.", "Nombre", "Material o norma", "Designación" }) Assert.Contains(page.Content.Texts, t => t.Value == h);
        var (fx, fy, fw, fh) = SheetFormat.Frame(page.Paper);
        var v = Assert.Single(page.Views);
        Assert.True(v.Min.X >= fx && v.Max.X <= fx + fw && v.Min.Y >= fy && v.Max.Y <= fy + fh, $"{page.Paper} {page.Scale} {v}");
        // Ni la vista ni los globos pisan la lista de piezas ni el cajetín, y los globos quedan dentro del recuadro.
        double tx0 = fx + fw - TitleBlock.Width, ty1 = fy + TitleBlock.Height + AssemblyDrawing.RowHeight * (rows.Count + 1);
        bool InTable(double x0, double y0, double x1, double y1) => x1 > tx0 && x0 < fx + fw && y0 < ty1 && y1 > fy;
        Assert.False(InTable(v.Min.X, v.Min.Y, v.Max.X, v.Max.Y), $"la vista {v} pisa la lista de piezas");
        foreach (var c in page.Content.Circles.Where(c => c.Layer == Layer.Thin && Math.Abs(c.R - AssemblyDrawing.BalloonRadius) < 1e-9))
        {
            Assert.True(c.X - c.R >= fx && c.X + c.R <= fx + fw && c.Y - c.R >= fy && c.Y + c.R <= fy + fh, $"globo fuera del recuadro en ({c.X}, {c.Y})");
            Assert.False(InTable(c.X - c.R, c.Y - c.R, c.X + c.R, c.Y + c.R), $"globo sobre la lista de piezas en ({c.X}, {c.Y})");
        }

        // Contra la interfaz del explosionado: apartar una pieza agranda la isométrica.
        var wide = AssemblyDrawing.Build(ctx, new DrawingSheet("H9", null) { Scale = page.Scale, Paper = page.Paper }, new Pull(m.Parts.First(p => p.Kind == PartKind.Sheet).Id));
        Assert.True(wide.Views[0].Max.X - wide.Views[0].Min.X > v.Max.X - v.Min.X + 1000 * page.Scale);
    }
}
