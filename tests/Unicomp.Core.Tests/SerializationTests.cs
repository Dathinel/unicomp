using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Editor;
using Unicomp.Core.Geometry;
using Unicomp.Core.Nets;
using Unicomp.Core.Serialization;
using Unicomp.Core.Sync;

namespace Unicomp.Core.Tests;

public class SerializationTests
{
    [Fact]
    public void Catalog_json_round_trips()
    {
        var json = CatalogJson.Write(TestCatalog.Create());
        var back = CatalogJson.Read(json);
        Assert.Equal(json, CatalogJson.Write(back));
        Assert.Contains("\"kind\": \"Leg\"", json, StringComparison.Ordinal);
        Assert.Equal("A", back.Get("led_5mm_rojo").Pin("anodo").Name);
    }

    [Fact]
    public void Assembly_json_round_trips_and_checks_version()
    {
        var views = new CircuitViews(TestCatalog.Create());
        var v = views.AddComponent("fuente_dc");
        var r = views.AddComponent("resistencia_330", new Point2(12, 0));
        views.Place3D(r, new Hole("c", 20));
        views.Connect(new PinRef(v, "+"), new PinRef(r, "1"), "rojo");
        var pot = views.AddComponent("potenciometro_10k");
        views.SetPosition(pot, 0.25);

        var json = AssemblyJson.Write(views.Assembly);
        var back = AssemblyJson.Read(json);
        Assert.Equal(json, AssemblyJson.Write(back));
        Assert.Equal(0.25, back.Circuit.Component(pot).Position);
        Assert.Null(back.Circuit.Component(r).Position);
        Assert.Equal(FormatVersion.Current, back.Version);
        Assert.Equal(new Hole("c", 20), back.Layout3D.PlacementOf(r)!.Anchor);
        Assert.Equal(new Point2(12, 0), back.Schematic.SymbolOf(r)!.Position);
        Assert.Single(back.Circuit.Wires);
        // Formato 3: la lista de placas; «board» ya solo se lee (archivos de una placa) y los huecos de la primera no la nombran.
        Assert.Contains("\"boards\": [", json, StringComparison.Ordinal);
        Assert.Contains("\"kind\": \"Points830\"", json, StringComparison.Ordinal);
        Assert.DoesNotContain("\"board\":", json, StringComparison.Ordinal);
        Assert.DoesNotContain("\"splitRails\": null", json, StringComparison.Ordinal);

        var future = json.Replace($"\"version\": {FormatVersion.Current}", $"\"version\": {FormatVersion.Current + 1}", StringComparison.Ordinal);
        Assert.Throws<System.Text.Json.JsonException>(() => AssemblyJson.Read(future));
    }

    [Fact]
    public void Noted_measurement_survives_save_and_open_with_its_time_and_label()
    {
        var views = new CircuitViews(TestCatalog.Create());
        var r = views.AddComponent("resistencia_330", anchor3D: new Hole("c", 10));
        var noted = new NotedMeasurement(Terminal.Of(new PinRef(r, "1")), Terminal.Of(new Hole("a", 24)), new Measurement(null, 0.0102, null), "I por R1", new DateTime(2026, 11, 1, 10, 30, 15, 123));
        views.AddMeasurement(noted);

        using var file = new MemoryStream();
        UnicompFile.Save(file, views.Assembly, null);
        file.Position = 0;
        Assert.Equal(noted, Assert.Single(UnicompFile.Load(file).Measurements));

        // Una medida guardada antes de C4 no trae hora: se lee con Time null.
        var json = AssemblyJson.Write(views.Assembly);
        Assert.Contains("\"time\": \"2026-11-01T10:30:15.123\"", json, StringComparison.Ordinal);
        var old = AssemblyJson.Read(System.Text.RegularExpressions.Regex.Replace(json, ",\\s*\"time\": \"[^\"]*\"", ""));
        var back = Assert.Single(old.Measurements);
        Assert.Null(back.Time);
        Assert.Equal("I por R1", back.Note);
    }

    [Fact]
    public void Unicomp_file_gives_back_its_thumbnail_or_null()
    {
        var views = new CircuitViews(TestCatalog.Create());
        views.AddComponent("fuente_dc");
        byte[] png = [137, 80, 78, 71, 1, 2, 3];

        using var withThumbnail = new MemoryStream();
        UnicompFile.Save(withThumbnail, views.Assembly, png);
        withThumbnail.Position = 0;
        Assert.Equal(png, UnicompFile.ReadThumbnail(withThumbnail));
        withThumbnail.Position = 0;
        Assert.Single(UnicompFile.Load(withThumbnail).Circuit.Components);

        using var without = new MemoryStream();
        UnicompFile.Save(without, views.Assembly, null);
        without.Position = 0;
        Assert.Null(UnicompFile.ReadThumbnail(without));
    }
}
