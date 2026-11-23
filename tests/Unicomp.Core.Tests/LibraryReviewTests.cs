using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Rodaje.Packages;
using Unicomp.Core.Catalog;
using Unicomp.Core.Editor;
using Unicomp.Core.Geometry;
using Unicomp.Core.Serialization;
using Unicomp.Core.Sync;

namespace Unicomp.Core.Tests;

public sealed class LibraryReviewTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "unicomp-revision-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { if (Directory.Exists(_root)) Directory.Delete(_root, true); }
    private static ComponentDefinition Sample => CatalogJson.ReadFile(Path.Combine(AppContext.BaseDirectory, "Datos", "catalogo.json")).Get("Resistencia_330")
        with { File = null, Source = new("unicomp-basicos", "1.0.0", "CC-BY-4.0", PackageOrigin.Installed, "Resistencia_330") };

    internal static byte[] Glb(string json)
    {
        byte[] content = Encoding.UTF8.GetBytes(json);
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(0x46546C67); writer.Write(2); writer.Write(content.Length + 20);
        writer.Write(content.Length); writer.Write(0x4E4F534A); writer.Write(content);
        return stream.ToArray();
    }

    private static string Package(string root, ComponentDefinition? part = null)
    {
        string path = Path.Combine(root, "unicomp-basicos");
        Directory.CreateDirectory(path);
        File.WriteAllText(Path.Combine(path, "paquete.json"), """
            {"formatVersion":1,"id":"unicomp-basicos","version":"1.0.0","kind":"content",
             "name":"Básicos","author":"","license":"CC-BY-4.0","apps":["unicomp"],
             "items":[{"id":"catalogo","kind":"component","name":"Piezas","file":"catalogo.json"}]}
            """);
        File.WriteAllText(Path.Combine(path, "catalogo.json"), CatalogJson.Write(new(3, [part ?? Sample])));
        return path;
    }

    [Theory]
    [InlineData("{\"nodes\":[{\"children\":[0]}],\"scenes\":[{\"nodes\":[0]}]}")]
    [InlineData("{\"nodes\":[{\"children\":[1]},{\"children\":[0]}]}")]
    public void H1_Glb_ciclico_se_rechaza_antes_de_recorrerlo(string json) =>
        Assert.Throws<InvalidDataException>(() => GlbReader.Read(Glb(json)));

    [Fact]
    public void H1_Glb_demasiado_profundo_se_rechaza()
    {
        string nodes = string.Join(',', Enumerable.Range(0, 1024).Select(i => i == 1023 ? "{}" : "{\"children\":[" + (i + 1) + "]}"));
        Assert.Throws<InvalidDataException>(() => GlbReader.Read(Glb("{\"nodes\":[" + nodes + "],\"scenes\":[{\"nodes\":[0]}]}")));
    }

    [Theory]
    [InlineData("{\"nodes\":[{\"rotation\":[1]}]}")]
    [InlineData("{\"materials\":[{\"pbrMetallicRoughness\":{\"baseColorFactor\":[]}}]}")]
    [InlineData("{\"nodes\":[{\"children\":[1,1]},{}]}")]
    [InlineData("{\"nodes\":[{\"extras\":42}]}")]
    public void H1_Glb_invalido_no_llega_al_renderizador(string json) =>
        Assert.Throws<InvalidDataException>(() => GlbReader.Read(Glb(json)));

    [Fact]
    public void H1_Instalacion_rechaza_ciclo_y_conserva_anterior()
    {
        var locations = PackageLocations.Under(Path.Combine(_root, "datos"));
        string source = Package(Path.Combine(_root, "fuente"));
        string archive = Path.Combine(_root, "bueno.paquete");
        ZipFile.CreateFromDirectory(source, archive);
        var installer = new LibraryPackages(locations);
        installer.InstallFile(archive);
        Package(Path.Combine(_root, "fuente"), Sample with { File = "ciclo.glb" });
        File.WriteAllBytes(Path.Combine(source, "ciclo.glb"), Glb("{\"nodes\":[{\"children\":[0]}]}"));
        string bad = Path.Combine(_root, "malo.paquete");
        ZipFile.CreateFromDirectory(source, bad);
        Assert.Throws<PackageInstallException>(() => installer.InstallFile(bad));
        Assert.False(File.Exists(Path.Combine(locations.Packages, "unicomp-basicos", "ciclo.glb")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void H2_Glb_danado_deja_caja_y_aviso_sin_perder_la_biblioteca(bool cycle)
    {
        var locations = PackageLocations.Under(_root);
        string path = Package(locations.Packages, Sample with { File = "modelo.glb" });
        File.WriteAllBytes(Path.Combine(path, "modelo.glb"), cycle ? Glb("{\"nodes\":[{\"children\":[0]}]}") : [1, 2, 3]);
        var library = LibrarySet.Load(locations);
        Assert.Null(Assert.Single(library.Catalog.Components).File);
        Assert.Contains(library.Errors, e => e.Contains("caja", StringComparison.OrdinalIgnoreCase) && e.Contains(Sample.Id, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task H3_Restaurar_despues_de_refrescar_recupera_definiciones(bool version)
    {
        var part = Sample;
        var editor = new EditorSession(new(3, [part]));
        try
        {
            string reference = editor.Views.AddComponent(part.Id);
            var installed = new ComponentCatalog(3, [part with { Source = part.Source! with { Version = "2.0.0" } }]);
            editor.RefreshLibrary(installed);
            Assert.True(editor.UpdateDefinition(reference));
            var saved = AssemblyJson.Read(AssemblyJson.Write(editor.Views.Assembly));
            editor.Undo();
            editor.RefreshLibrary(installed);
            if (version) { editor.Views.RestoreAll("recuperar versión", saved); editor.ViewsChanged(); }
            else editor.Redo();
            Assert.Equal("2.0.0", editor.Definition(reference)!.Source!.Version);
            Assert.Equal("2.0.0", editor.Views.Catalog.Get(editor.Views.Circuit.Component(reference).DefinitionId).Source!.Version);
            Assert.Single(AssemblyJson.Read(AssemblyJson.Write(editor.Views.Assembly)).Definitions);
            editor.Live.Set(editor.Views.Circuit);
            await editor.Analysis;
        }
        finally { editor.Live.Dispose(); }
    }

    [Theory]
    [InlineData("category", "null")]
    [InlineData("name", "null")]
    [InlineData("referencePrefix", "null")]
    [InlineData("pins", "[null]")]
    [InlineData("footprint", "{\"pitchMeters\":0.00254,\"pins\":null}")]
    [InlineData("sizeMm", "[1,2]")]
    [InlineData("electrical", "{\"model\":\"Resistor\"}")]
    [InlineData("electrical", "{\"model\":\"None\",\"mcu\":{\"adc\":{\"units\":[null]}}}")]
    [InlineData("electrical", "{\"model\":\"None\",\"camera\":{\"forward\":[1]}}")]
    public void H4_Catalogo_inseguro_no_sustituye_paquete_anterior(string field, string value)
    {
        var locations = PackageLocations.Under(Path.Combine(_root, "datos"));
        string source = Package(Path.Combine(_root, "fuente"));
        string archive = Path.Combine(_root, "valido.paquete");
        ZipFile.CreateFromDirectory(source, archive);
        var installer = new LibraryPackages(locations);
        installer.InstallFile(archive);
        var json = JsonNode.Parse(File.ReadAllText(Path.Combine(source, "catalogo.json")))!;
        json["components"]![0]![field] = JsonNode.Parse(value);
        if (field == "electrical") json["components"]![0]!["pins"] = new JsonArray();
        File.WriteAllText(Path.Combine(source, "catalogo.json"), json.ToJsonString());
        string bad = Path.Combine(_root, "invalido.paquete");
        ZipFile.CreateFromDirectory(source, bad);
        Assert.Throws<PackageInstallException>(() => installer.InstallFile(bad));
        Assert.Equal(Sample.Name, Assert.Single(LibrarySet.Load(locations).Catalog.Components).Name);
    }

    [Fact]
    public void H5_Spdt_actualizado_conserva_modelo_conmutador()
    {
        var original = CatalogJson.ReadFile(Path.Combine(StudentTestSupport.Root, "dist", "biblioteca", "catalogo.json")).Get("Interruptor_SPDT_SS12D00")
            with { Source = new("unicomp-basicos", "1.0.0", "CC-BY-4.0", PackageOrigin.Installed, "Interruptor_SPDT_SS12D00") };
        var editor = new EditorSession(new(3, [original]));
        try
        {
            string reference = editor.Views.AddComponent(original.Id);
            editor.RefreshLibrary(new(3, [original with { Source = original.Source! with { Version = "2.0.0" } }]));
            Assert.True(editor.UpdateDefinition(reference));
            var simulation = CircuitAnalysis.Simulation(editor.Views.Circuit, editor.Views.Catalog);
            Assert.IsType<Unicomp.Core.Simulation.ChangeoverSwitch>(simulation.Elements[reference]);
            var circuit = new Circuit.Circuit();
            circuit.Components.Add(new("V1", "fuente_dc"));
            circuit.Components.Add(new("S1", editor.Definition(reference)!.Id));
            circuit.Components.Add(new("R1", "resistencia_330"));
            circuit.Components.Add(new("R2", "resistencia_330"));
            circuit.Connect(new("V1", "+"), new("S1", "2"));
            circuit.Connect(new("S1", "1"), new("R1", "1"));
            circuit.Connect(new("S1", "3"), new("R2", "1"));
            circuit.Connect(new("R1", "2"), new("V1", "-"));
            circuit.Connect(new("R2", "2"), new("V1", "-"));
            using var live = new LiveSimulation(new(3, [.. TestCatalog.Create().Components, editor.Definition(reference)!]));
            live.Set(circuit);
            foreach (bool closed in new[] { false, true, false })
            {
                live.SetClosed("S1", closed);
                var snapshot = live.Advance(.001);
                Assert.True(snapshot.Converged);
                Assert.InRange(snapshot.Current(closed ? "R2" : "R1"), .015, .0152);
                Assert.InRange(Math.Abs(snapshot.Current(closed ? "R1" : "R2")), 0, 1e-7);
            }
            Assert.Equal(1, live.Rebuilds);
        }
        finally { editor.Live.Dispose(); }
    }

    [Theory]
    [InlineData("null")]
    [InlineData("{\"items\":[null]}")]
    [InlineData("{\"formatVersion\":1,\"id\":[],\"items\":42}")]
    public void Manifiesto_invalido_da_aviso_y_no_impide_cargar_otros(string json)
    {
        var locations = PackageLocations.Under(_root);
        Package(locations.Packages);
        string bad = Path.Combine(locations.Packages, "invalido");
        Directory.CreateDirectory(bad);
        File.WriteAllText(Path.Combine(bad, "paquete.json"), json);
        var library = LibrarySet.Load(locations);
        Assert.Single(library.Catalog.Components);
        Assert.NotEmpty(library.Errors);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void H7_Otra_version_no_presta_su_geometria(bool pins)
    {
        var part = Sample with { Pins = pins ? Sample.Pins : [], File = "anterior.glb", SizeMm = [10, 10, 10], MinMm = [0, 0, 0] };
        var assembly = new Assembly { Definitions = [part with { File = null }] };
        var newer = part with { File = "nueva.glb", SizeMm = [20, 20, 20], Source = part.Source! with { Version = "2.0.0" } };
        var restored = AssemblyLibrary.Restore(assembly, new(3, [newer])).Get(part.Id);
        Assert.Null(restored.File);
        Assert.Equal(part.SizeMm, restored.SizeMm);
    }

    [Theory]
    [InlineData("igual", true)]
    [InlineData("modelo", false)]
    [InlineData("dimensiones", false)]
    public void H7_Reutilizar_glb_exige_huella_y_definicion_identicas(string change, bool reuse)
    {
        var locations = PackageLocations.Under(_root);
        string path = Package(locations.Packages, Sample with { File = "modelo.glb" });
        File.WriteAllBytes(Path.Combine(path, "modelo.glb"), Glb("{\"nodes\":[]}"));
        var first = LibrarySet.Load(locations).Catalog;
        var part = Assert.Single(first.Components);
        Assert.NotNull(part.ModelSha256);
        var assembly = new Assembly { Definitions = [part with { File = null }] };
        if (change == "modelo") File.WriteAllBytes(Path.Combine(path, "modelo.glb"), Glb("{\"nodes\":[{}]}"));
        if (change == "dimensiones") Package(locations.Packages, Sample with { File = "modelo.glb", SizeMm = [99, 99, 99] });
        var installed = LibrarySet.Load(locations).Catalog;
        var restored = AssemblyLibrary.Restore(assembly, installed).Get(part.Id);
        Assert.Equal(reuse, restored.File is not null);
        Assert.Equal(part.SizeMm, restored.SizeMm);
        if (reuse) Assert.Same(installed, AssemblyLibrary.Restore(assembly, installed));
    }

    [Cad.OcctFact]
    public void H8_Pieza_exportada_regenera_con_variables_espesor_y_configuracion()
    {
        var builder = new Cad.PartBuilder
        {
            Context = new([new("ancho", "20", "mm")], Thickness: 3, Kerf: .21, Configuration: "alta",
                Printer: new Unicomp.Core.Mechanics.PrinterSettings { SlidingFit = .32 }) { MaterialId = "mdf" },
        };
        builder.Part.Variables.Add(new("alto", "1", "mm"));
        builder.Part.Configurations.Add(new("alta") { Values = new Dictionary<string, string> { ["alto"] = "2 mm" } });
        builder.Extrude(builder.Sketch(s => s.Rect(0, 0, 20, 10)), 1,
            ("distance", "ancho + T + alto + kerf + holgura_ajuste"));
        var result = builder.Ok();
        var kernel = Cad.Kernel.Occt;
        var locations = PackageLocations.Under(_root);
        string directory = OwnParts.Save(locations.Own, "parametrica", builder.Part, kernel.Mesh(result.Body!.Shape),
            kernel.SaveBrep(result.Body.Shape), [1], context: builder.Context);
        string archive = Path.Combine(_root, "parametrica.paquete");
        OwnParts.Export(directory, archive);
        var installed = new LibraryPackages(PackageLocations.Under(Path.Combine(_root, "destino"))).InstallFile(archive).Package;
        var document = AssemblyJson.Read(File.ReadAllText(Path.Combine(installed.Directory, "pieza.json")));
        Assert.Equal("ancho", Assert.Single(document.Mechanics.Variables).Name);
        var instance = Assert.Single(document.Mechanics.Parts);
        var context = Unicomp.Core.Cad.PartContext.For(document.Mechanics, instance);
        Assert.Equal(builder.Context.Thickness, context.Thickness);
        Assert.Equal(builder.Context.Configuration, context.Configuration);
        Assert.Equal(builder.Context.MaterialId, context.MaterialId);
        Assert.Equal(builder.Context.Kerf, context.Kerf);
        Assert.Equal(builder.Context.Printer, context.Printer);
        var back = new Unicomp.Core.Cad.PartRegenerator(kernel, new()).Regenerate(Assert.Single(document.Mechanics.PartDefinitions), context);
        Assert.False(back.Blocks);
        Assert.Equal(5106, kernel.MassProperties(back.Body!.Shape).Volume, 6);
        Assert.Equal(kernel.MassProperties(result.Body.Shape).Volume, kernel.MassProperties(back.Body!.Shape).Volume, 6);
    }
}
