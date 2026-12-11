// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using Unicomp.Core.Catalog;
using Unicomp.Core.Geometry;

namespace Unicomp.Core.Schematic;

public readonly record struct Segment(Point2 A, Point2 B);

/// <summary>Extremo de un pin (donde llega el cable) y su rótulo, si lo lleva; LabelOutside lo pone del lado de fuera (la fuente no tiene caja donde escribirlo). Out: hacia dónde sale el cable, sin girar; si falta, el eje dominante del extremo.</summary>
public sealed record SymbolPin(string Name, Point2 End, string? Label = null, bool LabelOutside = false, Point2 Out = default)
{
    public Point2 Direction => Out != default ? Out : MathF.Abs(End.X) >= MathF.Abs(End.Y) ? new Point2(MathF.Sign(End.X), 0) : new Point2(0, MathF.Sign(End.Y));
}

/// <summary>Texto pequeño fijo del símbolo (el número de pata de un operacional), centrado en At.</summary>
public sealed record SymbolText(Point2 At, string Text);

/// <summary>Símbolo normalizado en unidades de rejilla, con el origen en su centro y sin girar: el que dibujan la App y el SVG. LabelStart: la referencia y el valor se alinean a la izquierda del ancla (si no, centrados).</summary>
public sealed record SymbolShape(IReadOnlyList<Segment> Lines, IReadOnlyList<SymbolPin> Pins, Point2 LabelAnchor, IReadOnlyList<SymbolText>? Texts = null, bool LabelStart = false)
{
    /// <summary>Ancho estimado de un carácter de la referencia o el valor, en rejilla.</summary>
    public const float CharWidth = 0.3f;

    public (Point2 Min, Point2 Max) Bounds() => Bounds(new SymbolPlacement("", default));

    /// <summary>Caja en coordenadas del esquema, ya girado y volteado.</summary>
    public (Point2 Min, Point2 Max) Bounds(SymbolPlacement placement)
    {
        ArgumentNullException.ThrowIfNull(placement);
        var pts = Lines.SelectMany(l => new[] { l.A, l.B }).Concat(Pins.Select(p => p.End)).Select(placement.ToWorld).ToList();
        if (pts.Count == 0) return (placement.ToWorld(new Point2(-1, -1)), placement.ToWorld(new Point2(1, 1)));
        return (new Point2(pts.Min(p => p.X), pts.Min(p => p.Y)), new Point2(pts.Max(p => p.X), pts.Max(p => p.Y)));
    }

    /// <summary>Cómo se alinean la referencia y el valor con su ancla: −1 acaban en ella, 0 centrados, 1 empiezan. Las de un símbolo de pie van a su derecha y empiezan en el ancla; llevadas a su izquierda acaban en ella, pegadas a su cuerpo.</summary>
    public int Align(SymbolPlacement placement)
    {
        ArgumentNullException.ThrowIfNull(placement);
        if (placement.Rotation % 2 == 0) return LabelStart ? 1 : 0;
        return LabelAt(placement).X < Bounds(placement).Min.X ? -1 : 1;
    }

    /// <summary>Dónde van la referencia y el valor: el ancla (sobre el símbolo; a su derecha si está girado) más el desplazamiento que les dio el alumno.</summary>
    public Point2 LabelAt(SymbolPlacement placement)
    {
        ArgumentNullException.ThrowIfNull(placement);
        Point2 p;
        var quarter = (placement.Rotation % 4 + 4) % 4;
        if (quarter == 0) p = placement.ToWorld(LabelAnchor);
        else
        {
            var (min, max) = Bounds(placement);
            p = quarter == 2 ? new Point2((min.X + max.X) / 2, min.Y - 0.75f) : new Point2(max.X + 0.35f, (min.Y + max.Y) / 2 - 0.1f);
        }
        return placement.LabelOffset is { } o ? new Point2(p.X + o.X, p.Y + o.Y) : p;
    }

    /// <summary>Caja que ocupan la referencia y el valor (dos líneas) en el esquema.</summary>
    public (Point2 Min, Point2 Max) LabelBox(SymbolPlacement placement, string reference, string value)
    {
        ArgumentNullException.ThrowIfNull(reference);
        ArgumentNullException.ThrowIfNull(value);
        var at = LabelAt(placement);
        var width = CharWidth * Math.Max(reference.Length, value.Length);
        var x = Align(placement) switch { > 0 => at.X, < 0 => at.X - width, _ => at.X - width / 2 };
        return (new Point2(x, at.Y - 0.45f), new Point2(x + width, at.Y + (value.Length > 0 ? 0.6f : 0.1f)));
    }
}

/// <summary>Geometría de cada SymbolKind; los pines caen donde los pone AutoLayoutSchematic.PinPosition.</summary>
public static class SymbolShapes
{
    // Provisional (pendientes.md): los pines de red de la fuente no se dibujan; el alumno no los cablea.
    private static readonly HashSet<string> MainsPins = new(["L", "N", "PE"], StringComparer.OrdinalIgnoreCase);
    private static readonly string[] DualPins = ["1", "2", "3", "4", "5", "6", "7", "8"];

    /// <summary>El símbolo que dice el catálogo; un catálogo anterior a los símbolos nuevos (operacional y potenciómetro como «Module») se lee por su modelo eléctrico.</summary>
    public static SymbolKind KindOf(ComponentDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        return definition.Symbol.Kind switch
        {
            SymbolKind.Module or SymbolKind.Ic when definition.Electrical.Behavior is "opamp" or "comparator" => SymbolKind.OpAmp,
            SymbolKind.Module when definition.Electrical.Model == ElectricalModel.Potentiometer => SymbolKind.Potentiometer,
            var kind => kind,
        };
    }

    // shortcut: solo el doble de 8 patas (LM358, MCP6002, LM393) se parte en canales; un cuádruple o un sencillo salen como caja hasta que haga falta.
    private static bool IsDual(ComponentDefinition definition) => KindOf(definition) == SymbolKind.OpAmp && DualPins.All(n => definition.Pins.Any(p => p.Name == n));

    /// <summary>Cuántos símbolos lleva la pieza en el esquema (los canales U1:A y U1:B de un operacional doble).</summary>
    public static int Units(ComponentDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        return IsDual(definition) ? 2 : 1;
    }

    /// <summary>La caja puede enseñar solo los pines cableados (módulo, CI o conector).</summary>
    public static bool CanCompact(ComponentDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        return KindOf(definition) is SymbolKind.Module or SymbolKind.Ic or SymbolKind.Connector;
    }

    /// <summary>«U1», o «U1:B» si la pieza lleva varios símbolos.</summary>
    public static string ReferenceText(ComponentDefinition definition, SymbolPlacement placement)
    {
        ArgumentNullException.ThrowIfNull(placement);
        return Units(definition) > 1 ? $"{placement.Reference}:{(char)('A' + placement.Unit)}" : placement.Reference;
    }

    /// <summary>Símbolo de la unidad <paramref name="unit"/>; con <paramref name="used"/> (no vacío), la caja de un módulo, CI o conector enseña solo esos pines, en ese orden.</summary>
    public static SymbolShape Of(ComponentDefinition definition, int unit = 0, IReadOnlyList<string>? used = null)
    {
        ArgumentNullException.ThrowIfNull(definition);
        var pins = definition.Pins;
        return KindOf(definition) switch
        {
            SymbolKind.Resistor => TwoTerminal(pins, [.. Box(-0.6f, -0.25f, 0.6f, 0.25f)], 0.6f),
            SymbolKind.Thermistor => TwoTerminal(pins, [.. Box(-0.6f, -0.25f, 0.6f, 0.25f), S(-0.75f, 0.5f, -0.45f, 0.5f), S(-0.45f, 0.5f, 0.45f, -0.5f)], 0.6f),
            SymbolKind.Ldr => TwoTerminal(pins, [.. Box(-0.6f, -0.25f, 0.6f, 0.25f), .. Arrow(-0.6f, -0.95f, -0.3f, -0.4f), .. Arrow(-0.05f, -0.95f, 0.25f, -0.4f)], 0.6f) with { LabelAnchor = new Point2(0, -1.75f) },
            SymbolKind.Capacitor => TwoTerminal(pins, [S(-0.1f, -0.4f, -0.1f, 0.4f), S(0.1f, -0.4f, 0.1f, 0.4f)], 0.1f),
            SymbolKind.Diode => TwoTerminal(pins, [.. Triangle(), S(0.4f, -0.4f, 0.4f, 0.4f)], 0.4f),
            SymbolKind.Led => TwoTerminal(pins, [.. Triangle(), S(0.4f, -0.4f, 0.4f, 0.4f), S(0.1f, -0.5f, 0.5f, -0.9f), S(0.3f, -0.5f, 0.7f, -0.9f)], 0.4f),
            SymbolKind.Switch => Switch(definition),
            SymbolKind.Potentiometer when pins.Count == 3 => Potentiometer(pins),
            SymbolKind.Source => Source(pins, used),
            SymbolKind.OpAmp when IsDual(definition) => OpAmp(unit),
            SymbolKind.Connector => Connector(definition, used),
            _ => Box(definition, used),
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

    /// <summary>Flecha de (x1, y1) a (x2, y2) con su punta.</summary>
    internal static IEnumerable<Segment> Arrow(float x1, float y1, float x2, float y2)
    {
        var (dx, dy) = (x2 - x1, y2 - y1);
        var k = 0.22f / MathF.Sqrt(dx * dx + dy * dy);
        (dx, dy) = (dx * k, dy * k);
        return [S(x1, y1, x2, y2), S(x2, y2, x2 - dx - dy * 0.6f, y2 - dy + dx * 0.6f), S(x2, y2, x2 - dx + dy * 0.6f, y2 - dy - dx * 0.6f)];
    }

    private static SymbolShape TwoTerminal(IReadOnlyList<PinDefinition> pins, List<Segment> body, float halfWidth)
    {
        body.Add(S(-1, 0, -halfWidth, 0));
        body.Add(S(halfWidth, 0, 1, 0));
        var ends = new List<SymbolPin>();
        for (var i = 0; i < pins.Count && i < 2; i++) ends.Add(new SymbolPin(pins[i].Name, new Point2(i == 0 ? -1 : 1, 0)));
        return new SymbolShape(body, ends, new Point2(0, -1));
    }

    /// <summary>Resistencia con el cursor (el segundo pin, como en el simulador) entrando por arriba.</summary>
    private static SymbolShape Potentiometer(IReadOnlyList<PinDefinition> pins) => new(
        [.. Box(-0.6f, -0.25f, 0.6f, 0.25f), S(-1, 0, -0.6f, 0), S(0.6f, 0, 1, 0), .. Arrow(0, -1, 0, -0.25f)],
        [new SymbolPin(pins[0].Name, new Point2(-1, 0)), new SymbolPin(pins[1].Name, new Point2(0, -1)), new SymbolPin(pins[2].Name, new Point2(1, 0))],
        new Point2(0.35f, -1.05f), LabelStart: true);

    /// <summary>Contacto con su palanca. Dos patas: una a cada lado. Con patas unidas por dentro (el pulsador 6x6, D-004) cada grupo va a un lado con su puente; el conmutador de tres lleva el común (la 2) a la izquierda.</summary>
    private static SymbolShape Switch(ComponentDefinition def)
    {
        var pins = def.Pins;
        var lines = new List<Segment>();
        var ends = new List<SymbolPin>();
        void Side(IReadOnlyList<string> names, int sign)
        {
            var top = -(names.Count - 1) / 2f;
            for (var i = 0; i < names.Count; i++)
            {
                lines.Add(S(sign, top + i, sign * 0.5f, top + i));
                ends.Add(new SymbolPin(names[i], new Point2(sign, top + i), Out: new Point2(sign, 0)));
            }
            if (names.Count > 1) lines.Add(S(sign * 0.5f, top, sign * 0.5f, -top));
        }
        if (pins.Count == 3)
        {
            Side([pins[1].Name], -1);
            Side([pins[0].Name, pins[2].Name], 1);
            lines.RemoveAt(lines.Count - 1);
            lines.Add(S(-0.5f, 0, 0.5f, -0.5f));
        }
        else
        {
            var left = def.Bonds?.FirstOrDefault(g => g.Contains(pins[0].Name)) ?? [pins[0].Name];
            var other = pins.FirstOrDefault(p => !left.Contains(p.Name)) ?? pins[^1];
            var right = def.Bonds?.FirstOrDefault(g => g.Contains(other.Name)) ?? [other.Name];
            Side([.. pins.Select(p => p.Name).Where(left.Contains)], -1);
            Side([.. pins.Select(p => p.Name).Where(right.Contains)], 1);
            // Con el puente de las patas unidas a la derecha, la palanca acaba antes y por encima de él: si lo tocara, el pulsador se leería cerrado.
            lines.Add(right.Count > 1 ? S(-0.5f, 0, 0.3f, -0.75f) : S(-0.5f, 0, 0.5f, -0.45f));
        }
        return new SymbolShape(lines, ends, new Point2(0, ends.Min(e => e.End.Y) - 1));
    }

    /// <summary>Canal de un operacional o comparador doble: + arriba, − abajo, salida a la derecha; la alimentación (8 arriba, 4 abajo) va en el canal A.</summary>
    private static SymbolShape OpAmp(int unit)
    {
        var (plus, minus, output) = unit == 0 ? ("3", "2", "1") : ("5", "6", "7");
        var lines = new List<Segment>
        {
            S(-1.5f, -1.5f, -1.5f, 1.5f), S(-1.5f, 1.5f, 1.5f, 0), S(1.5f, 0, -1.5f, -1.5f),
            S(-2, -1, -1.5f, -1), S(-2, 1, -1.5f, 1), S(1.5f, 0, 2, 0),
            S(-1.3f, -1, -0.9f, -1), S(-1.1f, -1.2f, -1.1f, -0.8f), S(-1.3f, 1, -0.9f, 1),
        };
        var ends = new List<SymbolPin> { new(plus, new Point2(-2, -1)), new(minus, new Point2(-2, 1)), new(output, new Point2(2, 0)) };
        var texts = new List<SymbolText> { new(new Point2(-1.75f, -1.3f), plus), new(new Point2(-1.75f, 0.7f), minus), new(new Point2(1.75f, -0.3f), output) };
        if (unit == 0)
        {
            lines.Add(S(0, -2, 0, -0.75f));
            lines.Add(S(0, 0.75f, 0, 2));
            ends.Add(new SymbolPin("8", new Point2(0, -2), Out: new Point2(0, -1)));
            ends.Add(new SymbolPin("4", new Point2(0, 2), Out: new Point2(0, 1)));
            texts.Add(new SymbolText(new Point2(0.3f, -1.4f), "8"));
            texts.Add(new SymbolText(new Point2(0.3f, 1.65f), "4"));
        }
        return new SymbolShape(lines, ends, new Point2(0.9f, -1.3f), texts, LabelStart: true);
    }

    private static SymbolShape Source(IReadOnlyList<PinDefinition> pins, IReadOnlyList<string>? used)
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
        var ends = new List<SymbolPin> { new(top.Name, new Point2(0, -1), Out: new Point2(0, -1)) };
        if (bottom != top) ends.Add(new SymbolPin(bottom.Name, new Point2(0, 1), Out: new Point2(0, 1)));
        var rest = pins.Where(p => p != top && p != bottom && !MainsPins.Contains(p.Name)).ToList();
        // Con algo cableado, los otros bornes sin cable no se pintan (cada uno conserva su sitio): sueltos parecían pines de nadie.
        for (var i = 0; i < rest.Count; i++)
            if (used is not { Count: > 0 } || used.Contains(rest[i].Name)) ends.Add(new SymbolPin(rest[i].Name, new Point2(-1, i - (rest.Count - 1) / 2f), rest[i].Name, LabelOutside: true, Out: new Point2(-1, 0)));
        return new SymbolShape(lines, ends, new Point2(1, 0), LabelStart: true);
    }

    private static string PinLabel(ComponentDefinition def, int index) => def.Symbol.PinLabels is { } labels && index < labels.Count ? labels[index] : def.Pins[index].Name;

    /// <summary>Índices de los pines en el orden en que se dibujan: el del catálogo, o el numérico si todos se llaman con un número (el catálogo los trae alfabéticos: 1, 10, 11… 2).</summary>
    internal static List<int> Order(ComponentDefinition def)
    {
        var indices = Enumerable.Range(0, def.Pins.Count).ToList();
        int Number(int i) => int.Parse(def.Pins[i].Name, CultureInfo.InvariantCulture);
        return def.Pins.All(p => int.TryParse(p.Name, NumberStyles.None, CultureInfo.InvariantCulture, out _)) ? [.. indices.OrderBy(Number)] : indices;
    }

    private static List<int> Shown(ComponentDefinition def, IReadOnlyList<string>? used) =>
        used is { Count: > 0 } ? [.. used.Select(n => def.Pins.ToList().FindIndex(p => p.Name == n)).Where(i => i >= 0)] : Order(def);

    /// <summary>CI y módulo: caja con la mitad de los pines a la izquierda y la otra a la derecha; cada pin con su nombre (o el rótulo del catálogo). Compacta (<paramref name="used"/>): solo esos pines, con las salidas y la alimentación que entrega a la derecha y lo demás a la izquierda.</summary>
    private static SymbolShape Box(ComponentDefinition def, IReadOnlyList<string>? used)
    {
        var pins = def.Pins;
        var compact = used is { Count: > 0 };
        var shown = Shown(def, used);
        var left = compact ? shown.Where(i => pins[i].Role is not (PinRole.Output or PinRole.PowerOut)).ToList() : shown.Take((shown.Count + 1) / 2).ToList();
        var right = shown.Except(left).ToList();
        var rows = Math.Max(1, Math.Max(left.Count, right.Count));
        var lines = new List<Segment>(Box(-1.5f, -0.5f, 1.5f, rows - 0.5f));
        var ends = new SymbolPin[shown.Count];
        foreach (var (side, sign) in new[] { (left, -1), (right, 1) })
            for (var y = 0; y < side.Count; y++)
            {
                lines.Add(S(sign * 2, y, sign * 1.5f, y));
                ends[shown.IndexOf(side[y])] = new SymbolPin(pins[side[y]].Name, new Point2(sign * 2, y), PinLabel(def, side[y]), Out: new Point2(sign, 0));
            }
        return new SymbolShape(lines, ends, new Point2(0, -1));
    }

    /// <summary>Tira de pines, todos a la izquierda, cada uno con su nombre.</summary>
    private static SymbolShape Connector(ComponentDefinition def, IReadOnlyList<string>? used)
    {
        var pins = def.Pins;
        var shown = Shown(def, used);
        var lines = new List<Segment>(Box(-0.5f, -0.5f, 0.5f, Math.Max(1, shown.Count) - 0.5f));
        var ends = new List<SymbolPin>();
        for (var y = 0; y < shown.Count; y++)
        {
            lines.Add(S(-1, y, -0.5f, y));
            ends.Add(new SymbolPin(pins[shown[y]].Name, new Point2(-1, y), PinLabel(def, shown[y]), Out: new Point2(-1, 0)));
        }
        return new SymbolShape(lines, ends, new Point2(0, -1));
    }
}
