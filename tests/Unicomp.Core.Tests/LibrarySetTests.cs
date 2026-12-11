// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Catalog;
using Unicomp.Core.Serialization;
using System.IO.Compression;
using System.Text;
using Rodaje.Packages;
using Rodaje.Packages.Download;
using Rodaje.TestServer;
using Unicomp.Core.Editor;

namespace Unicomp.Core.Tests;

public sealed class LibrarySetTests : IDisposable
{
    [Cad.OcctFact]
    public void Arbol_y_BREP_de_pieza_real_regeneran_despues_de_instalar()
    {
        var builder = new Cad.PartBuilder();
        builder.Extrude(builder.Sketch(s => s.Rect(0, 0, 20, 10)), 3);
        var result = builder.Ok();
        var kernel = Cad.Kernel.Occt;
        var a = PackageLocations.Under(Path.Combine(_root, "cad-a"));
        var b = PackageLocations.Under(Path.Combine(_root, "cad-b"));
        byte[] png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+aJ6kAAAAASUVORK5CYII=");
        var directory = OwnParts.Save(a.Own, "placa-prueba", builder.Part, kernel.Mesh(result.Body!.Shape), kernel.SaveBrep(result.Body.Shape), png);
        var archive = Path.Combine(_root, "placa.paquete");
        OwnParts.Export(directory, archive);
        var installed = new LibraryPackages(b).InstallFile(archive).Package;
        var document = AssemblyJson.Read(File.ReadAllText(Path.Combine(installed.Directory, "pieza.json")));
        var part = Assert.Single(document.Mechanics.PartDefinitions);
        var back = new Unicomp.Core.Cad.PartRegenerator(kernel, new Unicomp.Core.Cad.PartCache()).Regenerate(part, new([]));
        Assert.False(back.Blocks);
        Assert.Equal(600, kernel.MassProperties(back.Body!.Shape).Volume, 6);
        using var cached = kernel.LoadBrep(File.ReadAllBytes(Path.Combine(installed.Directory, "cache.brep")));
        Assert.Equal(600, kernel.MassProperties(cached).Volume, 6);
        Assert.Equal(png, File.ReadAllBytes(Path.Combine(installed.Directory, "miniatura.png")));
    }

    [Fact]
    public void Los_ocho_paquetes_oficiales_cargan_sin_catalogo_monolitico()
    {
        var library = LibrarySet.Load(PackageLocations.Under(Path.Combine(_root, "datos"),
            [Path.Combine(StudentTestSupport.Root, "dist", "paquetes", "biblioteca")]));
        Assert.Empty(library.Errors);
        Assert.Equal(8, library.Scan.Packages.Count);
        Assert.Equal(246, library.Catalog.Components.Count);
        Assert.All(library.Catalog.Components, part => { Assert.NotNull(part.Source); Assert.NotNull(part.File); });
    }
    [Fact]
    public void Pieza_propia_viaja_entre_dos_carpetas_y_exporta_bytes_identicos()
    {
        var a = PackageLocations.Under(Path.Combine(_root, "a"));
        var b = PackageLocations.Under(Path.Combine(_root, "b"));
        var mesh = new Unicomp.Core.Cad.Kernel.SolidMesh([0, 0, 0, 10, 0, 0, 0, 10, 0], [0, 0, 1, 0, 0, 1, 0, 0, 1], [0, 1, 2], [1]);
        var directory = OwnParts.Save(a.Own, "mi-pieza", new Unicomp.Core.Cad.PartDefinition { Name = "Mi pieza" }, mesh, [1, 2, 3], [4, 5, 6]);
        var own = Assert.Single(LibrarySet.Load(a).Catalog.Components);
        Assert.Equal(PackageOrigin.Own, own.Source!.Origin);
        var archive = Path.Combine(_root, "a.paquete");
        var second = Path.Combine(_root, "b.paquete");
        OwnParts.Export(directory, archive);
        OwnParts.Export(directory, second);
        Assert.Equal(File.ReadAllBytes(archive), File.ReadAllBytes(second));
        new LibraryPackages(b).InstallFile(archive);
        var installed = Assert.Single(LibrarySet.Load(b).Catalog.Components);
        Assert.Equal(own.Id, installed.Id);
        var model = Unicomp.Core.Geometry.GlbReader.Read(installed.File!);
        Assert.Single(model.Meshes);
        Assert.True(File.Exists(Path.Combine(b.Packages, "mi-pieza", "pieza.json")));
        Assert.Equal("", ManifestReader.ReadFile(Path.Combine(directory, "paquete.json"), options: LibrarySet.ReadOptions).Manifest!.Author);
    }
    private readonly string _root = Path.Combine(Path.GetTempPath(), "unicomp-p0-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { if (Directory.Exists(_root)) Directory.Delete(_root, true); }

    private static ComponentCatalog Sample => CatalogJson.ReadFile(Path.Combine(AppContext.BaseDirectory, "Datos", "catalogo.json"));

    private static string Package(string root, string version, string name = "Sensores")
    {
        string path = Path.Combine(root, "unicomp-sensores");
        Directory.CreateDirectory(path);
        File.WriteAllText(Path.Combine(path, "paquete.json"), $$"""
            {"formatVersion":1,"id":"unicomp-sensores","version":"{{version}}","kind":"content",
             "name":"{{name}}","author":"","license":"CC-BY-4.0","apps":["unicomp"],
             "items":[{"id":"catalogo","kind":"component","name":"Sensores","file":"catalogo.json"}]}
            """);
        File.WriteAllText(Path.Combine(path, "catalogo.json"), CatalogJson.Write(Sample with { Components = [Sample.Components[0] with { File = null, Name = name }] }));
        return path;
    }

    [Fact]
    public void Mayor_version_y_a_igual_version_instalado_sobre_incluido()
    {
        var bundled = Path.Combine(_root, "incluidos");
        var locations = PackageLocations.Under(Path.Combine(_root, "datos"), [bundled]);
        Package(bundled, "2.0.0", "Incluido");
        Package(locations.Packages, "1.0.0", "Instalado");
        var library = LibrarySet.Load(locations);
        Assert.Empty(library.Errors);
        Assert.Equal("Incluido", Assert.Single(library.Catalog.Components).Name);
        Package(locations.Packages, "2.0.0", "Instalado");
        library = LibrarySet.Load(locations);
        var component = Assert.Single(library.Catalog.Components);
        Assert.Equal("Instalado", component.Name);
        Assert.Equal(PackageOrigin.Installed, component.Source!.Origin);
    }

    [Fact]
    public void Montaje_sin_sensores_conserva_componentes_y_simula()
    {
        var catalog = Sample with { Components = [.. Sample.Components.Select(d => d with { Source = new ComponentSource("unicomp-sensores", "1.0.0", "CC-BY-4.0", PackageOrigin.Bundled) })] };
        var editor = new EditorSession(catalog);
        editor.Views.AddComponent("Resistencia_330");
        using var stream = new MemoryStream();
        editor.Save(stream, null);
        stream.Position = 0;
        var other = new EditorSession(new ComponentCatalog(3, []));
        other.Load(stream);
        Assert.Single(other.Views.Circuit.Components);
        Assert.Equal(ElectricalModel.Resistor, other.Views.Catalog.Get("Resistencia_330").Electrical.Model);
        Assert.Null(other.Views.Catalog.Get("Resistencia_330").File);
        Assert.Contains("unicomp-sensores", other.Notice, StringComparison.Ordinal);
        Assert.Single(other.Views.Assembly.Requires);
        var simulation = Unicomp.Core.Sync.CircuitAnalysis.Simulation(other.Views.Circuit, other.Views.Catalog);
        Assert.True(simulation.Simulator.OperatingPoint());
        editor.Live.Dispose();
        other.Live.Dispose();
    }

    [Fact]
    public void Estacion_completa_abre_sin_paquete_sensores_y_conserva_su_simulacion()
    {
        var catalog = Sample with { Components = [.. Sample.Components.Select(d => d with
            { Source = new ComponentSource(d.Category == "sensores" ? "unicomp-sensores" : "unicomp-basicos", "1.0.0", "CC-BY-4.0", PackageOrigin.Bundled, d.Id) })] };
        var assembly = new Assembly { Circuit = EstacionMeteoTests.EstacionConKy024(0) };
        var editor = new EditorSession(catalog, assembly);
        using var stream = new MemoryStream();
        editor.Save(stream, null);
        stream.Position = 0;
        var remaining = catalog with { Components = [.. catalog.Components.Where(d => d.Source!.Package != "unicomp-sensores")] };
        var other = new EditorSession(remaining);
        other.Load(stream);
        Assert.Equal(assembly.Circuit.Components.Count, other.Views.Circuit.Components.Count);
        Assert.Contains(other.Views.Assembly.Requires, r => r.Package == "unicomp-sensores");
        Assert.Null(other.Views.Catalog.Get("KY-024").File);
        Assert.Contains("unicomp-sensores", other.Notice, StringComparison.Ordinal);
        var before = Unicomp.Core.Sync.CircuitAnalysis.Simulation(assembly.Circuit, catalog);
        var after = Unicomp.Core.Sync.CircuitAnalysis.Simulation(other.Views.Circuit, other.Views.Catalog);
        Assert.True(before.Simulator.OperatingPoint());
        Assert.True(after.Simulator.OperatingPoint());
        foreach (string pin in new[] { "3V3", "G32", "G33", "G34", "G27" })
            Assert.Equal(before.Simulator.Voltage(before.Nodes.Node(new("U3", pin))), after.Simulator.Voltage(after.Nodes.Node(new("U3", pin))), 8);
        editor.Live.Dispose(); other.Live.Dispose();
    }

    [Fact]
    public void Actualizar_una_instancia_es_un_paso_de_deshacer_y_no_cambia_su_vecina()
    {
        var part = Sample.Get("Resistencia_330") with { Source = new ComponentSource("unicomp-basicos", "1.0.0", "CC-BY-4.0", PackageOrigin.Bundled, "Resistencia_330") };
        var editor = new EditorSession(new ComponentCatalog(3, [part]));
        string first = editor.Views.AddComponent(part.Id), second = editor.Views.AddComponent(part.Id);
        var latest = part with { Source = part.Source! with { Version = "2.0.0" }, Description = "Nueva" };
        editor.RefreshLibrary(new ComponentCatalog(3, [latest]));
        Assert.True(editor.CanUpdateDefinition(first));
        Assert.True(editor.UpdateDefinition(first));
        Assert.Equal("2.0.0", editor.Definition(first)!.Source!.Version);
        Assert.Equal("1.0.0", editor.Definition(second)!.Source!.Version);
        editor.Undo();
        Assert.Equal("1.0.0", editor.Definition(first)!.Source!.Version);
        editor.Redo();
        Assert.Equal("2.0.0", editor.Definition(first)!.Source!.Version);
        editor.Live.Dispose();
    }

    [Fact]
    public void Instalacion_rechaza_codigo_y_no_reemplaza_lo_anterior()
    {
        var source = Package(Path.Combine(_root, "fuente"), "1.0.0");
        var archive = Path.Combine(_root, "prueba.paquete");
        ZipFile.CreateFromDirectory(source, archive);
        var client = new LibraryPackages(PackageLocations.Under(Path.Combine(_root, "datos")));
        client.InstallFile(archive);
        File.Delete(archive);
        Package(Path.Combine(_root, "fuente"), "2.0.0");
        File.WriteAllText(Path.Combine(source, "intruso.exe"), "no ejecutar");
        ZipFile.CreateFromDirectory(source, archive);
        Assert.Throws<PackageInstallException>(() => client.InstallFile(archive));
        Assert.Equal("1.0.0", Assert.Single(LibrarySet.Load(client.Locations).Catalog.Components).Source!.Version);
    }

    [Fact]
    [Trait("Categoria", "Red")]
    public async Task Servidor_local_indice_firmado_instala_y_firma_incorrecta_no_descarga()
    {
        await using var server = TestHttpServer.Start();
        using var signer = new TestIndexSigner(); // Clave efímera de prueba; nunca se guarda.
        using var http = new HttpClient();
        var source = Package(Path.Combine(_root, "fuente"), "1.0.0");
        var archive = Path.Combine(_root, "prueba.paquete");
        ZipFile.CreateFromDirectory(source, archive);
        var bytes = File.ReadAllBytes(archive);
        var hash = TestPayloads.Sha256Hex(bytes);
        var index = Encoding.UTF8.GetBytes($$"""
            {"formatVersion":1,"generated":"2026-11-23T12:00:00Z","entries":[{"id":"unicomp-sensores",
            "version":"1.0.0","kind":"content","url":"{{server.UrlFor("sensores.paquete")}}","sha256":"{{hash}}","size":{{bytes.Length}}}]}
            """);
        server.Map("indice.json", TestResponse.File(index));
        server.Map("indice.json.sig", TestResponse.File(signer.SignFile(index)));
        server.Map("sensores.paquete", TestResponse.File(bytes));
        var options = new GitHubReleaseOptions { IndexUrl = server.UrlFor("indice.json"), PublicKey = signer.PublicKeyBase64,
            DownloadFolder = Path.Combine(_root, "descargas"), AppVersion = PackageVersion.Parse("0.1.0"), Policy = DownloadUrlPolicy.WithLoopback("Dathinel") };
        using var downloader = new GitHubReleaseDownloader(options, http);
        var client = new LibraryPackages(PackageLocations.Under(Path.Combine(_root, "datos")));
        await client.InstallAsync(downloader, "unicomp-sensores");
        Assert.Single(LibrarySet.Load(client.Locations).Catalog.Components);
        int downloads = server.RequestCount("sensores.paquete");
        server.Map("indice.json.sig", TestResponse.File("incorrecta"u8.ToArray()));
        using var bad = new GitHubReleaseDownloader(options, http);
        await Assert.ThrowsAsync<DownloadVerificationException>(() => client.InstallAsync(bad, "unicomp-sensores"));
        Assert.Equal(downloads, server.RequestCount("sensores.paquete"));
    }
    [Fact]
    public void Puertos_y_respaldo_no_se_pierden_al_guardar()
    {
        const string json = """
            {"version":3,"components":[{"id":"usb","name":"USB","category":"micros","referencePrefix":"U",
            "pins":[{"name":"USB","kind":"Usb","position":{"x":0,"y":0,"z":0},"direction":{"x":0,"y":0,"z":1}}],
            "electrical":{"model":"None"},"symbol":{"kind":"Module"},
            "ports":[{"name":"usb","kind":"usb-micro","shape":"rect","w":8,"h":3.2,"r":0.8,
              "position":{"x":0,"y":0,"z":0},"direction":{"x":0,"y":0,"z":1},"plugClearance":[12,7]}],
            "mountingHoles":[],"keepouts":[]}]}
            """;
        Assert.Contains("\"ports\"", CatalogJson.Write(CatalogJson.Read(json)), StringComparison.Ordinal);
        var montage = new Assembly { Requires = [new PackageRequirement("unicomp-sensores", "1.0.0")] };
        Assert.Single(AssemblyJson.Read(AssemblyJson.Write(montage)).Requires);
    }
}
