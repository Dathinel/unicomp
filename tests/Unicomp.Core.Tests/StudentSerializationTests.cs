// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Unicomp.Core.Circuit;
using Unicomp.Core.Editor;
using Unicomp.Core.Geometry;
using Unicomp.Core.Layout3D;
using Unicomp.Core.Nets;
using Unicomp.Core.Serialization;
using Unicomp.Core.Sync;

namespace Unicomp.Core.Tests;

public class StudentSerializationTests
{
    private static Assembly CompleteAssembly(WireShape shape)
    {
        var views = new CircuitViews(TestCatalog.Create());
        views.SetInfo("Ana Muñoz", "Electrónica & control", "<medida>\n\"ensayo\"; ñ", "11 de noviembre de 2026");
        views.SetName("Divisor de tensión");
        var r = views.AddComponent("resistencia_330", anchor3D: new Hole("c", 10), value: 1234.5);
        var pot = views.AddComponent("potenciometro_10k");
        views.SetPosition(pot, 0.125);
        views.SetLegSpan(r, 3);
        views.SetNotes(r, "caída de tensión");
        views.Connect(new(r, "2"), new(pot, "1"), "morado");
        views.SetWireShape(views.Layout.Wires[0].Id, shape);
        views.SetWireRoutePoints(views.Layout.Wires[0].Id, [new(0.01f, 0.03f, 0.02f), new(0.02f, 0.04f, 0.03f)]);
        views.MoveLabel(r, new Point2(1.5f, -0.5f));
        views.RotateSymbol(r);
        views.FlipSymbol(r);
        views.AddMeasurement(new(Terminal.Of(new PinRef(r, "1")), Terminal.Of(new Hole("a", 14)), new(1.234567, 0.00123, 1234.5), "medición; \"ñ\"", new DateTime(2026, 11, 11, 9, 10, 11)));
        _ = views.Schematic;
        return views.Assembly;
    }

    [Theory]
    [InlineData(WireShape.Arc)]
    [InlineData(WireShape.Bridge)]
    [InlineData(WireShape.Straight)]
    public void Complete_archive_preserves_every_document_field_and_thumbnail(WireShape shape)
    {
        var assembly = CompleteAssembly(shape);
        using var file = new MemoryStream();
        byte[] thumbnail = [137, 80, 78, 71, 13, 10, 26, 10];
        UnicompFile.Save(file, assembly, thumbnail);
        file.Position = 0;
        var back = UnicompFile.Load(file);
        Assert.Equal(AssemblyJson.Write(assembly), AssemblyJson.Write(back));
        Assert.Equal(1234.5, back.Circuit.Component("R1").Value);
        Assert.Equal(0.125, back.Circuit.Component("RV1").Position);
        Assert.Equal(shape, Assert.Single(back.Layout3D.Wires).Shape);
        Assert.Equal(2, back.Layout3D.Wires[0].Points!.Count);
        Assert.Equal(assembly.Schematic.Wires[0].Points, back.Schematic.Wires[0].Points);
        Assert.Equal(assembly.Measurements, back.Measurements);
        file.Position = 0;
        Assert.Equal(thumbnail, UnicompFile.ReadThumbnail(file));
        Assert.True(file.CanRead);
    }

    [Theory]
    [InlineData("")]
    [InlineData("{")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{\"version\":\"dos\"}")]
    [InlineData("{\"circuit\":42}")]
    [InlineData("{\"circuit\":{\"components\":{}}}")]
    [InlineData("{\"layout3D\":{\"board\":\"inexistente\"}}")]
    [InlineData("{\"measurements\":false}")]
    [InlineData("{\"guideStep\":1.5}")]
    [InlineData("{\"version\":2147483647}")]
    public void Malformed_document_is_rejected_as_JSON_with_a_diagnostic(string json)
    {
        var exception = Assert.Throws<JsonException>(() => AssemblyJson.Read(json));
        Assert.False(string.IsNullOrWhiteSpace(exception.Message));
    }

    [Theory]
    [InlineData("{\"circuit\":null}")]
    [InlineData("{\"circuit\":{\"components\":null}}")]
    [InlineData("{\"circuit\":{\"wires\":null}}")]
    [InlineData("{\"layout3D\":null}")]
    [InlineData("{\"schematic\":null}")]
    [InlineData("{\"measurements\":null}")]
    [InlineData("{\"layout3D\":{\"wires\":null}}")]
    [InlineData("{\"schematic\":{\"symbols\":null}}")]
    [InlineData("{\"circuit\":{\"components\":[null]}}")]
    [InlineData("{\"measurements\":[null]}")]
    public void Null_required_collections_are_rejected_at_the_file_boundary(string json)
    {
        var error = Assert.Throws<JsonException>(() => AssemblyJson.Read(json));
        Assert.StartsWith("montaje.json: «", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(12)]
    public void Empty_or_truncated_archive_is_rejected(int length)
    {
        using var complete = new MemoryStream();
        UnicompFile.Save(complete, CompleteAssembly(WireShape.Arc), null);
        using var broken = new MemoryStream(complete.ToArray()[..length]);
        var error = Assert.Throws<InvalidDataException>(() => UnicompFile.Load(broken));
        Assert.False(string.IsNullOrWhiteSpace(error.Message));
    }

    [Fact]
    public void Archive_without_document_names_the_missing_entry()
    {
        using var file = new MemoryStream();
        using (var archive = new ZipArchive(file, ZipArchiveMode.Create, leaveOpen: true)) archive.CreateEntry("otro.json");
        file.Position = 0;
        Assert.Equal("El archivo no trae montaje.json.", Assert.Throws<InvalidDataException>(() => UnicompFile.Load(file)).Message);
    }

    [Theory]
    [InlineData("es-CO")]
    [InlineData("de-DE")]
    public void Document_bytes_are_identical_to_en_US_under_other_thread_cultures(string culture)
    {
        var previous = CultureInfo.CurrentCulture;
        var previousUi = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
            CultureInfo.CurrentUICulture = CultureInfo.CurrentCulture;
            var assembly = CompleteAssembly(WireShape.Bridge);
            byte[] expected = Encoding.UTF8.GetBytes(AssemblyJson.Write(assembly));
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
            CultureInfo.CurrentUICulture = CultureInfo.CurrentCulture;
            using var file = new MemoryStream();
            UnicompFile.Save(file, assembly, null);
            file.Position = 0;
            using var archive = new ZipArchive(file, ZipArchiveMode.Read);
            using var content = archive.GetEntry("montaje.json")!.Open();
            using var bytes = new MemoryStream();
            content.CopyTo(bytes);
            Assert.Equal(expected, bytes.ToArray());
        }
        finally { CultureInfo.CurrentCulture = previous; CultureInfo.CurrentUICulture = previousUi; }
    }

    [Theory]
    [InlineData("Montaje con espacios.unicomp")]
    [InlineData("Medición electrónica.unicomp")]
    [InlineData("Diseño de Muñoz.unicomp")]
    public void Archive_opens_from_a_unicode_path_inside_the_workspace(string name)
    {
        string path = Path.Combine(AppContext.BaseDirectory, name);
        try
        {
            var assembly = CompleteAssembly(WireShape.Straight);
            using (var file = File.Create(path)) UnicompFile.Save(file, assembly, null);
            using var saved = File.OpenRead(path);
            Assert.Equal(AssemblyJson.Write(assembly), AssemblyJson.Write(UnicompFile.Load(saved)));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Unknown_fields_at_each_level_do_not_change_known_data()
    {
        var assembly = CompleteAssembly(WireShape.Arc);
        string json = AssemblyJson.Write(assembly);
        string extended = json.Replace("\"version\":", "\"campoFuturo\": {\"x\": [1, null]}, \"version\":", StringComparison.Ordinal)
            .Replace("\"components\":", "\"otraLista\": [], \"components\":", StringComparison.Ordinal)
            .Replace("\"definitionId\":", "\"etiquetaNueva\": true, \"definitionId\":", StringComparison.Ordinal);
        Assert.Equal(json, AssemblyJson.Write(AssemblyJson.Read(extended)));
    }

    [Theory]
    [InlineData("R1", "resistencia_330")]
    [InlineData("RV1", "potenciometro_10k")]
    public void Missing_catalog_entry_drops_all_its_dependents_and_preserves_the_rest(string reference, string definition)
    {
        var original = CompleteAssembly(WireShape.Arc);
        var assembly = AssemblyJson.Read(AssemblyJson.Write(original).Replace(definition, "pieza_que_ya_no_existe", StringComparison.Ordinal));
        // Sin definición de respaldo (montaje anterior a P0.5); con ella la pieza abriría desde el respaldo.
        Assert.Contains(assembly.Definitions, d => d.Id == "pieza_que_ya_no_existe");
        assembly.Definitions = [];
        var session = new EditorSession(TestCatalog.Create(), assembly);
        session.Settle();
        using var live = session.Live;
        Assert.Single(session.Views.Circuit.Components);
        Assert.DoesNotContain(session.Views.Circuit.Components, c => c.Reference == reference);
        Assert.DoesNotContain(session.Views.Layout.Placements, p => p.Reference == reference);
        Assert.DoesNotContain(session.Views.Schematic.Symbols, s => s.Reference == reference);
        Assert.Empty(session.Views.Circuit.Wires);
        Assert.Empty(session.Views.Layout.Wires);
        Assert.Empty(session.Views.Schematic.Wires);
        Assert.Equal(reference == "R1" ? 0 : 1, session.Views.Assembly.Measurements.Count);
        Assert.Equal($"Se quitó 1 pieza que el catálogo no reconoce: {reference} (pieza_que_ya_no_existe).", session.Notice);
    }

    [Fact]
    public void Multimeter_probes_are_session_state_and_only_noted_measurements_are_saved()
    {
        var session = new EditorSession(TestCatalog.Create(), CompleteAssembly(WireShape.Arc));
        session.BeginMeasure();
        session.Click(StudentTestSupport.Over(session.Board, new Hole("a", 10)));
        session.Click(StudentTestSupport.Over(session.Board, new Hole("a", 13)));
        Assert.NotNull(session.ProbeA);
        Assert.NotNull(session.ProbeB);
        using var file = new MemoryStream();
        session.Save(file, null);
        file.Position = 0;
        var loaded = new EditorSession(TestCatalog.Create());
        loaded.Load(file);
        session.Settle();
        loaded.Settle();
        using var live = session.Live;
        using var loadedLive = loaded.Live;
        // Las puntas son la herramienta Medir a medias, como un cable sin soltar: guardar no las quita y abrir empieza sin ellas.
        // Lo que viaja en el .unicomp es la medida anotada (diseno.md, banco y multímetro; criterio de terminado de C4).
        Assert.Equal(EditorMode.Measure, session.Mode);
        Assert.NotNull(session.ProbeA);
        Assert.NotNull(session.ProbeB);
        Assert.Equal(EditorMode.Select, loaded.Mode);
        Assert.Null(loaded.ProbeA);
        Assert.Null(loaded.ProbeB);
        Assert.Equal(session.Views.Assembly.Measurements, loaded.Views.Assembly.Measurements);
        Assert.Single(loaded.Views.Assembly.Measurements);
    }
}
