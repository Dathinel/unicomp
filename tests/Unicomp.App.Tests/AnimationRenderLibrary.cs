using Rodaje.Packages;
using Unicomp.App.Tests.Theme;
using Unicomp.Core.Catalog;

namespace Unicomp.App.Tests;

internal static class AnimationRenderLibrary
{
    public static string Directory => Path.Combine(NoLooseColorsTest.RepositoryRoot(), "dist", "paquetes", "biblioteca");

    public static ComponentCatalog Load()
    {
        var library = LibrarySet.Load(PackageLocations.Under(
            Path.Combine(Path.GetTempPath(), "uca3-biblioteca-" + Guid.NewGuid().ToString("N")), [Directory]));
        Assert.Empty(library.Errors);
        Assert.False(File.Exists(Path.Combine(Directory, "catalogo.json")));
        return library.Catalog;
    }
}
