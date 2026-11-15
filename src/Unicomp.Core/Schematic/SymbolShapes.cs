using System.Globalization;
using Unicomp.Core.Catalog;
using Unicomp.Core.Geometry;

namespace Unicomp.Core.Schematic;

public readonly record struct Segment(Point2 A, Point2 B);

/// <summary>Extremo de un pin (donde llega el cable) y su rótulo, si lo lleva; LabelOutside lo pone del lado de fuera (la fuente no tiene caja donde escribirlo).</summary>
public sealed record SymbolPin(string Name, Point2 End, string? Label = null, bool LabelOutside = false);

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
    // Provisional (pendientes.md): los pines de red de la fuente no se dibujan; el alumno no los cablea.
    private static readonly HashSet<string> MainsPins = new(["L", "N", "PE"], StringComparer.OrdinalIgnoreCase);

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

    /// <summary>Unidad de la magnitud que edita el valor (Ω, F, H o V según el modelo eléctrico); vacía si la pieza no tiene valor editable.</summary>
    public static string Unit(ComponentDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        return definition.Electrical.Model switch
        {
            ElectricalModel.Resistor or ElectricalModel.Potentiometer => "Ω",
            ElectricalModel.Capacitor => "F",
            ElectricalModel.Inductor => "H",
            ElectricalModel.Supply => "V",
            _ => "",
        };
    }

    /// <summary>Valor a mostrar: el de la instancia o el del catálogo, con prefijo SI y unidad según el símbolo; vacío si no hay.</summary>
    public static string ValueText(ComponentDefinition definition, double? value)
    {
        string unit = Unit(definition);
        return unit.Length == 0 ? "" : Editor.UnitValue.Format(value ?? definition.Electrical.Value, unit);
    }

    /// <summary>Lo que se rotula junto a una pieza colocada: una fuente con señal enseña la señal, que es lo que simula, no su valor en continua.</summary>
    public static string LabelText(ComponentDefinition definition, Circuit.ComponentInstance component) =>
        component.Signal?.Label() ?? ValueText(definition, component.Value);

    /// <summary>Lee «4.7k», «100 nF», «12V» o «330» (UnitValue); null si no es un número.</summary>
    public static double? ParseValue(string text) => Editor.UnitValue.TryParse(text, out var v) ? v : null;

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
        // La fuente real trae siete pines (+V1, +V2, -V1, -V2, L, N, PE): arriba el primer PowerOut, abajo el primer Ground, los de red
        // ocultos y el resto (+V2, -V2) rotulados a la izquierda (el rótulo de la pieza va a la derecha); con solo los dos primeros, el cable a -V1 acababa colgando en el rótulo.
        var top = pins.FirstOrDefault(p => p.Role == PinRole.PowerOut) ?? pins[0];
        var bottom = pins.FirstOrDefault(p => p.Role == PinRole.Ground && p != top) ?? pins[^1];
        var ends = new List<SymbolPin> { new(top.Name, new Point2(0, -1)) };
        if (bottom != top) ends.Add(new SymbolPin(bottom.Name, new Point2(0, 1)));
        var rest = pins.Where(p => p != top && p != bottom && !MainsPins.Contains(p.Name)).ToList();
        for (var i = 0; i < rest.Count; i++) ends.Add(new SymbolPin(rest[i].Name, new Point2(-1, i - (rest.Count - 1) / 2f), rest[i].Name, LabelOutside: true));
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
