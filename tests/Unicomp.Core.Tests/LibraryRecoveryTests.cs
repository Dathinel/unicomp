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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void R4_Recupera_respaldo_con_GLB_danado_si_destino_falta_o_esta_danado(bool brokenTarget)
    {
        var locations = PackageLocations.Under(_root);
        string target = Package(locations.Packages);
        var catalog = CatalogJson.ReadFile(Path.Combine(target, "catalogo.json"));
        File.WriteAllText(Path.Combine(target, "catalogo.json"), CatalogJson.Write(catalog with
        {
            Components = [catalog.Components[0] with { File = "modelo.glb" }],
        }));
        File.WriteAllBytes(Path.Combine(target, "modelo.glb"), [1, 2, 3]);
        byte[] previousCatalog = File.ReadAllBytes(Path.Combine(target, "catalogo.json"));
        string previous = Path.Combine(locations.Packages, ".anterior-0123456789ab-mi-pieza");
        Directory.Move(target, previous);
        string staging = Path.Combine(locations.Packages, ".instalando-0123456789ab");
        Directory.CreateDirectory(staging);
        File.WriteAllText(Path.Combine(staging, "incompleto.txt"), "corte");
        if (brokenTarget)
        {
            Package(locations.Packages);
            File.WriteAllText(Path.Combine(target, "catalogo.json"), "null");
        }

        var recovered = LibrarySet.Load(locations);

        Assert.Null(Assert.Single(recovered.Catalog.Components).File);
        Assert.Contains(recovered.Errors, e => e.Contains("mi-pieza.caja", StringComparison.Ordinal) && e.Contains("caja", StringComparison.Ordinal));
        Assert.Equal(previousCatalog, File.ReadAllBytes(Path.Combine(target, "catalogo.json")));
        Assert.False(Directory.Exists(previous));
        Assert.False(Directory.Exists(staging));
        Assert.Single(LibrarySet.Load(locations).Catalog.Components);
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

    [Theory]
    [InlineData(false, "null")]
    [InlineData(false, "json")]
    [InlineData(false, "segundo")]
    [InlineData(false, "manifiesto")]
    [InlineData(true, "null")]
    [InlineData(true, "json")]
    [InlineData(true, "segundo")]
    [InlineData(true, "manifiesto")]
    public void R5_Conserva_destino_legible_con_GLB_danado_frente_a_resto_ilegible(bool installing, string damage)
    {
        var locations = PackageLocations.Under(_root);
        string target = Package(locations.Packages);
        Damage(target, damage);
        string leftover = Path.Combine(locations.Packages, installing ? ".instalando-0123456789ab" : ".anterior-0123456789ab-mi-pieza");
        Directory.Move(target, leftover);
        Package(locations.Packages);
        BrokenModel(target);
        byte[] catalog = File.ReadAllBytes(Path.Combine(target, "catalogo.json"));
        byte[] manifest = File.ReadAllBytes(Path.Combine(target, "paquete.json"));

        AssertRecovered(locations, target, catalog, manifest);
        Assert.False(Directory.Exists(leftover));
    }

    [Theory]
    [InlineData(false, "ausente")]
    [InlineData(false, "null")]
    [InlineData(false, "json")]
    [InlineData(false, "segundo")]
    [InlineData(false, "manifiesto")]
    [InlineData(true, "ausente")]
    [InlineData(true, "null")]
    [InlineData(true, "json")]
    [InlineData(true, "segundo")]
    [InlineData(true, "manifiesto")]
    public void R5_Recupera_unica_copia_legible_incluso_desde_instalando(bool installing, string damage)
    {
        var locations = PackageLocations.Under(_root);
        string target = Package(locations.Packages);
        BrokenModel(target);
        byte[] catalog = File.ReadAllBytes(Path.Combine(target, "catalogo.json"));
        byte[] manifest = File.ReadAllBytes(Path.Combine(target, "paquete.json"));
        string leftover = Path.Combine(locations.Packages, installing ? ".instalando-0123456789ab" : ".anterior-0123456789ab-mi-pieza");
        Directory.Move(target, leftover);
        if (installing)
        {
            Package(locations.Packages);
            Damage(target, "null");
            Directory.Move(target, Path.Combine(locations.Packages, ".anterior-0123456789ab-mi-pieza"));
        }
        if (damage != "ausente")
        {
            Package(locations.Packages);
            Damage(target, damage);
        }

        AssertRecovered(locations, target, catalog, manifest);
        Assert.False(Directory.Exists(leftover));
        Assert.Equal([target], Directory.GetDirectories(locations.Packages));
    }

    private static void BrokenModel(string directory)
    {
        string path = Path.Combine(directory, "catalogo.json");
        var catalog = CatalogJson.ReadFile(path);
        File.WriteAllText(path, CatalogJson.Write(catalog with { Components = [catalog.Components[0] with { File = "modelo.glb" }] }));
        File.WriteAllBytes(Path.Combine(directory, "modelo.glb"), [1, 2, 3]);
    }

    private static void Damage(string directory, string damage)
    {
        string manifest = Path.Combine(directory, "paquete.json");
        if (damage == "segundo")
        {
            File.WriteAllText(manifest, File.ReadAllText(manifest).Replace("\"items\":[", "\"items\":[{\"id\":\"otro\",\"kind\":\"component\",\"name\":\"Otro\",\"file\":\"valido.json\"},", StringComparison.Ordinal));
            File.WriteAllText(Path.Combine(directory, "valido.json"), CatalogJson.Write(new(3, [])));
        }
        File.WriteAllText(Path.Combine(directory, damage == "manifiesto" ? "paquete.json" : "catalogo.json"), damage == "json" ? "{" : "null");
    }

    private static void AssertRecovered(PackageLocations locations, string target, byte[] catalog, byte[] manifest)
    {
        for (int load = 0; load < 2; load++)
        {
            var recovered = LibrarySet.Load(locations);
            var part = Assert.Single(recovered.Catalog.Components);
            Assert.Equal("mi-pieza.caja", part.Id);
            Assert.Null(part.File);
            Assert.Contains(recovered.Errors, e => e.Contains("mi-pieza.caja", StringComparison.Ordinal) && e.Contains("caja", StringComparison.Ordinal));
            Assert.Equal(catalog, File.ReadAllBytes(Path.Combine(target, "catalogo.json")));
            Assert.Equal(manifest, File.ReadAllBytes(Path.Combine(target, "paquete.json")));
        }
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
