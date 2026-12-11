// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using System.Text;
using System.Xml;

namespace Unicomp.Core.Fabrication;

/// <summary>
/// SVG para láser (diseno-mecanica.md §6): 1:1 en mm (width, height y viewBox en mm), un grupo por capa de Inkscape, corte en rojo
/// #FF0000 de 0,1 mm, grabado en negro y doblez en azul #0000FF. El dibujo ya viene compensado por kerf (<see cref="KerfOffset"/>).
/// La hoja tiene el origen abajo a la izquierda (y hacia arriba): aquí se voltea al marco del SVG.
/// </summary>
public static class LaserSvgWriter
{
    public static string Write(Drawing2D sheet, double width, double height, string comment)
    {
        ArgumentNullException.ThrowIfNull(sheet);
        var sb = new StringBuilder();
        using (var w = XmlWriter.Create(sb, new XmlWriterSettings { Indent = true, OmitXmlDeclaration = false, Encoding = Encoding.UTF8 }))
        {
            w.WriteStartElement("svg", "http://www.w3.org/2000/svg");
            w.WriteAttributeString("xmlns", "inkscape", null, Inkscape);
            w.WriteAttributeString("width", F(width) + "mm");
            w.WriteAttributeString("height", F(height) + "mm");
            w.WriteAttributeString("viewBox", $"0 0 {F(width)} {F(height)}");
            if (comment.Length > 0) w.WriteComment(" " + comment.Replace("--", "–", StringComparison.Ordinal) + " ");
            foreach (var layer in new[] { Layer.Cut, Layer.Fold, Layer.Engrave, Layer.Glue, Layer.Reference })
            {
                var polys = sheet.Polylines.Where(p => p.Layer == layer).ToList();
                var circles = sheet.Circles.Where(c => c.Layer == layer).ToList();
                var texts = sheet.Texts.Where(t => t.Layer == layer).ToList();
                if (polys.Count + circles.Count + texts.Count == 0) continue;
                w.WriteStartElement("g");
                w.WriteAttributeString("id", LayerId(layer));
                w.WriteAttributeString("inkscape", "groupmode", Inkscape, "layer");
                w.WriteAttributeString("inkscape", "label", Inkscape, LayerName(layer));
                w.WriteAttributeString("fill", "none");
                w.WriteAttributeString("stroke", Color(layer));
                w.WriteAttributeString("stroke-width", "0.1");
                if (layer == Layer.Fold) w.WriteAttributeString("stroke-dasharray", "2 1");
                foreach (var p in polys)
                {
                    w.WriteStartElement("path");
                    w.WriteAttributeString("d", PathData(p, height));
                    w.WriteEndElement();
                }

                foreach (var c in circles)
                {
                    w.WriteStartElement("circle");
                    w.WriteAttributeString("cx", F(c.X));
                    w.WriteAttributeString("cy", F(height - c.Y));
                    w.WriteAttributeString("r", F(c.R));
                    w.WriteEndElement();
                }

                foreach (var t in texts)
                {
                    w.WriteStartElement("text");
                    double x = t.X, y = height - t.Y;
                    w.WriteAttributeString("x", F(x));
                    w.WriteAttributeString("y", F(y));
                    w.WriteAttributeString("font-family", "Arial");
                    w.WriteAttributeString("font-size", F(t.Height));
                    w.WriteAttributeString("text-anchor", "middle");
                    w.WriteAttributeString("dominant-baseline", "middle");
                    w.WriteAttributeString("fill", Color(layer));
                    w.WriteAttributeString("stroke", "none");
                    if (t.Angle != 0) w.WriteAttributeString("transform", $"rotate({F(-t.Angle)} {F(x)} {F(y)})");
                    w.WriteString(t.Value);
                    w.WriteEndElement();
                }

                w.WriteEndElement();
            }

            w.WriteEndElement();
        }

        // XmlWriter sobre StringBuilder declara utf-16: el archivo se guarda en UTF-8.
        return sb.ToString().Replace("encoding=\"utf-16\"", "encoding=\"utf-8\"", StringComparison.Ordinal);
    }

    private const string Inkscape = "http://www.inkscape.org/namespaces/inkscape";

    public static string LayerName(Layer layer) => layer switch
    {
        Layer.Cut => "Corte",
        Layer.Engrave => "Grabado",
        Layer.Fold => "Doblez",
        Layer.Glue => "Pegante",
        _ => "Referencia",
    };

    private static string LayerId(Layer layer) => layer switch
    {
        Layer.Cut => "corte",
        Layer.Engrave => "grabado",
        Layer.Fold => "doblez",
        Layer.Glue => "pegante",
        _ => "referencia",
    };

    private static string Color(Layer layer) => layer switch
    {
        Layer.Cut => "#FF0000",
        Layer.Fold => "#0000FF",
        Layer.Glue => "#FF8000",
        Layer.Reference => "#808080",
        _ => "#000000",
    };

    /// <summary>M, L y A (los arcos como arcos), con y volteada; Z si es cerrada.</summary>
    private static string PathData(Polyline p, double height)
    {
        var sb = new StringBuilder();
        var v0 = p.Vertices[0];
        sb.Append("M ").Append(F(v0.X)).Append(',').Append(F(height - v0.Y));
        for (int i = 0; i < p.SegmentCount; i++)
        {
            var (a, b) = p.Segment(i);
            if (a.Bulge == 0)
            {
                sb.Append(" L ").Append(F(b.X)).Append(',').Append(F(height - b.Y));
                continue;
            }

            var (_, r) = Geometry2D.Arc(a.P, b.P, a.Bulge);
            double sweep = Geometry2D.Sweep(a.Bulge);
            // Al voltear y, un arco antihorario pasa a horario: sweep-flag 0.
            sb.Append(" A ").Append(F(r)).Append(',').Append(F(r)).Append(" 0 ").Append(Math.Abs(sweep) > Math.PI ? '1' : '0').Append(' ')
              .Append(sweep > 0 ? '0' : '1').Append(' ').Append(F(b.X)).Append(',').Append(F(height - b.Y));
        }

        if (p.Closed) sb.Append(" Z");
        return sb.ToString();
    }

    internal static string F(double v) => Math.Round(v, 4).ToString("0.####", CultureInfo.InvariantCulture);
}
