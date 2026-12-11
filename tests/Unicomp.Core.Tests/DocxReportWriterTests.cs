// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using Unicomp.Core.Bom;
using Unicomp.Core.Editor;
using Unicomp.Core.Guides;
using Unicomp.Core.Report;
using Unicomp.Core.Schematic;
using Unicomp.Core.Serialization;

namespace Unicomp.Core.Tests;

[CollectionDefinition("Docx report", DisableParallelization = true)]
public sealed class DocxReportTestGroup;

[Collection("Docx report")]
public class DocxReportWriterTests
{
    private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace Rel = "http://schemas.openxmlformats.org/package/2006/relationships";
    private static readonly byte[] Png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+aX2kAAAAASUVORK5CYII=");

    private static XElement Xml(ZipArchive zip, string path)
    {
        using var stream = Assert.IsType<ZipArchiveEntry>(zip.GetEntry(path)).Open();
        return XElement.Load(stream);
    }

    [Fact]
    public void Package_has_valid_parts_layout_and_embedded_images_without_personal_metadata()
    {
        var model = new ReportModel
        {
            Title = "Montaje <R> & prueba",
            Student = "Nombre Personal Privado",
            Subject = "Asignatura privada",
            Date = "Fecha privada",
            Notes = "Línea 1\nLínea 2 <&>",
            TopViewPng = Png, PerspectivePng = Png, SchematicPng = Png, ScopeCaptures = [Png],
            Materials = new(["Componente", "Cantidad"], [["R1", "1"]]),
            Connections = new(ConnectionTable.Header, [["c1", "R1.1", "R2.1", "N1", "rojo", "12,5"]]),
            Measurements = new(["Medida", "Esperado", "Medido", "Error %"], [["V1", "5 V", "4,9 V", "2,00"]]),
            Warnings = ["Aviso <&>"], GuideLine = "Guía: 2 de 2 pasos cumplidos",
        };
        using var stream = new MemoryStream(DocxReportWriter.ToDocx(model));
        using var zip = new ZipArchive(stream);
        foreach (var entry in zip.Entries.Where(e => e.FullName.EndsWith(".xml", StringComparison.Ordinal) || e.FullName.EndsWith(".rels", StringComparison.Ordinal)))
            _ = Xml(zip, entry.FullName);
        var types = Xml(zip, "[Content_Types].xml");
        Assert.Contains(types.Elements(), e => (string?)e.Attribute("PartName") == "/word/document.xml");
        var rootRelationships = Xml(zip, "_rels/.rels");
        Assert.Contains(rootRelationships.Elements(), e => (string?)e.Attribute("Target") == "word/document.xml");
        var doc = Xml(zip, "word/document.xml");
        var sections = doc.Descendants(W + "sectPr").ToList();
        Assert.Equal(2, sections.Count);
        Assert.Equal("1", (string?)sections[0].Element(W + "cols")!.Attribute(W + "num"));
        Assert.Equal("2", (string?)sections[1].Element(W + "cols")!.Attribute(W + "num"));
        Assert.Equal("288", (string?)sections[1].Element(W + "cols")!.Attribute(W + "space"));
        Assert.Equal("continuous", (string?)sections[1].Element(W + "type")!.Attribute(W + "val"));
        Assert.All(sections, section =>
        {
            Assert.Equal("12240", (string?)section.Element(W + "pgSz")!.Attribute(W + "w"));
            Assert.Equal("1138", (string?)section.Element(W + "pgMar")!.Attribute(W + "top"));
            Assert.Equal("936", (string?)section.Element(W + "pgMar")!.Attribute(W + "left"));
        });
        var styles = Xml(zip, "word/styles.xml");
        Assert.All(styles.Descendants(W + "rFonts"), f => Assert.Equal("Times New Roman", (string?)f.Attribute(W + "ascii")));
        Assert.Contains(doc.Descendants(W + "smallCaps"), _ => true);
        Assert.Single(doc.Descendants(XName.Get("f", "http://schemas.openxmlformats.org/officeDocument/2006/math")));
        string text = string.Join("\n", doc.Descendants(W + "t").Select(t => t.Value));
        foreach (string heading in new[] { "I. Introducción", "II. Marco teórico", "III. Metodología experimental", "IV. Resultados y análisis", "V. Conclusiones", "Referencias", "TABLA I", "TABLA II", "TABLA III", "Fig. 4.", "Aviso <&>", "Línea 2 <&>" }) Assert.Contains(heading, text);
        var relationships = Xml(zip, "word/_rels/document.xml.rels");
        var media = zip.Entries.Where(e => e.FullName.StartsWith("word/media/", StringComparison.Ordinal)).ToList();
        Assert.Equal(4, media.Count);
        foreach (var blip in doc.Descendants(XName.Get("blip", "http://schemas.openxmlformats.org/drawingml/2006/main")))
        {
            string id = (string)blip.Attribute(R + "embed")!;
            var relation = Assert.Single(relationships.Elements(Rel + "Relationship"), e => (string?)e.Attribute("Id") == id);
            Assert.NotNull(zip.GetEntry("word/" + (string)relation.Attribute("Target")!));
        }
        foreach (var entry in zip.Entries.Where(e => !e.FullName.EndsWith(".png", StringComparison.Ordinal)))
        {
            using var reader = new StreamReader(entry.Open());
            string xml = reader.ReadToEnd();
            foreach (string forbidden in new[] { "unimilitar", "UMNG", "Daniel", "Juan Pablo", "Valero", model.Student, model.Subject, model.Date, "dc:creator" })
                Assert.DoesNotContain(forbidden, xml, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void Sections_control_media_and_data_and_svg_only_has_an_explicit_limitation()
    {
        var model = new ReportModel { Sections = ReportSections.Schematic, SchematicSvg = "<svg/>", TopViewPng = Png, Notes = "Nota omitida", Warnings = ["Aviso omitido"] };
        using var stream = new MemoryStream(DocxReportWriter.ToDocx(model));
        using var zip = new ZipArchive(stream);
        string text = Xml(zip, "word/document.xml").Value;
        Assert.Contains("Core no convierte SVG a PNG", text);
        Assert.DoesNotContain("Nota omitida", text);
        Assert.DoesNotContain("Aviso omitido", text);
        Assert.DoesNotContain(zip.Entries, e => e.FullName.StartsWith("word/media/", StringComparison.Ordinal));
        Assert.DoesNotContain("TABLA", text);
    }

    [Fact]
    public void Empty_report_is_editable_and_writing_leaves_the_stream_open()
    {
        using var stream = new MemoryStream();
        DocxReportWriter.Write(stream, new ReportModel());
        Assert.True(stream.CanWrite);
        stream.Position = 0;
        using var zip = new ZipArchive(stream);
        string text = Xml(zip, "word/document.xml").Value;
        Assert.Contains("No hay medidas anotadas.", text);
        Assert.Contains("Sin capturas del osciloscopio.", text);
        Assert.Contains("Sin avisos", text);
        Assert.Contains("Código de estudiante: __", text);
    }

    [Fact]
    public void Invalid_image_is_rejected_instead_of_producing_a_broken_document()
    {
        Assert.Throws<InvalidDataException>(() => DocxReportWriter.ToDocx(new ReportModel { TopViewPng = [1, 2, 3] }));
    }

    [Theory]
    [InlineData("4,9 V", "5 V", "2,00")]
    [InlineData("1000 mV", "1 V", "0,00")]
    [InlineData("−4,9 V", "-5 V", "2,00")]
    [InlineData("10,2 mA", "10 mA", "2,00")]
    [InlineData("2 kΩ", "2000 Ω", "0,00")]
    [InlineData("120 Hz", "100 Hz", "20,00")]
    [InlineData("1 V~", "1 V", "—")]
    [InlineData("OL", "5 V", "—")]
    [InlineData("1 V", "0 V", "—")]
    [InlineData("1 V", null, "—")]
    [InlineData("1 V", "NaN V", "—")]
    public void Percentage_uses_comparable_units_and_handles_missing_or_zero_references(string actual, string? expected, string result) =>
        Assert.Equal(result, MeasurementTable.ErrorPercent(actual, expected));

    [Fact]
    public void Noted_measurements_keep_the_label_terminals_and_expected_value()
    {
        var table = MeasurementTable.ForReport([new(GuideStep.ParseEnd("R1.1"), GuideStep.ParseEnd("R1.2"), new(5, null, null), "Salida", Expected: "5 V")]);
        Assert.Equal("Salida\nR1.1 / R1.2", table.Rows[0][0]);
        Assert.Equal("5 V", table.Rows[0][1]);
        Assert.Equal("0,00", table.Rows[0][3]);
    }

    [Fact]
    public void Station_guide_exports_its_actual_measurements_and_complete_connection_table()
    {
        var guide = GuideJson.ReadFile(Path.Combine(StudentTestSupport.Root, "guias", "estacion-meteorologica.json"));
        var session = new EditorSession(StudentTestSupport.ExportedCatalog());
        using var live = session.Live;
        var measurements = new List<NotedMeasurement>();
        string? scopeCsv = null;
        GuideReplay.Run(session, guide, i =>
        {
            if (guide.Steps[i] is not { Kind: GuideStepKind.Measure, Function: { } function, Expected: { } expected } step) return;
            Assert.True(session.GuideReadings.TryGetValue(i, out double value));
            string unit = function == MeterFunction.Frequency ? "Hz" : function == MeterFunction.Amps ? "A" : function == MeterFunction.Ohms ? "Ω" : "V";
            measurements.Add(new(GuideStep.ParseEnd(step.From!), GuideStep.ParseEnd(step.To!), new(null, null, null), step.Text,
                Shown: MeterReading.Format(value, unit), Expected: MeterReading.Format(expected, unit)));
            if (step.Instrument == GuideInstrument.Scope) scopeCsv = session.Live.ScopeCsv();
        });
        Assert.True(session.GuideProgress!.Complete);
        var views = session.Views;
        var bom = BillOfMaterials.Build(views.Circuit, views.Layout, views.Catalog);
        var materialRows = bom.Lines.Select(line => (IReadOnlyList<string>)[line.Name, line.Quantity.ToString(CultureInfo.InvariantCulture), line.Value, string.Join(" ", line.References)]).ToList();
        materialRows.AddRange(bom.Wires.Select(wire => (IReadOnlyList<string>)[$"Cable {wire.Color}", wire.Count.ToString(CultureInfo.InvariantCulture), $"{wire.LengthMeters * 100:0.0} cm", ""]));
        var model = new ReportModel
        {
            Title = "Estación meteorológica", BoardName = "Montaje de la guía de estación meteorológica",
            Materials = new(["Componente", "Cantidad", "Valor", "Referencias"], materialRows),
            Connections = ConnectionTable.ForReport(ConnectionTable.Build(views.Circuit, views.Layout, views.Catalog)),
            Measurements = MeasurementTable.ForReport(measurements),
            SchematicSvg = SvgWriter.Write(views.Circuit, views.Schematic, views.Catalog, "none"),
            GuideLine = $"{guide.Title}: {guide.Steps.Count} de {guide.Steps.Count} pasos cumplidos",
            Warnings = session.Warnings.Select(w => w.Message).ToList(),
            Notes = "Lecturas obtenidas al rejugar la guía en el simulador. Completar el análisis experimental.",
        };
        Assert.NotEmpty(model.Measurements.Rows);
        Assert.All(model.Measurements.Rows, row => Assert.NotEqual("—", row[3]));
        using (var stream = new MemoryStream(DocxReportWriter.ToDocx(model)))
        using (var zip = new ZipArchive(stream))
        {
            var tables = Xml(zip, "word/document.xml").Descendants(W + "tbl").ToList();
            Assert.Equal(3, tables.Count);
            Assert.Equal(model.Connections.Rows.Count + 1, tables[1].Elements(W + "tr").Count());
            Assert.Equal(measurements.Count + 1, tables[2].Elements(W + "tr").Count());
        }
        if (Environment.GetEnvironmentVariable("UNICOMP_DOCX_EXAMPLE") is not { Length: > 0 } folder) return;
        string full = Path.GetFullPath(folder);
        Assert.StartsWith(StudentTestSupport.Root + Path.DirectorySeparatorChar, full, StringComparison.OrdinalIgnoreCase);
        Directory.CreateDirectory(full);
        File.WriteAllText(Path.Combine(full, "estacion.svg"), model.SchematicSvg, Encoding.UTF8);
        File.WriteAllText(Path.Combine(full, "estacion.json"), AssemblyJson.Write(views.Assembly), Encoding.UTF8);
        if (scopeCsv is not null) File.WriteAllText(Path.Combine(full, "osciloscopio.csv"), scopeCsv, Encoding.UTF8);
        byte[]? Image(string name) => File.Exists(Path.Combine(full, name)) ? File.ReadAllBytes(Path.Combine(full, name)) : null;
        model.TopViewPng = Image("cenital.png");
        model.PerspectivePng = Image("perspectiva.png");
        model.SchematicPng = Image("esquema.png");
        if (Image("osciloscopio.png") is { } scope) model.ScopeCaptures = [scope];
        File.WriteAllBytes(Path.Combine(full, "estacion-ieee.docx"), DocxReportWriter.ToDocx(model));
    }
}
