using System.Globalization;
using Unicomp.Core.Catalog;
using Unicomp.Core.Geometry;

namespace Unicomp.Core.Schematic;

public readonly record struct Segment(Point2 A, Point2 B);

/// <summary>Extremo de un pin (donde llega el cable) y su rótulo, si lo lleva.</summary>
public sealed record SymbolPin(string Name, Point2 End, string? Label = null);

/// <summary>Símbolo normalizado en unidades de rejilla, con el origen en su centro y sin girar: el que dibujan la App y el SVG.</summary>
public sealed record SymbolShape(IReadOnlyList<Segment> Lines, IReadOnlyList<SymbolPin> Pins, Point2 LabelAnchor)
{
    public (Point2 Min, Point2 Max) Bounds() => Bounds(new SymbolPlacement("", default));

    /// <summary>Caja en coordenadas del esquema, ya girado y volteado.</summary>
    public (Point2 Min, Point2 Max) Bounds(SymbolPlacement placement)
    {
        ArgumentNullException.ThrowIfNull(placement);
        var pts = Lines.SelectMany(l => new[] { l.A, l.B }).Concat(Pins.Select(p => p.End)).Select(placement.ToWorld).ToList();
        if (pts.Count == 0) return (placement.ToWorld(new Point2(-1, -1)), placement.ToWorld(new Point2(1, 1)));
        return (new Point2(pts.Min(p => p.X), pts.Min(p => p.Y)), new Point2(pts.Max(p => p.X), pts.Max(p => p.Y)));
    }
}

/// <summary>Geometría de cada SymbolKind; los pines caen donde los pone AutoLayoutSchematic.PinPosition.</summary>
public static class SymbolShapes
{
    public static SymbolShape Of(ComponentDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        var pins = definition.Pins;
        return definition.Symbol.Kind switch
        {
            SymbolKind.Resistor => TwoTerminal(pins, [.. Box(-0.6f, -0.25f, 0.6f, 0.25f)], 0.6f),
            SymbolKind.Capacitor => TwoTerminal(pins, [S(-0.1f, -0.4f, -0.1f, 0.4f), S(0.1f, -0.4f, 0.1f, 0.4f)], 0.1f),
            SymbolKind.Diode => TwoTerminal(pins, [.. Triangle(), S(0.4f, -0.4f, 0.4f, 0.4f)], 0.4f),
            SymbolKind.Led => TwoTerminal(pins, [.. Triangle(), S(0.4f, -0.4f, 0.4f, 0.4f), S(0.1f, -0.5f, 0.5f, -0.9f), S(0.3f, -0.5f, 0.7f, -0.9f)], 0.4f),
            SymbolKind.Switch => TwoTerminal(pins, [S(-0.5f, 0, 0.5f, -0.45f)], 0.5f),
            SymbolKind.Source => Source(pins),
            _ => Box(definition),
        };
    }

    /// <summary>Valor a mostrar: el de la instancia o el del catálogo, con prefijo SI y unidad según el símbolo; vacío si no hay.</summary>
    public static string ValueText(ComponentDefinition definition, double? value)
    {
        ArgumentNullException.ThrowIfNull(definition);
        var v = value ?? definition.Electrical.Value;
        var unit = definition.Electrical.Model switch
        {
            ElectricalModel.Resistor or ElectricalModel.Potentiometer => "Ω",
            ElectricalModel.Capacitor => "F",
            ElectricalModel.Inductor => "H",
            ElectricalModel.Supply => "V",
            _ => "",
        };
        if (v <= 0 || unit.Length == 0) return "";
        (double factor, string prefix)[] scale = [(1e6, "M"), (1e3, "k"), (1, ""), (1e-3, "m"), (1e-6, "µ"), (1e-9, "n"), (1e-12, "p")];
        var (f, p) = scale.FirstOrDefault(s => v >= s.factor * 0.9999, scale[^1]);
        return (v / f).ToString("0.##", CultureInfo.InvariantCulture) + " " + p + unit;
    }

    /// <summary>Lee «4.7k», «100 nF», «12V» o «330»; null si no es un número.</summary>
    public static double? ParseValue(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var t = text.Trim().TrimEnd('Ω', 'F', 'V', 'H', 'f', 'v', 'h').Replace("ohm", "", StringComparison.OrdinalIgnoreCase).Replace(',', '.').Trim();
        if (t.Length == 0) return null;
        (char prefix, double factor)[] scale = [('M', 1e6), ('k', 1e3), ('K', 1e3), ('m', 1e-3), ('u', 1e-6), ('µ', 1e-6), ('n', 1e-9), ('p', 1e-12)];
        var factor = 1.0;
        foreach (var (c, f) in scale)
            if (t[^1] == c) { factor = f; t = t[..^1].Trim(); break; }
        return double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && v > 0 ? v * factor : null;
    }

    private static Segment S(float x1, float y1, float x2, float y2) => new(new Point2(x1, y1), new Point2(x2, y2));

    private static IEnumerable<Segment> Box(float x1, float y1, float x2, float y2) =>
        [S(x1, y1, x2, y1), S(x2, y1, x2, y2), S(x2, y2, x1, y2), S(x1, y2, x1, y1)];

    private static IEnumerable<Segment> Triangle() => [S(-0.4f, -0.4f, -0.4f, 0.4f), S(-0.4f, 0.4f, 0.4f, 0), S(0.4f, 0, -0.4f, -0.4f)];

    private static SymbolShape TwoTerminal(IReadOnlyList<PinDefinition> pins, List<Segment> body, float halfWidth)
    {
        body.Add(S(-1, 0, -halfWidth, 0));
        body.Add(S(halfWidth, 0, 1, 0));
        var ends = new List<SymbolPin>();
        for (var i = 0; i < pins.Count && i < 2; i++) ends.Add(new SymbolPin(pins[i].Name, new Point2(i == 0 ? -1 : 1, 0)));
        return new SymbolShape(body, ends, new Point2(0, -1));
    }

    private static SymbolShape Source(IReadOnlyList<PinDefinition> pins)
    {
        var lines = new List<Segment>();
        const int n = 16;
        for (var i = 0; i < n; i++)
        {
            var (a, b) = (i * MathF.Tau / n, (i + 1) * MathF.Tau / n);
            lines.Add(S(0.5f * MathF.Cos(a), 0.5f * MathF.Sin(a), 0.5f * MathF.Cos(b), 0.5f * MathF.Sin(b)));
        }
        lines.Add(S(0, -1, 0, -0.5f));
        lines.Add(S(0, 0.5f, 0, 1));
        lines.Add(S(-0.15f, -0.2f, 0.15f, -0.2f));
        lines.Add(S(0, -0.35f, 0, -0.05f));
        lines.Add(S(-0.15f, 0.25f, 0.15f, 0.25f));
        var ends = new List<SymbolPin>();
        for (var i = 0; i < pins.Count && i < 2; i++) ends.Add(new SymbolPin(pins[i].Name, new Point2(0, i == 0 ? -1 : 1)));
        return new SymbolShape(lines, ends, new Point2(1, 0));
    }

    /// <summary>CI y módulo: caja con la mitad de los pines a la izquierda y la otra a la derecha; el CI rotula números, el módulo nombres.</summary>
    private static SymbolShape Box(ComponentDefinition def)
    {
        var pins = def.Pins;
        var half = (pins.Count + 1) / 2;
        var rows = Math.Max(1, half);
        var labels = def.Symbol.PinLabels;
        var lines = new List<Segment>(Box(-1.5f, -0.5f, 1.5f, rows - 0.5f));
        var ends = new List<SymbolPin>();
        for (var i = 0; i < pins.Count; i++)
        {
            var left = i < half;
            var y = left ? i : i - half;
            lines.Add(left ? S(-2, y, -1.5f, y) : S(1.5f, y, 2, y));
            var label = def.Symbol.Kind == SymbolKind.Ic ? (i + 1).ToString(CultureInfo.InvariantCulture) : labels is not null && i < labels.Count ? labels[i] : pins[i].Name;
            ends.Add(new SymbolPin(pins[i].Name, new Point2(left ? -2 : 2, y), label));
        }
        return new SymbolShape(lines, ends, new Point2(0, -1));
    }
}
