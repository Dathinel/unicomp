// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using System.Security;
using System.Text;
using Unicomp.Core.Catalog;
using Unicomp.Core.Editor;
using Unicomp.Core.Geometry;

namespace Unicomp.Core.Schematic;

/// <summary>Exporta el esquema a SVG: lo que da <see cref="SchematicDrawing"/> (símbolos, masas y alimentaciones, cables, uniones, etiquetas de red, referencias y valores; con una instantánea, tensiones y corrientes).</summary>
public static class SvgWriter
{
    public const float Scale = 24;

    public static string Write(Circuit.Circuit circuit, Schematic schematic, ComponentCatalog catalog, string background = "white", SimulationSnapshot? live = null)
    {
        var items = SchematicDrawing.Build(circuit, schematic, catalog, live);
        var (min, max) = (new Point2(float.MaxValue, float.MaxValue), new Point2(float.MinValue, float.MinValue));
        void Include(Point2 p, float left = 0, float right = 0, float up = 0) => (min, max) = (new Point2(MathF.Min(min.X, p.X - left), MathF.Min(min.Y, p.Y - up)), new Point2(MathF.Max(max.X, p.X + right), MathF.Max(max.Y, p.Y)));
        var body = new StringBuilder();
        foreach (var item in items)
        {
            switch (item)
            {
                case DrawLine l:
                    Include(l.A);
                    Include(l.B);
                    Line(body, Px(l.A), Px(l.B), l.Ink == Ink.Wire ? "#c00" : l.Ink == Ink.Flag ? "#06c" : "#222", 1.5f);
                    break;
                case DrawDot d:
                    Include(d.At);
                    var at = Px(d.At);
                    body.Append(CultureInfo.InvariantCulture, $"<circle cx=\"{at.X:0.#}\" cy=\"{at.Y:0.#}\" r=\"{(d.Ink == Ink.Junction ? 3.5f : 2.5f):0.#}\" fill=\"{(d.Ink == Ink.Junction ? "#c00" : "#1a73e8")}\"/>\n");
                    break;
                case DrawText t:
                    var width = SymbolShape.CharWidth * t.Text.Length;
                    Include(t.At, t.Align < 0 ? width : t.Align == 0 ? width / 2 : 0, t.Align > 0 ? width : t.Align == 0 ? width / 2 : 0, 0.5f);
                    var (size, color, bold) = t.Ink switch
                    {
                        Ink.Reference => (11, "#000", true),
                        Ink.Value => (10, "#000", false),
                        Ink.Flag => (10, "#06c", false),
                        Ink.Live => (9, "#0a7d32", false),
                        Ink.PortLabel => (10, "#000", false),
                        _ => (9, "#000", false),
                    };
                    Text(body, Px(t.At), t.Text, size, t.Align > 0 ? "start" : t.Align < 0 ? "end" : "middle", color, bold);
                    break;
            }
        }
        if (items.Count == 0) (min, max) = (new Point2(0, 0), new Point2(4, 4));

        var x = (min.X - 1) * Scale;
        var y = (min.Y - 1) * Scale;
        var w2 = (max.X - min.X + 2) * Scale;
        var h2 = (max.Y - min.Y + 2) * Scale;
        return string.Create(CultureInfo.InvariantCulture,
            $"<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"{x:0.#} {y:0.#} {w2:0.#} {h2:0.#}\" width=\"{w2:0.#}\" height=\"{h2:0.#}\" font-family=\"sans-serif\">\n<rect x=\"{x:0.#}\" y=\"{y:0.#}\" width=\"{w2:0.#}\" height=\"{h2:0.#}\" fill=\"{background}\"/>\n{body}</svg>\n");
    }

    private static Point2 Px(Point2 p) => new(p.X * Scale, p.Y * Scale);

    private static void Line(StringBuilder sb, Point2 a, Point2 b, string color, float width) =>
        sb.Append(CultureInfo.InvariantCulture, $"<line x1=\"{a.X:0.#}\" y1=\"{a.Y:0.#}\" x2=\"{b.X:0.#}\" y2=\"{b.Y:0.#}\" stroke=\"{color}\" stroke-width=\"{width}\" stroke-linecap=\"round\"/>\n");

    private static void Text(StringBuilder sb, Point2 at, string text, int size, string anchor, string color, bool bold) =>
        sb.Append(CultureInfo.InvariantCulture, $"<text x=\"{at.X:0.#}\" y=\"{at.Y:0.#}\" font-size=\"{size}\" text-anchor=\"{anchor}\"{(color == "#000" ? "" : $" fill=\"{color}\"")}{(bold ? " font-weight=\"bold\"" : "")}>{SecurityElement.Escape(text)}</text>\n");
}
