using Unicomp.App.Tests.Theme;
using Unicomp.App.Views.Catalog.Logic;

namespace Unicomp.App.Tests.Views;

public sealed class GuideIndexTests
{
    [Fact]
    public void Lists_the_shipped_guides_that_place_a_component()
    {
        string guides = Path.Combine(NoLooseColorsTest.RepositoryRoot(), "guias");

        IReadOnlyList<string> led = GuideIndex.TitlesUsing(guides, "LED_5mm_Rojo");

        Assert.True(led.Count >= 2, string.Join("; ", led));
        Assert.Empty(GuideIndex.TitlesUsing(guides, "no-existe"));
        Assert.Empty(GuideIndex.TitlesUsing(Path.Combine(guides, "carpeta-que-no-existe"), "LED_5mm_Rojo"));
    }
}
