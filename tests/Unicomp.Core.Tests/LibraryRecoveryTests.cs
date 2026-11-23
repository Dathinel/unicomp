using Rodaje.Packages;
using Unicomp.Core.Catalog;

namespace Unicomp.Core.Tests;

public sealed class LibraryRecoveryTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "unicomp-recuperacion-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { if (Directory.Exists(_root)) Directory.Delete(_root, true); }

    private static string Package(string root)
    {
        string path = Path.Combine(root, "mi-pieza");
        Directory.CreateDirectory(path);
        File.WriteAllText(Path.Combine(path, "paquete.json"), """
            {"formatVersion":1,"id":"mi-pieza","version":"1.0.0","kind":"content",
             "name":"Pieza","author":"","license":"CC-BY-4.0","apps":["unicomp"],
             "items":[{"id":"catalogo","kind":"component","name":"Pieza","file":"catalogo.json"}]}
            """);
        File.WriteAllText(Path.Combine(path, "catalogo.json"), CatalogJson.Write(new(3,
            [new("mi-pieza.caja", "Caja", "propios", "P", [], new(ElectricalModel.None), new(SymbolKind.Module))])));
        return path;
    }

    [Fact]
    public void H6_Cargar_biblioteca_recupera_instalacion_interrumpida()
    {
        var locations = PackageLocations.Under(_root);
        string target = Package(locations.Packages);
        string previous = Path.Combine(locations.Packages, ".anterior-0123456789ab-mi-pieza");
        Directory.Move(target, previous);
        Assert.Single(LibrarySet.Load(locations).Catalog.Components);
        Assert.True(Directory.Exists(target));
        Assert.False(Directory.Exists(previous));
        Assert.Single(LibrarySet.Load(locations).Catalog.Components);
    }

    [Fact]
    public void H6_Recuperacion_no_borra_anterior_si_catalogo_nuevo_esta_danado()
    {
        var locations = PackageLocations.Under(_root);
        string target = Package(locations.Packages);
        string previous = Path.Combine(locations.Packages, ".anterior-0123456789ab-mi-pieza");
        Directory.Move(target, previous);
        Package(locations.Packages);
        File.WriteAllText(Path.Combine(target, "catalogo.json"), "null");
        new LibraryPackages(locations).Installer.CleanUpLeftovers();
        Assert.Single(LibrarySet.Load(locations).Catalog.Components);
    }
}
