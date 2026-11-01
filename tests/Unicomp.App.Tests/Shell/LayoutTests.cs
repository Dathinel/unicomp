using Unicomp.App.Shell;

namespace Unicomp.App.Tests.Shell;

/// <summary>Disposición de la ventana (diseno.md §2): paneles laterales que ceden y banco por proporción.</summary>
public sealed class LayoutTests
{
    [Theory]
    [InlineData(1440, 280, 320)]
    [InlineData(1000, 200, 312)]
    [InlineData(928, 200, 240)]
    [InlineData(927, 280, 0)]
    [InlineData(700, 216, 0)]
    [InlineData(684, 200, 0)]
    [InlineData(683, 0, 0)]
    public void Side_panels_yield_catalog_first_and_the_center_keeps_480(double width, double catalog, double rightPanel)
    {
        var actual = SidePanelLayout.Fit(width, 280, 320);
        Assert.Equal((catalog, rightPanel), actual);
        double center = width - actual.Catalog - actual.RightPanel - (actual.Catalog > 0 ? 4 : 0) - (actual.RightPanel > 0 ? 4 : 0);
        Assert.True(center >= SidePanelLayout.MinCenter || (actual.Catalog == 0 && actual.RightPanel == 0), $"centro {center}");
    }

    [Fact]
    public void Narrowing_does_not_change_the_preferred_widths()
    {
        double catalog = 410, right = 480;
        foreach (double width in new double[] { 1400, 1000, 700, 500, 684, 928, 1400 })
        {
            SidePanelLayout.Fit(width, catalog, right);
        }

        Assert.Equal((410d, 480d), SidePanelLayout.Fit(1400, catalog, right));
    }

    [Theory]
    [InlineData(0, 320, 0, 320)]
    [InlineData(280, 0, 280, 0)]
    [InlineData(0, 0, 0, 0)]
    public void A_panel_folded_by_the_person_stays_folded(double catalog, double right, double expectedCatalog, double expectedRight)
    {
        Assert.Equal((expectedCatalog, expectedRight), SidePanelLayout.Fit(1440, catalog, right));
    }

    [Fact]
    public void Bench_height_follows_the_share_and_the_share_survives_a_round_trip()
    {
        Assert.Equal(225, BenchLayout.Height(0.25, 900, 100));
        Assert.Equal(0.25, BenchLayout.ShareOf(225, 900));
        // Nunca deja al lienzo por debajo de su mínimo ni baja del alto mínimo del banco.
        Assert.Equal(700 - 100 - BenchLayout.MinCenter, BenchLayout.Height(0.6, 700, 100));
        Assert.Equal(BenchLayout.MinHeight, BenchLayout.Height(0.1, 500, 100));
        Assert.Equal(0.25, BenchLayout.Normalize(double.NaN));
        Assert.Equal(BenchLayout.MaxShare, BenchLayout.Normalize(2));
    }
}
