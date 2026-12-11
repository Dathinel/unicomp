// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.IO.Compression;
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
    [InlineData(false, "ejecutable")]
    [InlineData(false, "modulo")]
    [InlineData(false, "manifiesto")]
    [InlineData(false, "tamano")]
    [InlineData(false, "ruta")]
    [InlineData(false, "glb")]
    [InlineData(true, "ejecutable")]
    [InlineData(true, "modulo")]
    [InlineData(true, "manifiesto")]
    [InlineData(true, "tamano")]
    [InlineData(true, "ruta")]
    [InlineData(true, "glb")]
    public void R6_Copia_rechazada_al_instalar_se_descarta_con_aviso(bool previous, string damage)
    {
        string source = Package(Path.Combine(_root, "fuente"));
        switch (damage)
        {
            case "ejecutable": File.WriteAllText(Path.Combine(source, "intruso.exe"), "no ejecutar"); break;
            case "modulo":
                string manifest = Path.Combine(source, "paquete.json");
                File.WriteAllText(manifest, File.ReadAllText(manifest)
                    .Replace("\"kind\":\"content\"", "\"kind\":\"module\",\"module\":{\"entry\":\"catalogo.json\",\"protocol\":1,\"functions\":[]}", StringComparison.Ordinal));
                break;
            case "manifiesto": Damage(source, "manifiesto"); break;
            case "tamano":
                using (var file = File.Create(Path.Combine(source, "grande.txt"))) file.SetLength(LibraryPackages.MaxBytes + 1);
                break;
            case "ruta": File.WriteAllText(Path.Combine(source, " inseguro.txt"), "ruta prohibida"); break;
            case "glb": BrokenModel(source); break;
        }
        if (damage != "manifiesto")
            Assert.True(ManifestReader.ReadFile(Path.Combine(source, "paquete.json"), options: LibrarySet.ReadOptions).IsValid);
        string archive = Path.Combine(_root, "rechazado.paquete");
        ZipFile.CreateFromDirectory(source, archive);
        var locations = PackageLocations.Under(Path.Combine(_root, "datos"));
        var client = new LibraryPackages(locations);
        Assert.Throws<PackageInstallException>(() => client.InstallFile(archive));
        string root = previous && damage == "modulo" ? locations.Modules : locations.Packages;
        Directory.CreateDirectory(root);
        string staging = Path.Combine(root, previous ? ".anterior-0123456789ab-mi-pieza" : ".instalando-0123456789ab");
        Directory.Move(source, staging);

        var recovered = LibrarySet.Load(locations);

        Assert.Empty(recovered.Catalog.Components);
        Assert.False(Directory.Exists(staging));
        Assert.False(Directory.Exists(Path.Combine(locations.Packages, "mi-pieza")));
        Assert.False(Directory.Exists(Path.Combine(locations.Modules, "mi-pieza")));
        Assert.Contains(recovered.Errors, e => e.Contains("descart", StringComparison.OrdinalIgnoreCase));
        Assert.Empty(LibrarySet.Load(locations).Catalog.Components);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void R6_Descarta_respaldo_con_GLB_que_la_instalacion_rechaza(bool brokenTarget)
    {
        var locations = PackageLocations.Under(_root);
        string target = Package(locations.Packages);
        var catalog = CatalogJson.ReadFile(Path.Combine(target, "catalogo.json"));
        File.WriteAllText(Path.Combine(target, "catalogo.json"), CatalogJson.Write(catalog with
        {
            Components = [catalog.Components[0] with { File = "modelo.glb" }],
        }));
        File.WriteAllBytes(Path.Combine(target, "modelo.glb"), [1, 2, 3]);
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

        Assert.Empty(recovered.Catalog.Components);
        Assert.Contains(recovered.Errors, e => e.Contains("descartó", StringComparison.Ordinal) && e.Contains("GLB", StringComparison.Ordinal));
        Assert.False(Directory.Exists(previous));
        Assert.False(Directory.Exists(staging));
        Assert.Empty(LibrarySet.Load(locations).Catalog.Components);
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
    public void R6_Recupera_respaldo_valido_pero_descarta_extraccion_sin_verificacion(bool installing, string damage)
    {
        var locations = PackageLocations.Under(_root);
        string target = Package(locations.Packages);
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

        var recovered = LibrarySet.Load(locations);
        if (installing)
        {
            Assert.Empty(recovered.Catalog.Components);
            Assert.Contains(recovered.Errors, e => e.Contains("verificación", StringComparison.Ordinal));
            Assert.Empty(LibrarySet.Load(locations).Catalog.Components);
        }
        else
        {
            Assert.Equal("mi-pieza.caja", Assert.Single(recovered.Catalog.Components).Id);
            Assert.Empty(recovered.Errors);
            Assert.Equal(catalog, File.ReadAllBytes(Path.Combine(target, "catalogo.json")));
            Assert.Equal(manifest, File.ReadAllBytes(Path.Combine(target, "paquete.json")));
            Assert.Single(LibrarySet.Load(locations).Catalog.Components);
        }
        Assert.False(Directory.Exists(leftover));
        Assert.DoesNotContain(Directory.GetDirectories(locations.Packages), d => Path.GetFileName(d).StartsWith('.'));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void R6_Extraccion_sin_hash_verificable_no_se_activa_ni_reemplaza_destino(bool installed)
    {
        string source = Package(Path.Combine(_root, "fuente"));
        string archive = Path.Combine(_root, "prueba.paquete");
        ZipFile.CreateFromDirectory(source, archive);
        var locations = PackageLocations.Under(Path.Combine(_root, "datos"));
        var client = new LibraryPackages(locations);
        if (installed) client.InstallFile(archive, PackageInstaller.ComputeSha256(archive));
        Assert.Throws<PackageInstallException>(() => client.InstallFile(archive, new string('0', 64)));
        Directory.CreateDirectory(locations.Packages);
        string staging = Path.Combine(locations.Packages, ".instalando-0123456789ab");
        Directory.Move(source, staging);
        var recovered = LibrarySet.Load(locations);
        Assert.Equal(installed ? 1 : 0, recovered.Catalog.Components.Count);
        Assert.Contains(recovered.Errors, e => e.Contains("descartó", StringComparison.Ordinal) && e.Contains("verificación", StringComparison.Ordinal));
        Assert.False(Directory.Exists(staging));
        Assert.Equal(installed ? 1 : 0, LibrarySet.Load(locations).Catalog.Components.Count);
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
