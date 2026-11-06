using System.Globalization;
using System.Security;
using System.Text;
using Unicomp.Core.Catalog;
using Unicomp.Core.Geometry;

namespace Unicomp.Core.Schematic;

/// <summary>Exporta el esquema a SVG: símbolos de SymbolShapes, cables ortogonales, referencias y valores.</summary>
public static class SvgWriter
{
    public const float Scale = 24;

    public static string Write(Circuit.Circuit circuit, Schematic schematic, ComponentCatalog catalog, string background = "white")
    {
        ArgumentNullException.ThrowIfNull(circuit);
        ArgumentNullException.ThrowIfNull(schematic);
        ArgumentNullException.ThrowIfNull(catalog);
        var (min, max) = (new Point2(float.MaxValue, float.MaxValue), new Point2(float.MinValue, float.MinValue));
        var body = new StringBuilder();
        foreach (var s in schematic.Symbols)
        {
            var c = circuit.Component(s.Reference);
            var def = catalog.Get(c.DefinitionId);
            var shape = SymbolShapes.Of(def);
            var (bMin, bMax) = shape.Bounds(s);
            min = new Point2(MathF.Min(min.X, bMin.X), MathF.Min(min.Y, bMin.Y - 1));
            max = new Point2(MathF.Max(max.X, bMax.X), MathF.Max(max.Y, bMax.Y));
            foreach (var l in shape.Lines) Line(body, Px(s.ToWorld(l.A)), Px(s.ToWorld(l.B)), "#222", 1.5f);
            foreach (var p in shape.Pins)
            {
                var e = Px(s.ToWorld(p.End));
                body.Append(CultureInfo.InvariantCulture, $"<circle cx=\"{e.X:0.#}\" cy=\"{e.Y:0.#}\" r=\"2.5\" fill=\"#1a73e8\"/>\n");
                if (p.Label is not null)
                {
                    var toRight = (e.X < s.Position.X * Scale) != p.LabelOutside;
                    Text(body, new Point2(e.X + (toRight ? 0.6f : -0.6f) * Scale, e.Y + 0.15f * Scale), p.Label, 9, toRight ? "start" : "end");
                }
            }
            var label = Px(s.LabelAt(shape.LabelAnchor));
            var anchor = def.Symbol.Kind == SymbolKind.Source ? "start" : "middle";
            Text(body, label, s.Reference, 11, anchor, bold: true);
            var value = SymbolShapes.ValueText(def, c.Value);
            if (value.Length > 0) Text(body, new Point2(label.X, label.Y + 11), value, 10, anchor);
        }
        foreach (var w in schematic.Wires)
            for (var i = 1; i < w.Points.Count; i++)
                Line(body, Px(w.Points[i - 1]), Px(w.Points[i]), "#c00", 1.5f);
        if (schematic.Symbols.Count == 0) (min, max) = (new Point2(0, 0), new Point2(4, 4));
        foreach (var p in schematic.Wires.SelectMany(w => w.Points))
            (min, max) = (new Point2(MathF.Min(min.X, p.X), MathF.Min(min.Y, p.Y)), new Point2(MathF.Max(max.X, p.X), MathF.Max(max.Y, p.Y)));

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

    private static void Text(StringBuilder sb, Point2 at, string text, int size, string anchor, bool bold = false) =>
        sb.Append(CultureInfo.InvariantCulture, $"<text x=\"{at.X:0.#}\" y=\"{at.Y:0.#}\" font-size=\"{size}\" text-anchor=\"{anchor}\"{(bold ? " font-weight=\"bold\"" : "")}>{SecurityElement.Escape(text)}</text>\n");
}
