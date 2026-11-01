using Unicomp.App.Views.Canvas.Logic;

namespace Unicomp.App.Tests.Views;

/// <summary>Fallo 3 del repaso con ratón: el esquema se centra y se encuadra al abrirlo, sin ampliar más que el zoom de fábrica.</summary>
public sealed class SchematicFitTests
{
    [Fact]
    public void A_small_circuit_is_centered_at_the_default_zoom()
    {
        var (zoom, panX, panY) = SchematicFit.Compute(0, 0, 12, 8, 800, 600);

        Assert.Equal(SchematicFit.DefaultZoom, zoom);
        Assert.Equal(400, 6 * zoom + panX);
        Assert.Equal(300, 4 * zoom + panY);
    }

    [Fact]
    public void A_wide_circuit_shrinks_until_it_fits_with_its_margin()
    {
        var (zoom, panX, _) = SchematicFit.Compute(0, 0, 100, 10, 800, 600);

        Assert.True(zoom < SchematicFit.DefaultZoom && zoom >= SchematicFit.MinZoom);
        Assert.True((100 + 2 * SchematicFit.Margin) * zoom <= 800 + 0.01f);
        Assert.True(panX >= SchematicFit.Margin * zoom - 0.01f);
    }

    [Fact]
    public void A_tiny_viewer_never_goes_under_the_minimum_zoom() =>
        Assert.Equal(SchematicFit.MinZoom, SchematicFit.Compute(0, 0, 100, 100, 50, 50).Zoom);
}
