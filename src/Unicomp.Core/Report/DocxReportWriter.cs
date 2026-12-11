// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;

namespace Unicomp.Core.Report;

/// <summary>Informe IEEE editable en OpenXML, sin Office, reflexión ni dependencias externas.</summary>
public static class DocxReportWriter
{
    private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace Rel = "http://schemas.openxmlformats.org/package/2006/relationships";
    private static readonly XNamespace Ct = "http://schemas.openxmlformats.org/package/2006/content-types";
    private static readonly XNamespace M = "http://schemas.openxmlformats.org/officeDocument/2006/math";
    private static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private static readonly XNamespace Wp = "http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing";
    private static readonly XNamespace Pic = "http://schemas.openxmlformats.org/drawingml/2006/picture";
    private const int ColumnWidth = 5040;
    private static readonly string[] BorderSides = ["top", "left", "bottom", "right", "insideH", "insideV"];

    public static byte[] ToDocx(ReportModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        using var output = new MemoryStream();
        Write(output, model);
        return output.ToArray();
    }

    /// <summary>Deja abierto el destino. Los campos personales de ReportModel nunca se exportan.</summary>
    public static void Write(Stream destination, ReportModel model)
    {
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(model);
        using var zip = new ZipArchive(destination, ZipArchiveMode.Create, leaveOpen: true);
        var relationships = new XElement(Rel + "Relationships",
            Relationship("styles", "styles", "styles.xml"),
            Relationship("header", "header", "header1.xml"));
        var body = new XElement(W + "body");
        var document = new XElement(W + "document", new XAttribute(XNamespace.Xmlns + "w", W),
            new XAttribute(XNamespace.Xmlns + "r", R), new XAttribute(XNamespace.Xmlns + "m", M), body);
        var writer = new DocumentBuilder(zip, body, relationships);
        writer.Build(model);
        AddXml(zip, "[Content_Types].xml", new XElement(Ct + "Types",
            new XElement(Ct + "Default", new XAttribute("Extension", "rels"), new XAttribute("ContentType", "application/vnd.openxmlformats-package.relationships+xml")),
            new XElement(Ct + "Default", new XAttribute("Extension", "xml"), new XAttribute("ContentType", "application/xml")),
            new XElement(Ct + "Default", new XAttribute("Extension", "png"), new XAttribute("ContentType", "image/png")),
            ContentType("/word/document.xml", "document.main"), ContentType("/word/styles.xml", "styles"), ContentType("/word/header1.xml", "header")));
        AddXml(zip, "_rels/.rels", new XElement(Rel + "Relationships", Relationship("document", "officeDocument", "word/document.xml")));
        AddXml(zip, "word/document.xml", document);
        AddXml(zip, "word/_rels/document.xml.rels", relationships);
        AddXml(zip, "word/styles.xml", Styles());
        AddXml(zip, "word/header1.xml", Header());
    }

    private static XElement ContentType(string part, string kind) => new(Ct + "Override",
        new XAttribute("PartName", part), new XAttribute("ContentType", $"application/vnd.openxmlformats-officedocument.wordprocessingml.{kind}+xml"));

    private static XElement Relationship(string id, string type, string target) => new(Rel + "Relationship",
        new XAttribute("Id", id), new XAttribute("Type", R.NamespaceName + "/" + type), new XAttribute("Target", target));

    private static void AddXml(ZipArchive zip, string path, XElement element)
    {
        // CT_PPr exige este orden aunque Word tolere propiedades desordenadas.
        foreach (var properties in element.DescendantsAndSelf(W + "pPr"))
        {
            var ordered = properties.Elements().OrderBy(e => e.Name.LocalName switch
            {
                "pStyle" => 0, "keepNext" => 1, "widowControl" => 2, "pBdr" => 3,
                "tabs" => 4, "spacing" => 5, "ind" => 6, "jc" => 7, "sectPr" => 8, _ => 9,
            }).ToList();
            properties.ReplaceNodes(ordered);
        }
        using var stream = zip.CreateEntry(path).Open();
        using var writer = new StreamWriter(stream, new UTF8Encoding(false));
        writer.Write("<?xml version=\"1.0\" encoding=\"utf-8\" standalone=\"yes\"?>");
        writer.Write(element.ToString(SaveOptions.DisableFormatting));
    }

    private static XElement Val(string name, object value) => new(W + name, new XAttribute(W + "val", value));
    private static XElement Fonts() => new(W + "rFonts", new XAttribute(W + "ascii", "Times New Roman"),
        new XAttribute(W + "hAnsi", "Times New Roman"), new XAttribute(W + "eastAsia", "Times New Roman"), new XAttribute(W + "cs", "Times New Roman"));

    private static XElement Run(string text, int size = 20, bool bold = false, bool italic = false, bool smallCaps = false, bool placeholder = false) =>
        new(W + "r", new XElement(W + "rPr", Fonts(), bold ? new XElement(W + "b") : null,
            italic ? new XElement(W + "i") : null, smallCaps ? new XElement(W + "smallCaps") : null,
            placeholder ? Val("color", "7F7F7F") : null, Val("sz", size), Val("szCs", size)),
            text.ReplaceLineEndings("\n").Split('\n').Select((line, i) => new object?[]
            { i > 0 ? new XElement(W + "br") : null, new XElement(W + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), line) }));

    private static XElement Paragraph(string text, string style = "Normal", int size = 20, bool bold = false, bool italic = false, bool smallCaps = false, bool placeholder = false) =>
        new(W + "p", new XElement(W + "pPr", Val("pStyle", style)), Run(text, size, bold, italic, smallCaps, placeholder));

    private static XElement Section(int columns, bool continuous) => new(W + "sectPr",
        new XElement(W + "headerReference", new XAttribute(W + "type", "default"), new XAttribute(R + "id", "header")),
        continuous ? Val("type", "continuous") : null,
        new XElement(W + "pgSz", new XAttribute(W + "w", 12240), new XAttribute(W + "h", 15840)),
        new XElement(W + "pgMar", new XAttribute(W + "top", 1138), new XAttribute(W + "bottom", 1008),
            new XAttribute(W + "left", 936), new XAttribute(W + "right", 936), new XAttribute(W + "header", 432), new XAttribute(W + "footer", 432), new XAttribute(W + "gutter", 0)),
        new XElement(W + "cols", new XAttribute(W + "num", columns), new XAttribute(W + "space", 288)));

    private static XElement Styles()
    {
        XElement Style(string id, params object[] properties) => new(W + "style", new XAttribute(W + "type", "paragraph"), new XAttribute(W + "styleId", id),
            Val("name", id), id != "Normal" ? Val("basedOn", "Normal") : new XAttribute(W + "default", "1"), new XElement(W + "pPr", properties));
        XElement Spacing(int before, int after) => new(W + "spacing", new XAttribute(W + "before", before), new XAttribute(W + "after", after), new XAttribute(W + "line", 240), new XAttribute(W + "lineRule", "auto"));
        return new(W + "styles", new XElement(W + "docDefaults",
            new XElement(W + "rPrDefault", new XElement(W + "rPr", Fonts(), Val("sz", 20), Val("szCs", 20), Val("lang", "es-CO"))),
            new XElement(W + "pPrDefault", new XElement(W + "pPr", Spacing(0, 0)))),
            Style("Normal", Val("jc", "both"), new XElement(W + "ind", new XAttribute(W + "firstLine", 202)), new XElement(W + "widowControl")),
            Style("Front", Val("jc", "center"), new XElement(W + "ind", new XAttribute(W + "firstLine", 0)), Spacing(0, 40)),
            Style("Abstract", Spacing(0, 80)),
            Style("Heading", new XElement(W + "keepNext"), Val("jc", "center"), new XElement(W + "ind", new XAttribute(W + "firstLine", 0)), Spacing(200, 80)),
            Style("Subheading", new XElement(W + "keepNext"), Val("jc", "left"), new XElement(W + "ind", new XAttribute(W + "firstLine", 0)), Spacing(140, 60)),
            Style("Caption", Val("jc", "center"), new XElement(W + "ind", new XAttribute(W + "firstLine", 0)), Spacing(60, 120)),
            Style("TableTitle", new XElement(W + "keepNext"), Val("jc", "center"), new XElement(W + "ind", new XAttribute(W + "firstLine", 0)), Spacing(80, 20)),
            Style("Cell", Val("jc", "center"), new XElement(W + "ind", new XAttribute(W + "firstLine", 0)), Spacing(0, 0)));
    }

    private static XElement Header()
    {
        XElement Line(string text, string right, bool border)
        {
            var p = Paragraph(text, "Front", 18);
            p.Element(W + "pPr")!.Add(
                border ? new XElement(W + "pBdr", Border("bottom", "000000", 6)) : null,
                new XElement(W + "tabs", new XElement(W + "tab", new XAttribute(W + "val", "right"), new XAttribute(W + "pos", 10368))),
                Val("jc", "left"));
            p.Add(new XElement(W + "r", new XElement(W + "tab")), Run(right, 18));
            return p;
        }
        return new(W + "hdr", Line("INFORME DE PRÁCTICA DE LABORATORIO", "Versión 1.0", false),
            Line("PROGRAMA DE INGENIERÍA", "Periodo: __________", true));
    }

    private static XElement Border(string side, string color, int size) => new(W + side,
        new XAttribute(W + "val", "single"), new XAttribute(W + "sz", size), new XAttribute(W + "color", color));

    private sealed class DocumentBuilder(ZipArchive zip, XElement body, XElement relationships)
    {
        private int _figure;
        private int _table;
        private int _subheading;

        public void Build(ReportModel model)
        {
            body.Add(Paragraph((model.Title.Length > 0 ? model.Title : "Informe del montaje").ToUpperInvariant(), "Front", 40));
            body.Add(Paragraph("Autores: ______________________________", "Front", 22));
            body.Add(Paragraph("Correos: ______________________________", "Front"));
            body.Add(Paragraph("Docente: ______________________________", "Front"));
            body.Add(Paragraph("Código de estudiante: __________________", "Front"));
            body.Add(Paragraph("Asignatura: ___________________________", "Front"));
            body.Add(Paragraph("Fecha: _______________________________", "Front"));
            foreach (string label in new[] { "Resumen—", "Palabras clave—", "Abstract—", "Keywords—" })
            {
                var p = new XElement(W + "p", new XElement(W + "pPr", Val("pStyle", "Abstract")), Run(label, 18, bold: true, italic: true),
                    Run(" [Completar]", 18, italic: true, placeholder: true));
                if (label == "Keywords—") p.Element(W + "pPr")!.Add(Val("jc", "left"), Section(1, false));
                body.Add(p);
            }
            Heading("I. Introducción");
            Placeholder("Completar el contexto, el propósito y los objetivos del montaje.");
            Heading("II. Marco teórico");
            Placeholder("Completar los fundamentos y las referencias que sustentan el experimento.");
            Heading("III. Metodología experimental");
            if (model.BoardName.Length > 0) body.Add(Paragraph(model.BoardName));
            var s = model.Sections;
            if (s.HasFlag(ReportSections.Guide))
            {
                Subheading("Guía");
                body.Add(Paragraph(model.GuideLine ?? "Sin guía abierta."));
            }
            if ((s & (ReportSections.TopView | ReportSections.Perspective | ReportSections.Schematic)) != 0)
            {
                Subheading("Montaje y esquema");
                if (s.HasFlag(ReportSections.TopView)) Figure(model.TopViewPng, "Vista cenital del montaje.");
                if (s.HasFlag(ReportSections.Perspective)) Figure(model.PerspectivePng, "Vista en perspectiva del montaje.");
                if (s.HasFlag(ReportSections.Schematic))
                {
                    if (model.SchematicPng is { } png) Figure(png, "Esquema del circuito.");
                    else body.Add(Paragraph(model.SchematicSvg is null ? "Sin esquema disponible." :
                        "Esquema sin captura PNG. Para incluirlo, exportar el informe desde la App con el esquema visible; Core no convierte SVG a PNG."));
                }
            }
            if (s.HasFlag(ReportSections.Materials)) Table(model.Materials, "Materiales del montaje", "El montaje no tiene piezas ni cables.");
            if (s.HasFlag(ReportSections.Connections)) Table(model.Connections, "Conexiones del montaje", "El montaje no tiene conexiones.");
            if (s.HasFlag(ReportSections.Notes))
            {
                Subheading("Notas del procedimiento");
                body.Add(Paragraph(model.Notes.Length > 0 ? model.Notes : "Sin notas."));
            }
            Heading("IV. Resultados y análisis");
            if (s.HasFlag(ReportSections.Measurements))
            {
                Table(model.Measurements, "Medidas anotadas", "No hay medidas anotadas.");
                if (model.Measurements is { Rows.Count: > 0 })
                {
                    body.Add(Paragraph("El error porcentual se calcula con la ecuación (1). La raya indica que falta una referencia comparable o que el valor esperado es cero."));
                    ErrorEquation();
                }
            }
            if (s.HasFlag(ReportSections.Scope))
            {
                Subheading("Osciloscopio");
                if (model.ScopeCaptures.Count == 0) body.Add(Paragraph("Sin capturas del osciloscopio."));
                foreach (var png in model.ScopeCaptures) Figure(png, "Captura del osciloscopio.");
            }
            if (s.HasFlag(ReportSections.Warnings))
            {
                Subheading("Avisos pendientes");
                if (model.Warnings.Count == 0) body.Add(Paragraph("Sin avisos: el montaje está limpio."));
                foreach (string warning in model.Warnings) body.Add(Paragraph(warning));
            }
            Heading("V. Conclusiones");
            Placeholder("Completar las conclusiones con los resultados, sus errores y las limitaciones del montaje.");
            Heading("Referencias");
            Placeholder("Completar las fuentes consultadas y citarlas en el texto con numeración IEEE [1], [2]…");
            if (s.HasFlag(ReportSections.Comments))
            {
                Heading("Anexo. Comentarios resueltos");
                Table(model.Comments, "Comentarios resueltos del equipo", "No hay comentarios resueltos.");
            }
            if (s.HasFlag(ReportSections.Authorship))
            {
                Heading("Anexo. Quién hizo qué");
                Table(model.Authorship, "Partes e historial disponible", "No hay partes ni historial declarados.");
                body.Add(Paragraph(Collab.ProjectTeam.AuthorshipNote));
            }
            body.Add(Section(2, true));
        }

        private void Heading(string text)
        {
            _subheading = 0;
            body.Add(Paragraph(text, "Heading", smallCaps: true));
        }
        private void Subheading(string text) => body.Add(Paragraph($"{(char)('A' + _subheading++)}. {text}", "Subheading", bold: true, italic: true));
        private void Placeholder(string text) => body.Add(Paragraph(text, italic: true, placeholder: true));

        private void ErrorEquation()
        {
            XElement MathRun(string text) => new(M + "r", new XElement(M + "rPr", new XElement(M + "sty", new XAttribute(M + "val", "p"))),
                new XElement(W + "rPr", Fonts(), Val("sz", 20)), new XElement(M + "t", text));
            var fraction = new XElement(M + "f", new XElement(M + "num", MathRun("|medido − esperado|")),
                new XElement(M + "den", MathRun("|esperado|")));
            body.Add(new XElement(W + "p", new XElement(W + "pPr", new XElement(W + "tabs", new XElement(W + "tab", new XAttribute(W + "val", "right"), new XAttribute(W + "pos", 4680))),
                new XElement(W + "spacing", new XAttribute(W + "before", 80), new XAttribute(W + "after", 80)),
                new XElement(W + "ind", new XAttribute(W + "left", 360), new XAttribute(W + "firstLine", 0))),
                new XElement(M + "oMath", MathRun("Error % = "), fraction, MathRun(" × 100")),
                new XElement(W + "r", new XElement(W + "tab")), Run("(1)")));
        }

        private void Figure(byte[]? png, string caption)
        {
            if (png is null) { body.Add(Paragraph("Sin captura: " + caption)); return; }
            if (png.Length < 24 || !png.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }))
                throw new InvalidDataException("La captura del informe no es un PNG válido.");
            int width = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16, 4)), height = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20, 4));
            if (width <= 0 || height <= 0) throw new InvalidDataException("La captura PNG tiene dimensiones inválidas.");
            int n = ++_figure;
            string id = "image" + n.ToString(CultureInfo.InvariantCulture);
            using (var stream = zip.CreateEntry($"word/media/{id}.png").Open()) stream.Write(png);
            relationships.Add(Relationship(id, "image", $"media/{id}.png"));
            double scale = Math.Min(ColumnWidth * 635.0 / width, 7_000_000.0 / height);
            long cx = (long)(width * scale), cy = (long)(height * scale);
            var picture = new XElement(Pic + "pic", new XElement(Pic + "nvPicPr",
                new XElement(Pic + "cNvPr", new XAttribute("id", 0), new XAttribute("name", id + ".png")), new XElement(Pic + "cNvPicPr")),
                new XElement(Pic + "blipFill", new XElement(A + "blip", new XAttribute(R + "embed", id)), new XElement(A + "stretch", new XElement(A + "fillRect"))),
                new XElement(Pic + "spPr", new XElement(A + "xfrm", new XElement(A + "off", new XAttribute("x", 0), new XAttribute("y", 0)),
                    new XElement(A + "ext", new XAttribute("cx", cx), new XAttribute("cy", cy))),
                    new XElement(A + "prstGeom", new XAttribute("prst", "rect"), new XElement(A + "avLst"))));
            var inline = new XElement(Wp + "inline", new XAttribute("distT", 0), new XAttribute("distB", 0), new XAttribute("distL", 0), new XAttribute("distR", 0),
                new XElement(Wp + "extent", new XAttribute("cx", cx), new XAttribute("cy", cy)),
                new XElement(Wp + "docPr", new XAttribute("id", n), new XAttribute("name", id), new XAttribute("descr", caption)),
                new XElement(Wp + "cNvGraphicFramePr", new XElement(A + "graphicFrameLocks", new XAttribute("noChangeAspect", 1))),
                new XElement(A + "graphic", new XElement(A + "graphicData", new XAttribute("uri", Pic), picture)));
            body.Add(new XElement(W + "p", new XElement(W + "pPr", Val("pStyle", "Front"), new XElement(W + "keepNext")),
                new XElement(W + "r", new XElement(W + "drawing", inline))));
            body.Add(Paragraph($"Fig. {n}. {caption}", "Caption", 16));
        }

        private void Table(ReportTable? table, string caption, string empty)
        {
            if (table is null || table.Rows.Count == 0 || table.Header.Count == 0) { body.Add(Paragraph(empty)); return; }
            body.Add(Paragraph("TABLA " + Roman(++_table), "TableTitle", 16, smallCaps: true));
            body.Add(Paragraph(caption, "TableTitle", 16));
            int count = table.Header.Count;
            int[] widths = Enumerable.Range(0, count).Select(i => ColumnWidth / count + (i == 0 ? ColumnWidth % count : 0)).ToArray();
            if (count == 4) widths = [2040, 1000, 1000, 1000];
            if (count == 6) widths = [650, 1075, 1075, 640, 800, 800];
            var xml = new XElement(W + "tbl", new XElement(W + "tblPr", new XElement(W + "tblW", new XAttribute(W + "w", ColumnWidth), new XAttribute(W + "type", "dxa")),
                Val("jc", "center"), new XElement(W + "tblBorders", BorderSides.Select(side => new XElement(W + side, new XAttribute(W + "val", "nil")))),
                new XElement(W + "tblLayout", new XAttribute(W + "type", "fixed")),
                new XElement(W + "tblCellMar", new[] { ("top", 70), ("left", 80), ("bottom", 70), ("right", 80) }.Select(margin =>
                    new XElement(W + margin.Item1, new XAttribute(W + "w", margin.Item2), new XAttribute(W + "type", "dxa"))))),
                new XElement(W + "tblGrid", widths.Select(width => new XElement(W + "gridCol", new XAttribute(W + "w", width)))));
            void Row(IReadOnlyList<string> cells, bool header, bool last)
            {
                var row = new XElement(W + "tr", new XElement(W + "trPr", new XElement(W + "cantSplit"), header ? new XElement(W + "tblHeader") : null));
                for (int i = 0; i < count; i++)
                {
                    string text = i < cells.Count ? cells[i] : "";
                    if (header && count == 6 && i == 0 && text == "Referencia") text = "Ref.";
                    if (text.Length > 0 && (char.IsDigit(text[0]) || text[0] is '-' or '−')) text = text.Replace(' ', '\u00a0');
                    var p = Paragraph(text, "Cell", 16, bold: header);
                    if (i == 0 && !header) p.Element(W + "pPr")!.Add(Val("jc", "left"));
                    row.Add(new XElement(W + "tc", new XElement(W + "tcPr",
                        new XElement(W + "tcW", new XAttribute(W + "w", widths[i]), new XAttribute(W + "type", "dxa")),
                        new XElement(W + "tcBorders", header ? Border("top", "000000", 10) : null,
                            Border("bottom", header || last ? "000000" : "BFBFBF", header || last ? 10 : 4)), Val("vAlign", "center")), p));
                }
                xml.Add(row);
            }
            Row(table.Header, true, false);
            for (int i = 0; i < table.Rows.Count; i++) Row(table.Rows[i], false, i == table.Rows.Count - 1);
            body.Add(xml, Paragraph("", "Cell", 8));
        }

        private static string Roman(int value) => value switch { 1 => "I", 2 => "II", 3 => "III", _ => value.ToString(CultureInfo.InvariantCulture) };
    }
}
