using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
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
        Assert.Contains("\"board\": \"Points830\"", json, StringComparison.Ordinal);

        var future = json.Replace($"\"version\": {FormatVersion.Current}", $"\"version\": {FormatVersion.Current + 1}", StringComparison.Ordinal);
        Assert.Throws<System.Text.Json.JsonException>(() => AssemblyJson.Read(future));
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
