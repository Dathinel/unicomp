// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text;
using Unicomp.Core.Report;

namespace Unicomp.Core.Tests;

public class ReportWriterTests
{
    private static ReportModel Sample() => new()
    {
        Title = "LED básico",
        Student = "Daniel",
        Subject = "Micros",
        Date = "1 de noviembre de 2026",
        BoardName = "Protoboard 830",
        Notes = "Primera línea\nsegunda línea",
        TopViewPng = [1, 2, 3],
        PerspectivePng = [4, 5],
        SchematicSvg = "<?xml version=\"1.0\"?>\n<svg viewBox=\"0 0 10 10\"><rect width=\"10\" height=\"10\"/></svg>",
        Materials = new ReportTable(["Material", "Cantidad"], [["Resistencia 330 Ω", "1"]]),
        Connections = new ReportTable(ConnectionTable.Header, [["c1", "V1.+", "c10", "5 V", "rojo", "12,5"]]),
        Measurements = new ReportTable(["Puntos", "Lectura"], [["c1 — c2", "5,00 V"]]),
        ScopeCaptures = [[9, 9]],
        Warnings = ["LED1 sin resistencia — se quema"],
        GuideLine = "LED básico: 5 de 5 pasos cumplidos",
    };

    [Fact]
    public void Informe_Coincide_Con_La_Referencia()
    {
        var model = new ReportModel
        {
            Title = "Prueba",
            Student = "Ana",
            Subject = "Taller",
            Date = "2 de noviembre de 2026",
            TopViewPng = [1],
            Materials = new ReportTable(["Material", "Cantidad"], [["LED", "2"]]),
            Warnings = [],
            Sections = ReportSections.TopView | ReportSections.Materials | ReportSections.Warnings,
        };
        string html = ReportWriter.ToHtml(model);
        string expected = $"""
            <!DOCTYPE html>
            <html lang="es">
            <head>
            <meta charset="utf-8">
            <meta name="viewport" content="width=device-width,initial-scale=1">
            <title>Prueba</title>
            <style>
            {ReportWriter.StyleSheet}
            </style>
            </head>
            <body>
            <main>
            <header>
            <h1>Prueba</h1>
            <p class="meta">Ana · Taller · 2 de noviembre de 2026</p>
            </header>
            <section>
            <h2>Montaje</h2>
            <figure><img src="data:image/png;base64,AQ==" alt="Vista cenital">
            <figcaption>Vista cenital</figcaption></figure>
            </section>
            <section>
            <h2>Lista de materiales</h2>
            <table>
            <tr><th>Material</th><th>Cantidad</th></tr>
            <tr><td>LED</td><td>2</td></tr>
            </table>
            </section>
            <section>
            <h2>Avisos pendientes</h2>
            <p>Sin avisos: el montaje está limpio.</p>
            </section>
            </main>
            <footer>Informe generado con Unicomp, montajes electrónicos en 3D.</footer>
            </body>
            </html>

            """;
        Assert.Equal(expected.ReplaceLineEndings("\n"), html);
    }

    [Fact]
    public void Informe_Escribe_Todas_Las_Secciones()
    {
        string html = ReportWriter.ToHtml(Sample());
        foreach (string section in new[] { "<h2>Montaje</h2>", "<h2>Esquema</h2>", "<h2>Lista de materiales</h2>", "<h2>Tabla de conexiones</h2>", "<h2>Medidas</h2>", "<h2>Osciloscopio</h2>", "<h2>Avisos pendientes</h2>", "<h2>Guía</h2>", "<h2>Notas</h2>" })
        {
            Assert.Contains(section, html);
        }

        Assert.Contains("data:image/png;base64,AQID", html);
        Assert.Contains("<svg viewBox=\"0 0 10 10\">", html);
        Assert.DoesNotContain("<?xml", html);
        Assert.Contains("Primera línea<br>\nsegunda línea", html);
        Assert.Contains("LED básico: 5 de 5 pasos cumplidos", html);
    }

    [Fact]
    public void Informe_Solo_Las_Secciones_Elegidas()
    {
        var model = Sample();
        model.Sections = ReportSections.Schematic | ReportSections.Notes;
        string html = ReportWriter.ToHtml(model);
        Assert.Contains("<h2>Esquema</h2>", html);
        Assert.Contains("<h2>Notas</h2>", html);
        foreach (string section in new[] { "<h2>Montaje</h2>", "<h2>Lista de materiales</h2>", "<h2>Medidas</h2>", "<h2>Osciloscopio</h2>", "<h2>Avisos pendientes</h2>", "<h2>Guía</h2>" })
        {
            Assert.DoesNotContain(section, html);
        }
    }

    [Fact]
    public void Connection_table_is_optional_and_escapes_its_cells()
    {
        var model = Sample();
        model.Connections = new ReportTable(ConnectionTable.Header, [["c<1>", "U1.\"+\"", "Placa 2 · a10", "A&B", "rojo", "12,5"]]);
        model.Sections = ReportSections.Connections;
        string html = ReportWriter.ToHtml(model);
        Assert.Contains("<h2>Tabla de conexiones</h2>", html);
        Assert.Contains("<th>Largo estimado (cm)</th>", html);
        Assert.Contains("<td>c&lt;1&gt;</td><td>U1.&quot;+&quot;</td><td>Placa 2 · a10</td><td>A&amp;B</td>", html);
        model.Sections = ReportSections.Materials;
        Assert.DoesNotContain("Tabla de conexiones", ReportWriter.ToHtml(model));
        model.Sections = ReportSections.Connections;
        model.Connections = ConnectionTable.ForReport([]);
        Assert.Contains("El montaje no tiene conexiones.", ReportWriter.ToHtml(model));
    }

    [Fact]
    public void Informe_Escapa_El_Texto()
    {
        var model = new ReportModel { Title = "R<1> & \"LED\"", Student = "A&B", Sections = ReportSections.None };
        string html = ReportWriter.ToHtml(model);
        Assert.Contains("R&lt;1&gt; &amp; &quot;LED&quot;", html);
        Assert.Contains("A&amp;B", html);
    }

    [Fact]
    public void Fecha_Del_Informe_En_Espanol_Con_Globalizacion_Invariable()
    {
        // La app compila con InvariantGlobalization: un «es-ES» daría «November» (revisión de bloque D1).
        Assert.Equal("6 de noviembre de 2026", ReportWriter.DateLabel(new DateTime(2026, 11, 6)));
        Assert.Equal("1 de enero de 2027", ReportWriter.DateLabel(new DateTime(2027, 1, 1)));
    }

    [Fact]
    public void Informe_Pesa_Menos_De_Dos_MB()
    {
        // Un PNG del tamaño de las capturas de la autoprueba (≈400 KB cada una en el peor caso; las reales pesan bastante menos).
        var model = Sample();
        byte[] big = new byte[400_000];
        new Random(1).NextBytes(big);
        model.TopViewPng = big;
        model.PerspectivePng = big;
        model.ScopeCaptures = [big];
        string html = ReportWriter.ToHtml(model);
        int bytes = Encoding.UTF8.GetByteCount(html);
        Assert.True(bytes < 2_000_000, $"El informe pesa {bytes} bytes con capturas de 400 KB cada una.");
    }
}
