// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using Unicomp.Core.Bom;
using Unicomp.Core.Circuit;
using Unicomp.Core.Editor;
using Unicomp.Core.Nets;
using Unicomp.Core.Report;
using Unicomp.Core.Serialization;

namespace Unicomp.Core.Tests;

public class StudentExportTests
{
    [Theory]
    [InlineData("<valor>", "<valor>")]
    [InlineData("Ana & Muñoz", "Ana & Muñoz")]
    [InlineData("\"tensión\"", "\"\"\"tensión\"\"\"")]
    [InlineData("línea uno\nlínea dos", "\"línea uno\nlínea dos\"")]
    [InlineData("línea uno\rlínea dos", "\"línea uno\rlínea dos\"")]
    [InlineData("1;2", "\"1;2\"")]
    [InlineData("diseño y electrónica", "diseño y electrónica")]
    public void Material_CSV_preserves_special_characters_in_every_text_column(string text, string encoded)
    {
        var bom = new BomList([new(text, 2, text, [text])], [new(text, 3, 0.125f)]);
        string expected = $"Componente;Cantidad;Valor;Referencias\n{encoded};2;{encoded};{encoded}\n\nCable;Cantidad;Largo total (cm)\n{encoded};3;12.5\n";
        Assert.Equal(expected.ReplaceLineEndings(Environment.NewLine), BillOfMaterials.Csv(bom).ReplaceLineEndings(Environment.NewLine));
    }

    [Theory]
    [InlineData("<valor>", "<valor>")]
    [InlineData("Ana & Muñoz", "Ana & Muñoz")]
    [InlineData("\"sonda\"", "\"\"\"sonda\"\"\"")]
    [InlineData("caída\nmedida", "\"caída\nmedida\"")]
    [InlineData("caída\rmedida", "\"caída\rmedida\"")]
    [InlineData("R;ñ", "\"R;ñ\"")]
    public void Measurement_CSV_escapes_labels_and_terminal_references_with_exact_columns(string text, string encoded)
    {
        var measure = new NotedMeasurement(Terminal.Of(new PinRef(text, "1")), Terminal.Of(new Hole("a", 1)), new(1.25, null, null), text, new DateTime(2026, 11, 11, 12, 34, 56));
        string terminal = encoded.StartsWith('"') ? encoded[..^1] + ".1\"" : encoded + ".1";
        string expected = $"Etiqueta;Punta +;Punta -;Voltios;Amperios;Ohmios;Hora;Función;Mostrado;Esperado\n{encoded};{terminal};a1;1.25;;;2026-11-11 12:34:56;V⎓;1,25 V;\n";
        Assert.Equal(expected.ReplaceLineEndings(Environment.NewLine), MeasurementsCsv.Write([measure]).ReplaceLineEndings(Environment.NewLine));
    }

    [Theory]
    [InlineData("<script>ñ</script>", "&lt;script&gt;ñ&lt;/script&gt;")]
    [InlineData("A&B", "A&amp;B")]
    [InlineData("\"tensión\"", "&quot;tensión&quot;")]
    [InlineData("Muñoz; electrónica", "Muñoz; electrónica")]
    public void HTML_escapes_table_cells_headers_warnings_and_guide_text(string text, string escaped)
    {
        var model = new ReportModel
        {
            Title = "Informe",
            Sections = ReportSections.Materials | ReportSections.Measurements | ReportSections.Warnings | ReportSections.Guide | ReportSections.Notes,
            Materials = new([text], [[text]]),
            Measurements = new([text], [[text]]),
            Warnings = [text],
            GuideLine = text,
            Notes = text + "\nsegunda línea",
        };
        string html = ReportWriter.ToHtml(model);
        Assert.Equal(2, html.Split("<th>" + escaped + "</th>", StringSplitOptions.None).Length - 1);
        Assert.Equal(2, html.Split("<td>" + escaped + "</td>", StringSplitOptions.None).Length - 1);
        Assert.Contains("<li>" + escaped + "</li>", html, StringComparison.Ordinal);
        Assert.Contains("<p>" + escaped + "</p>", html, StringComparison.Ordinal);
        Assert.Contains("<p>" + escaped + "<br>\nsegunda línea</p>", html, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("en-US")]
    [InlineData("es-CO")]
    [InlineData("de-DE")]
    public void Both_CSV_exports_use_fixed_decimal_points_and_exact_totals(string culture)
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
            var bom = new BomList([new("Resistencia ñ", 7, "1.25 Ω", ["R1", "R2"])], [new("rojo", 2, 0.125f), new("negro", 1, 0.25f)]);
            Assert.Equal("Componente;Cantidad;Valor;Referencias\nResistencia ñ;7;1.25 Ω;R1 R2\n\nCable;Cantidad;Largo total (cm)\nrojo;2;12.5\nnegro;1;25.0\n", BillOfMaterials.Csv(bom).ReplaceLineEndings("\n"));
            var measurement = new NotedMeasurement(Terminal.Of(new Hole("a", 1)), Terminal.Of(new Hole("a", 2)), new(1.25, null, null), "ñ");
            Assert.Equal("Etiqueta;Punta +;Punta -;Voltios;Amperios;Ohmios;Hora;Función;Mostrado;Esperado\nñ;a1;a2;1.25;;;;V⎓;1,25 V;\n", MeasurementsCsv.Write([measurement]).ReplaceLineEndings("\n"));
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }

    [Fact]
    public void Material_quantities_separate_instance_values_and_preserve_all_references()
    {
        var catalog = TestCatalog.Create();
        var circuit = new Circuit.Circuit();
        for (int i = 1; i <= 15; i++) circuit.Components.Add(new("R" + i, "resistencia_330", i <= 5 ? null : i <= 8 ? 1000 : 4700));
        var bom = BillOfMaterials.Build(circuit, new Layout3D.Layout3D(), catalog);
        Assert.Equal(3, bom.Components.Count);
        Assert.Equal(new[] { 5, 3, 7 }, bom.Components.Select(line => line.Quantity));
        Assert.Equal(new[] { "330 Ω", "1 kΩ", "4,7 kΩ" }, bom.Components.Select(line => line.Value));
        Assert.Equal(15, bom.Components.Sum(line => line.Quantity));
        Assert.Equal(circuit.Components.Select(component => component.Reference), bom.Components.SelectMany(line => line.References));
        Assert.Empty(bom.Wires);
    }
}
