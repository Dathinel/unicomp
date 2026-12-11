// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text;
using Unicomp.Core.Bom;
using Unicomp.Core.Editor;
using Unicomp.Core.Nets;
using Unicomp.Core.Schematic;
using Unicomp.Core.Serialization;
using Unicomp.Core.Warnings;

namespace Unicomp.Core.Report;

/// <summary>Secciones que el alumno marca en la página Informe (diseno.md §3.8, D1).</summary>
[Flags]
public enum ReportSections
{
    None = 0,
    TopView = 1,
    Perspective = 2,
    Schematic = 4,
    Materials = 8,
    Measurements = 16,
    Scope = 32,
    Warnings = 64,
    Guide = 128,
    Notes = 256,
    Connections = 512,
    /// <summary>Anexo de comentarios resueltos del equipo (§8.2); apagado por defecto: no entra en <see cref="All"/>.</summary>
    Comments = 1024,
    Authorship = 2048,
    All = TopView | Perspective | Schematic | Materials | Measurements | Scope | Warnings | Guide | Notes | Connections,
}

/// <summary>Tabla ya maquetada (cabecera y filas de texto) para las secciones de materiales y medidas.</summary>
public sealed record ReportTable(IReadOnlyList<string> Header, IReadOnlyList<IReadOnlyList<string>> Rows);

/// <summary>Los datos del informe ya recogidos; la vista los enseña y el escritor los vuelca a HTML.</summary>
public sealed class ReportModel
{
    /// <summary>Datos comunes del menú y de export.report; las capturas y preferencias las aporta la ventana.</summary>
    public static ReportModel From(EditorSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        var views = session.Views;
        var assembly = views.Assembly;
        return new ReportModel
        {
            Title = views.Circuit.Name,
            Student = assembly.Student,
            Subject = assembly.Subject,
            Date = assembly.ReportDate.Length > 0 ? assembly.ReportDate : ReportWriter.DateLabel(DateTime.Now),
            Notes = assembly.Notes,
            BoardName = (session.Board.Boards.Count == 1 ? "Protoboard " : "Protoboards ") + string.Join(" + ", session.Board.Boards.Select(b => b.Kind == BreadboardKind.Points400 ? "400" : "830")),
            SchematicSvg = SvgWriter.Write(views.Circuit, views.Schematic, views.Catalog, "none"),
            Materials = BillOfMaterials.ForReport(BillOfMaterials.Build(views.Circuit, views.Layout, views.Catalog)),
            Connections = ConnectionTable.ForReport(ConnectionTable.Build(views.Circuit, views.Layout, views.Catalog)),
            Measurements = MeasurementTable.ForReport(assembly.Measurements),
            Warnings = session.Warnings.Select(w => WarningTexts.Explain(w) is { } e ? $"{e.Title} — {e.What}" : w.Message).ToList(),
            GuideLine = session.Guide is { } guide ? $"{guide.Title}: {session.GuideProgress?.Done.Count(d => d) ?? 0} de {guide.Steps.Count} pasos cumplidos" : null,
        };
    }

    public string Title { get; set; } = "";
    public string Student { get; set; } = "";
    public string Subject { get; set; } = "";
    public string Date { get; set; } = "";
    public string Notes { get; set; } = "";
    public string BoardName { get; set; } = "";
    public ReportSections Sections { get; set; } = ReportSections.All;
    public byte[]? TopViewPng { get; set; }
    public byte[]? PerspectivePng { get; set; }
    /// <summary>El marcado <c>&lt;svg&gt;</c> del esquema, incrustado tal cual (sin declaración XML).</summary>
    public string? SchematicSvg { get; set; }
    /// <summary>Captura rasterizada del esquema para Word; Core no convierte SVG a PNG.</summary>
    public byte[]? SchematicPng { get; set; }
    public ReportTable? Materials { get; set; }
    public ReportTable? Connections { get; set; }
    public ReportTable? Measurements { get; set; }
    public IReadOnlyList<byte[]> ScopeCaptures { get; set; } = [];
    /// <summary>Avisos pendientes redactados (título — qué pasa); vacío si el montaje está limpio.</summary>
    public IReadOnlyList<string> Warnings { get; set; } = [];
    /// <summary>«LED básico: 5 de 5 pasos cumplidos» o null si no hay guía abierta.</summary>
    public string? GuideLine { get; set; }
    /// <summary>Los hilos resueltos del equipo para el anexo (sobre qué, la conversación y quién lo resolvió); null sin proyecto en carpeta.</summary>
    public ReportTable? Comments { get; set; }
    public ReportTable? Authorship { get; set; }
}

/// <summary>
/// El informe HTML autocontenido (D1): estilo propio, figuras como <c>data:</c> y el esquema como SVG en línea;
/// se abre en Edge sin red y se imprime a PDF desde el navegador. Sin WebView2 ni librerías de PDF.
/// </summary>
public static class ReportWriter
{
    /// <summary>El estilo incrustado en el informe; también lo usa la prueba de referencia.</summary>
    public const string StyleSheet = """
        body{font-family:'Segoe UI',system-ui,sans-serif;color:#1c1c1c;background:#f6f6f6;margin:0;padding:24px}
        main{max-width:900px;margin:0 auto}
        h1{font-size:26px;margin:0}
        h2{font-size:17px;margin:0 0 10px;border-bottom:2px solid #0a6ebd;padding-bottom:4px;color:#0a6ebd}
        .meta{color:#555;margin:6px 0 24px}
        section{background:#fff;border:1px solid #ddd;border-radius:6px;padding:16px;margin:0 0 16px}
        figure{margin:0 0 12px;text-align:center}
        img{max-width:100%;border:1px solid #ccc;background:#fff}
        figcaption{font-size:12px;color:#555;margin-top:4px}
        svg{max-width:100%;height:auto;display:block;margin:0 auto}
        table{border-collapse:collapse;width:100%;font-size:13px}
        th,td{border:1px solid #ccc;padding:5px 8px;text-align:left}
        th{background:#eef4f8}
        ul{margin:6px 0;padding-left:22px}
        footer{color:#777;font-size:12px;text-align:center;margin-top:18px}
        @media print{body{background:#fff;padding:0}section{break-inside:avoid;border:0;padding:8px 0}}
        """;

    /// <summary>Meses en español para la fecha del informe: la app compila con globalización invariable y un «es-ES» daría el mes en inglés.</summary>
    private static readonly string[] Months =
        ["enero", "febrero", "marzo", "abril", "mayo", "junio", "julio", "agosto", "septiembre", "octubre", "noviembre", "diciembre"];

    /// <summary>«6 de noviembre de 2026» — la fecha sugerida del informe, correcta con `InvariantGlobalization`.</summary>
    public static string DateLabel(DateTime date) => $"{date.Day} de {Months[date.Month - 1]} de {date.Year}";

    /// <summary>El documento completo, determinista: mismo modelo, mismo texto (la prueba lo compara con la referencia).</summary>
    public static string ToHtml(ReportModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        var s = model.Sections;
        var html = new StringBuilder();
        html.Append("<!DOCTYPE html>\n<html lang=\"es\">\n<head>\n<meta charset=\"utf-8\">\n");
        html.Append("<meta name=\"viewport\" content=\"width=device-width,initial-scale=1\">\n");
        html.Append("<title>").Append(Escape(model.Title)).Append("</title>\n<style>\n").Append(StyleSheet.ReplaceLineEndings("\n")).Append("\n</style>\n</head>\n<body>\n<main>\n");
        html.Append("<header>\n<h1>").Append(Escape(model.Title)).Append("</h1>\n");
        string meta = string.Join(" · ", new[] { model.Student, model.Subject, model.Date }.Where(t => t.Length > 0));
        if (model.BoardName.Length > 0)
        {
            meta += (meta.Length > 0 ? " · " : "") + model.BoardName;
        }

        html.Append("<p class=\"meta\">").Append(Escape(meta)).Append("</p>\n</header>\n");
        if (s.HasFlag(ReportSections.TopView) || s.HasFlag(ReportSections.Perspective))
        {
            html.Append("<section>\n<h2>Montaje</h2>\n");
            if (s.HasFlag(ReportSections.TopView) && model.TopViewPng is { } top)
            {
                Figure(html, top, "Vista cenital");
            }

            if (s.HasFlag(ReportSections.Perspective) && model.PerspectivePng is { } perspective)
            {
                Figure(html, perspective, "Vista en perspectiva");
            }

            html.Append("</section>\n");
        }

        if (s.HasFlag(ReportSections.Schematic) && model.SchematicSvg is { } svg)
        {
            html.Append("<section>\n<h2>Esquema</h2>\n").Append(InlineSvg(svg)).Append("</section>\n");
        }

        if (s.HasFlag(ReportSections.Materials))
        {
            html.Append("<section>\n<h2>Lista de materiales</h2>\n");
            Table(html, model.Materials, "El montaje no tiene piezas ni cables.");
            html.Append("</section>\n");
        }

        if (s.HasFlag(ReportSections.Connections))
        {
            html.Append("<section>\n<h2>Tabla de conexiones</h2>\n");
            Table(html, model.Connections, "El montaje no tiene conexiones.");
            html.Append("</section>\n");
        }

        if (s.HasFlag(ReportSections.Measurements))
        {
            html.Append("<section>\n<h2>Medidas</h2>\n");
            Table(html, model.Measurements, "No hay medidas anotadas.");
            html.Append("</section>\n");
        }

        if (s.HasFlag(ReportSections.Scope))
        {
            html.Append("<section>\n<h2>Osciloscopio</h2>\n");
            if (model.ScopeCaptures.Count == 0)
            {
                html.Append("<p>Sin capturas del osciloscopio.</p>\n");
            }

            foreach (var capture in model.ScopeCaptures)
            {
                Figure(html, capture, "Captura del osciloscopio");
            }

            html.Append("</section>\n");
        }

        if (s.HasFlag(ReportSections.Warnings))
        {
            html.Append("<section>\n<h2>Avisos pendientes</h2>\n");
            if (model.Warnings.Count == 0)
            {
                html.Append("<p>Sin avisos: el montaje está limpio.</p>\n");
            }
            else
            {
                html.Append("<ul>\n");
                foreach (var warning in model.Warnings)
                {
                    html.Append("<li>").Append(Escape(warning)).Append("</li>\n");
                }

                html.Append("</ul>\n");
            }

            html.Append("</section>\n");
        }

        if (s.HasFlag(ReportSections.Guide))
        {
            html.Append("<section>\n<h2>Guía</h2>\n<p>").Append(Escape(model.GuideLine ?? "Sin guía abierta.")).Append("</p>\n</section>\n");
        }

        if (s.HasFlag(ReportSections.Notes))
        {
            html.Append("<section>\n<h2>Notas</h2>\n<p>");
            html.Append(model.Notes.Length == 0 ? "Sin notas." : Escape(model.Notes).Replace("\n", "<br>\n"));
            html.Append("</p>\n</section>\n");
        }

        if (s.HasFlag(ReportSections.Comments))
        {
            html.Append("<section>\n<h2>Anexo: comentarios resueltos</h2>\n");
            Table(html, model.Comments, "No hay comentarios resueltos.");
            html.Append("</section>\n");
        }

        if (s.HasFlag(ReportSections.Authorship))
        {
            html.Append("<section>\n<h2>Quién hizo qué</h2>\n");
            Table(html, model.Authorship, "No hay partes ni historial declarados.");
            html.Append("<p>").Append(Collab.ProjectTeam.AuthorshipNote).Append("</p>\n</section>\n");
        }
        html.Append("</main>\n<footer>Informe generado con Unicomp, montajes electrónicos en 3D.</footer>\n</body>\n</html>\n");
        return html.ToString();
    }

    private static void Figure(StringBuilder html, byte[] png, string caption)
    {
        html.Append("<figure><img src=\"data:image/png;base64,").Append(Convert.ToBase64String(png)).Append("\" alt=\"")
            .Append(Escape(caption)).Append("\">\n<figcaption>").Append(Escape(caption)).Append("</figcaption></figure>\n");
    }

    private static void Table(StringBuilder html, ReportTable? table, string empty)
    {
        if (table is null || table.Rows.Count == 0)
        {
            html.Append("<p>").Append(empty).Append("</p>\n");
            return;
        }

        html.Append("<table>\n<tr>");
        foreach (var cell in table.Header)
        {
            html.Append("<th>").Append(Escape(cell)).Append("</th>");
        }

        html.Append("</tr>\n");
        foreach (var row in table.Rows)
        {
            html.Append("<tr>");
            foreach (var cell in row)
            {
                html.Append("<td>").Append(Escape(cell).Replace("\n", "<br>", StringComparison.Ordinal)).Append("</td>");
            }

            html.Append("</tr>\n");
        }

        html.Append("</table>\n");
    }

    /// <summary>El SVG se incrusta sin su declaración XML (la regla D4 de fondo «none» ya la trae el escritor).</summary>
    private static string InlineSvg(string svg)
    {
        int start = svg.IndexOf("<svg", StringComparison.Ordinal);
        return (start < 0 ? svg : svg[start..]) + "\n";
    }

    public static string Escape(string text) =>
        text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");
}
