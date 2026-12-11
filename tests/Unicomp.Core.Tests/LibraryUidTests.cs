// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Rodaje.Packages;
using System.Text;
using System.Text.Json.Nodes;
using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Editor;
using Unicomp.Core.Serialization;

namespace Unicomp.Core.Tests;

public sealed class LibraryUidTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Package_definitions_and_Uid_links_survive_deferred_load(bool missingPackage)
    {
        var definition = EstacionMeteoTests.Catalog.Get("Resistencia_330") with
        {
            Source = new ComponentSource("unicomp-basicos", "1.0.0", "CC-BY-4.0", PackageOrigin.Bundled, "Resistencia_330")
        };
        var catalog = new ComponentCatalog(3, [definition]);
        var assembly = new Assembly();
        assembly.Circuit.Components.Add(new ComponentInstance("R1", definition.Id));
        assembly.Circuit.Components.Add(new ComponentInstance("R2", definition.Id));
        assembly.Circuit.Connect(new PinRef("R1", "1"), new PinRef("R2", "1"));
        var source = new EditorSession(catalog, assembly);
        var target = new EditorSession(missingPackage ? new ComponentCatalog(3, []) : catalog);
        using var sourceLive = source.Live;
        using var targetLive = target.Live;
        using var saved = new MemoryStream();
        source.Save(saved, null);
        saved.Position = 0;
        var entries = UnicompFile.ReadAll(saved);
        var root = (JsonObject)JsonNode.Parse(entries.Single(e => e.Key == "montaje.json").Value)!;
        Assert.Single((JsonArray)root["definitions"]!);
        Assert.Single((JsonArray)root["requires"]!);
        string uid = assembly.Circuit.Component("R1").Uid;
        Assert.Equal(uid, root["circuit"]!["wires"]![0]!["a"]!["componentUid"]!.GetValue<string>());
        // Cambia solo el nombre del destino: los enlaces guardados deben seguir su Uid.
        root["circuit"]!["components"]![0]!["reference"] = "R7";
        using var renamed = new MemoryStream();
        UnicompFile.WriteZip(renamed, entries.Select(e => e.Key == "montaje.json"
            ? new KeyValuePair<string, byte[]>(e.Key, Encoding.UTF8.GetBytes(root.ToJsonString(AssemblyJsonContext.Default.Options))) : e));
        renamed.Position = 0;
        var previous = target.Views;
        var apply = target.PrepareLoad(renamed);
        Assert.Same(previous, target.Views);
        Assert.Empty(target.Views.Circuit.Components);
        Assert.Null(target.Notice);
        apply();
        Assert.Equal(2, target.Views.Circuit.Components.Count);
        Assert.Equal(uid, target.Views.Circuit.Component("R7").Uid);
        Assert.Equal("R7", Assert.Single(target.Views.Circuit.Wires).A.Component);
        Assert.NotNull(target.Views.Layout.PlacementOf("R7"));
        Assert.Contains(target.Views.Schematic.Symbols, s => s.Reference == "R7");
        Assert.Equal(CatalogJson.Write(new ComponentCatalog(3, [definition with { File = null }])),
            CatalogJson.Write(new ComponentCatalog(3, [target.Definition("R7")!])));
        Assert.Single(target.Views.Assembly.Definitions);
        Assert.Equal(new PackageRequirement("unicomp-basicos", "1.0.0"), Assert.Single(target.Views.Assembly.Requires));
        if (missingPackage) Assert.Equal("Faltan paquetes: unicomp-basicos \u2265 1.0.0", target.Notice);
        else Assert.Null(target.Notice);
        using var reopened = new MemoryStream();
        target.Save(reopened, null);
        reopened.Position = 0;
        var roundTrip = UnicompFile.Load(reopened);
        Assert.Single(roundTrip.Definitions);
        Assert.Equal(uid, roundTrip.Circuit.Component("R7").Uid);
        Assert.Equal("R7", Assert.Single(roundTrip.Circuit.Wires).A.Component);
        await Task.WhenAll(source.Analysis, target.Analysis);
    }
}
