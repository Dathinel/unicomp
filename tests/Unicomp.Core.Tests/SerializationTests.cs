// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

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

    /// <summary>La v3 junta lo de tres ramas: placas (layout3D.boards, «board» en el hueco), esquema (unit, compact, gap, manual) y
    /// simulación (signal, stimulus). Va y vuelve con todo, y un v3 escrito sin los campos de la otra rama carga con sus valores por defecto.</summary>
    [Fact]
    public void Montaje_v3_con_todos_los_campos_va_y_vuelve_y_sin_los_de_otra_rama_carga()
    {
        var a = new Assembly();
        a.Layout3D.Boards.Add(new BoardPlacement(BreadboardKind.Points400, new Vector3(0.3f, 0, 0), 90, SplitRails: true));
        var sine = new SignalSpec(SignalShape.Sine, 1, 2, 50);
        a.Circuit.Components.Add(new ComponentInstance("V1", "fuente_dc", Signal: sine));
        a.Circuit.Components.Add(new ComponentInstance("RT1", "ntc", Stimulus: 40));
        a.Circuit.Components.Add(new ComponentInstance("U1", "lm358"));
        var wire = a.Circuit.Connect(new PinRef("V1", "+"), new PinRef("RT1", "1"));
        a.Layout3D.Place(new Layout3D.Placement("RT1", default, 0, new Hole("c", 10, 1)));
        a.Schematic.Manual = false;
        a.Schematic.Place(new Unicomp.Core.Schematic.SymbolPlacement("U1", new Point2(4, 2), Unit: 1, Compact: true, Shown: "1 2"));
        a.Schematic.Wires.Add(new Unicomp.Core.Schematic.WireSegments(wire.Id, [new Point2(0, 0), new Point2(4, 0), new Point2(4, 3)], Gap: 1));
        string json = AssemblyJson.Write(a);
        foreach (string field in new[] { "\"boards\": [", "\"board\": 1", "\"unit\": 1", "\"compact\": true", "\"gap\": 1", "\"manual\": false", "\"signal\": {", "\"stimulus\": 40" })
            Assert.Contains(field, json, StringComparison.Ordinal);
        var back = AssemblyJson.Read(json);
        Assert.Equal(json, AssemblyJson.Write(back));
        Assert.Equal((sine, 40.0), (back.Circuit.Component("V1").Signal, back.Circuit.Component("RT1").Stimulus));
        Assert.Equal((1, true, 1, false), (back.Schematic.Symbols[0].Unit, back.Schematic.Symbols[0].Compact, back.Schematic.Wires[0].Gap, back.Schematic.Manual));
        Assert.Equal(new Hole("c", 10, 1), back.Layout3D.PlacementOf("RT1")!.Anchor);

        // Escrito por la rama de montaje: placas, sin canales, cajas, huecos de cable, «manual», señal ni estímulo.
        var montaje = AssemblyJson.Read("""
            {"version": 3, "circuit": {"components": [{"reference": "R1", "definitionId": "resistencia_330"}], "wires": []},
             "layout3D": {"boards": [{"kind": "Points830"}, {"kind": "Points400", "position": {"x": 0.3, "y": 0, "z": 0}}],
                          "placements": [{"reference": "R1", "position": {"x": 0, "y": 0, "z": 0}, "anchor": {"row": "c", "column": 10, "board": 1}}], "wires": []},
             "schematic": {"symbols": [{"reference": "R1", "position": {"x": 2, "y": 0}}], "wires": []}}
            """);
        Assert.Equal(2, montaje.Layout3D.Boards.Count);
        Assert.Equal(new Hole("c", 10, 1), montaje.Layout3D.PlacementOf("R1")!.Anchor);
        Assert.Equal((0, false, true), (montaje.Schematic.Symbols[0].Unit, montaje.Schematic.Symbols[0].Compact, montaje.Schematic.Manual));
        Assert.Equal((null, null), (montaje.Circuit.Component("R1").Signal, montaje.Circuit.Component("R1").Stimulus));

        // Escrito por la rama del esquema: una sola placa como en el formato 2, canales y «manual», sin «boards».
        var esquema = AssemblyJson.Read("""
            {"version": 3, "circuit": {"components": [{"reference": "U1", "definitionId": "lm358"}], "wires": []},
             "layout3D": {"board": "Points400", "placements": [], "wires": []},
             "schematic": {"symbols": [{"reference": "U1", "position": {"x": 0, "y": 0}, "unit": 1, "compact": true}], "wires": [], "manual": false}}
            """);
        Assert.Equal(new[] { new BoardPlacement(BreadboardKind.Points400) }, esquema.Layout3D.Boards);
        Assert.Equal((1, true, false), (esquema.Schematic.Symbols[0].Unit, esquema.Schematic.Symbols[0].Compact, esquema.Schematic.Manual));
    }

    [Fact]
    public void Noted_measurement_survives_save_and_open_with_its_time_and_label()
    {
        var views = new CircuitViews(TestCatalog.Create());
        var r = views.AddComponent("resistencia_330", anchor3D: new Hole("c", 10));
        var noted = new NotedMeasurement(Terminal.Of(new PinRef(r, "1")), Terminal.Of(new Hole("a", 24)), new Measurement(null, 0.0102, null), "I por R1", new DateTime(2026, 11, 1, 10, 30, 15, 123), "10,20 mA", "10 mA", MeterFunction.Amps);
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
        // Una medida anterior a la función se lee con Function null (el CSV la deduce).
        Assert.Contains("\"function\": \"Amps\"", json, StringComparison.Ordinal);
        Assert.Null(Assert.Single(AssemblyJson.Read(System.Text.RegularExpressions.Regex.Replace(json, ",\\s*\"function\": \"[^\"]*\"", "")).Measurements).Function);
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
