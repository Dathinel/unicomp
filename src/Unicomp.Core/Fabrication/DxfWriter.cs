// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using System.Text;

namespace Unicomp.Core.Fabrication;

/// <summary>
/// DXF R12 en ASCII (diseno-mecanica.md §6): <c>$ACADVER AC1009</c>, tabla de capas con colores de AutoCAD (CORTE 1, GRABADO 7,
/// DOBLEZ 5, PEGANTE 30, REFERENCIA 8; en los planos CONTORNO 7, OCULTA 4 a trazos, EJES 6 de trazo y punto, COTAS 3 y MARCO 7),
/// SOLID para las puntas de flecha, POLYLINE/VERTEX con abultamiento (los arcos van como arcos), CIRCLE y TEXT. R12 no lleva
/// unidades en la cabecera: un TEXT en REFERENCIA dice «mm».
/// </summary>
public static class DxfWriter
{
    public static string Write(Drawing2D drawing, string note)
    {
        ArgumentNullException.ThrowIfNull(drawing);
        var sb = new StringBuilder();
        void G(int code, string value) => sb.Append(code.ToString(CultureInfo.InvariantCulture).PadLeft(3)).Append("\r\n").Append(value).Append("\r\n");
        void N(int code, double value) => G(code, F(value));

        var (min, max) = drawing.Bounds();
        G(0, "SECTION");
        G(2, "HEADER");
        G(9, "$ACADVER");
        G(1, "AC1009");
        G(9, "$EXTMIN");
        N(10, min.X);
        N(20, min.Y);
        G(9, "$EXTMAX");
        N(10, max.X);
        N(20, max.Y);
        G(0, "ENDSEC");

        G(0, "SECTION");
        G(2, "TABLES");
        G(0, "TABLE");
        G(2, "LTYPE");
        G(70, "3");
        Ltype("CONTINUOUS", "Continua", []);
        Ltype("DASHED", "Trazos __ __ __", [2.0, -1.0]);
        // ISO 128-20, línea 04 con d = 0,25: trazo de 24d, hueco de 3d, punto de 0,5d.
        Ltype("CENTER", "Trazo y punto ____ . ____", [6.0, -0.75, 0.125, -0.75]);
        G(0, "ENDTAB");
        G(0, "TABLE");
        G(2, "LAYER");
        // Las cinco de fabricación siempre (los talleres las esperan); las de plano, solo si el dibujo las usa.
        var used = drawing.Polylines.Select(p => p.Layer).Concat(drawing.Circles.Select(c => c.Layer)).Concat(drawing.Texts.Select(t => t.Layer)).ToHashSet();
        var layers = Enum.GetValues<Layer>().Where(l => l <= Layer.Reference || used.Contains(l)).ToList();
        G(70, layers.Count.ToString(CultureInfo.InvariantCulture));
        foreach (var layer in layers)
        {
            G(0, "LAYER");
            G(2, LayerName(layer));
            G(70, "0");
            G(62, LayerColor(layer).ToString(CultureInfo.InvariantCulture));
            G(6, layer switch { Layer.Fold or Layer.Hidden => "DASHED", Layer.Center => "CENTER", _ => "CONTINUOUS" });
        }

        G(0, "ENDTAB");
        G(0, "ENDSEC");

        G(0, "SECTION");
        G(2, "ENTITIES");
        foreach (var p in drawing.Polylines)
        {
            if (p.Filled && p.Vertices.Count is 3 or 4 && p.Vertices.All(v => v.Bulge == 0))
            {
                // SOLID lleva sus cuatro esquinas en zigzag (1, 2, 4, 3); un triángulo repite la tercera.
                var q = p.Vertices;
                Vertex[] corners = q.Count == 3 ? [q[0], q[1], q[2], q[2]] : [q[0], q[1], q[3], q[2]];
                G(0, "SOLID");
                G(8, LayerName(p.Layer));
                for (int k = 0; k < 4; k++)
                {
                    N(10 + k, corners[k].X);
                    N(20 + k, corners[k].Y);
                    N(30 + k, 0);
                }
                continue;
            }

            G(0, "POLYLINE");
            G(8, LayerName(p.Layer));
            G(66, "1");
            N(10, 0);
            N(20, 0);
            N(30, 0);
            G(70, p.Closed ? "1" : "0");
            foreach (var v in p.Vertices)
            {
                G(0, "VERTEX");
                G(8, LayerName(p.Layer));
                N(10, v.X);
                N(20, v.Y);
                N(30, 0);
                if (v.Bulge != 0) G(42, v.Bulge.ToString("0.0#########", CultureInfo.InvariantCulture));
            }

            G(0, "SEQEND");
            G(8, LayerName(p.Layer));
        }

        foreach (var c in drawing.Circles)
        {
            G(0, "CIRCLE");
            G(8, LayerName(c.Layer));
            N(10, c.X);
            N(20, c.Y);
            N(30, 0);
            N(40, c.R);
        }

        foreach (var t in drawing.Texts) Text(t);
        if (note.Length > 0) Text(new TextItem(Layer.Reference, min.X, min.Y - 6, 3, note));
        G(0, "ENDSEC");
        G(0, "EOF");
        return sb.ToString();

        void Ltype(string name, string description, double[] pattern)
        {
            G(0, "LTYPE");
            G(2, name);
            G(70, "0");
            G(3, description);
            G(72, "65");
            G(73, pattern.Length.ToString(CultureInfo.InvariantCulture));
            N(40, pattern.Sum(Math.Abs));
            foreach (double d in pattern) N(49, d);
        }

        void Text(TextItem t)
        {
            G(0, "TEXT");
            G(8, LayerName(t.Layer));
            N(10, t.X);
            N(20, t.Y);
            N(30, 0);
            N(40, t.Height);
            G(1, Ascii(t.Value));
            if (t.Angle != 0) N(50, t.Angle);
            G(72, t.Anchor < 0.25 ? "0" : t.Anchor > 0.75 ? "2" : "1");
            N(11, t.X);
            N(21, t.Y);
            N(31, 0);
            G(73, "2");
        }
    }

    public static string LayerName(Layer layer) => layer switch
    {
        Layer.Cut => "CORTE",
        Layer.Engrave => "GRABADO",
        Layer.Fold => "DOBLEZ",
        Layer.Glue => "PEGANTE",
        Layer.Visible => "CONTORNO",
        Layer.Hidden => "OCULTA",
        Layer.Center => "EJES",
        Layer.Thin => "COTAS",
        Layer.Frame => "MARCO",
        _ => "REFERENCIA",
    };

    public static int LayerColor(Layer layer) => layer switch
    {
        Layer.Cut => 1,
        Layer.Engrave => 7,
        Layer.Fold => 5,
        Layer.Glue => 30,
        Layer.Visible or Layer.Frame => 7,
        Layer.Hidden => 4,
        Layer.Center => 6,
        Layer.Thin => 3,
        _ => 8,
    };

    /// <summary>R12 es ANSI: las tildes y la ñ van con los códigos %%nnn de AutoCAD (LibreCAD y ezdxf los entienden).</summary>
    private static string Ascii(string s)
    {
        var sb = new StringBuilder();
        foreach (char c in s)
        {
            if (c < 128) sb.Append(c);
            else if (c == 'Ø' || c == 'ø') sb.Append("%%c");
            else if (c == '°') sb.Append("%%d");
            else if (c == '±') sb.Append("%%p");
            else sb.Append(Fold(c));
        }

        return sb.ToString();
    }

    private static char Fold(char c)
    {
        string d = c.ToString().Normalize(NormalizationForm.FormD);
        return d[0] < 128 ? d[0] : c switch { '×' => 'x', '–' or '—' => '-', _ => '?' };
    }

    private static string F(double v) => Math.Round(v, 6).ToString("0.0#####", CultureInfo.InvariantCulture);
}
