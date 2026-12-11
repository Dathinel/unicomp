// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Editor;
using Unicomp.Core.Geometry;

namespace Unicomp.Core.Schematic;

/// <summary>Con qué tinta se pinta cada trazo o texto del esquema; la App y el SVG eligen color y tamaño.</summary>
public enum Ink { Symbol, Pin, PinLabel, Port, PortLabel, Wire, Junction, Flag, Reference, Value, Live }

/// <summary>Trazo, punto o texto del esquema en coordenadas de rejilla. Owner: la referencia del símbolo o el id del cable al que pertenece.</summary>
public abstract record DrawItem(Ink Ink, string? Owner);

/// <summary>Pin: en un trazo de masa o alimentación, el pin del que cuelga.</summary>
public sealed record DrawLine(Point2 A, Point2 B, Ink Ink, string? Owner = null, string? Pin = null) : DrawItem(Ink, Owner);

/// <summary>Pin: nombre del pin si el punto es su extremo.</summary>
public sealed record DrawDot(Point2 At, Ink Ink, string? Owner = null, string? Pin = null) : DrawItem(Ink, Owner);

/// <summary>Align: −1 el texto acaba en At, 0 centrado, 1 empieza. At es la línea base.</summary>
public sealed record DrawText(Point2 At, string Text, Ink Ink, int Align = 0, string? Owner = null) : DrawItem(Ink, Owner);

/// <summary>El esquema como lista de trazos, puntos y textos: símbolos, masas y alimentaciones, cables, uniones, etiquetas de red, referencias con su valor y, con una instantánea de la simulación, la tensión de cada red y la corriente de cada pieza de dos patas. Lo pintan igual la App y el SVG.</summary>
public static class SchematicDrawing
{
    public static IReadOnlyList<DrawItem> Build(Circuit.Circuit circuit, Schematic schematic, ComponentCatalog catalog, SimulationSnapshot? live = null)
    {
        ArgumentNullException.ThrowIfNull(circuit);
        ArgumentNullException.ThrowIfNull(schematic);
        ArgumentNullException.ThrowIfNull(catalog);
        var nets = new SchematicNets(circuit, catalog);
        var items = new List<DrawItem>();
        foreach (var s in schematic.Symbols)
        {
            var shape = nets.Shape(s);
            foreach (var l in shape.Lines) items.Add(new DrawLine(s.ToWorld(l.A), s.ToWorld(l.B), Ink.Symbol, s.Reference));
            foreach (var t in shape.Texts ?? [])
            {
                var at = s.ToWorld(t.At);
                items.Add(new DrawText(new Point2(at.X, at.Y + 0.15f), t.Text, Ink.PinLabel, 0, s.Reference));
            }
            foreach (var p in shape.Pins)
            {
                var end = s.ToWorld(p.End);
                items.Add(new DrawDot(end, Ink.Pin, s.Reference, p.Name));
                if (p.Label is null) continue;
                // Pata vertical (conector girado): el rótulo va dentro del cuerpo, centrado bajo (o sobre) su pata; de lado quedaría más cerca de la vecina.
                if (s.Turn(p.Direction) is { X: 0 } outward && !p.LabelOutside)
                {
                    items.Add(new DrawText(new Point2(end.X, end.Y - outward.Y * 1.0f + 0.15f), p.Label, Ink.PinLabel, 0, s.Reference));
                    continue;
                }
                // El rótulo va hacia dentro del cuerpo (módulos) o hacia fuera (fuente).
                var toRight = (end.X < s.Position.X) != p.LabelOutside;
                items.Add(new DrawText(new Point2(end.X + (toRight ? 0.6f : -0.6f), end.Y + 0.15f), p.Label, Ink.PinLabel, toRight ? 1 : -1, s.Reference));
            }
            foreach (var port in nets.Ports(s))
            {
                foreach (var l in port.Lines) items.Add(new DrawLine(l.A, l.B, Ink.Port, s.Reference, port.Pin.Pin));
                if (port.Kind == PortKind.Power) items.Add(new DrawText(port.LabelAt, port.Label, Ink.PortLabel, port.Align, s.Reference));
            }
        }
        foreach (var w in schematic.Wires)
            foreach (var segment in w.Drawn()) items.Add(new DrawLine(segment.A, segment.B, Ink.Wire, w.WireId));
        foreach (var at in nets.Junctions(schematic)) items.Add(new DrawDot(at, Ink.Junction));
        foreach (var flag in nets.Flags(schematic))
        {
            if (flag.Ground)
            {
                foreach (var l in flag.GroundLines) items.Add(new DrawLine(l.A, l.B, Ink.Port));
                continue;
            }
            var (d, n) = (flag.Direction, new Point2(-flag.Direction.Y, flag.Direction.X));
            var tip = new Point2(flag.At.X + d.X * 0.25f, flag.At.Y + d.Y * 0.25f);
            items.Add(new DrawLine(new Point2(flag.At.X + n.X * 0.2f, flag.At.Y + n.Y * 0.2f), tip, Ink.Flag));
            items.Add(new DrawLine(new Point2(flag.At.X - n.X * 0.2f, flag.At.Y - n.Y * 0.2f), tip, Ink.Flag));
            items.Add(new DrawLine(new Point2(flag.At.X + n.X * 0.2f, flag.At.Y + n.Y * 0.2f), new Point2(flag.At.X - n.X * 0.2f, flag.At.Y - n.Y * 0.2f), Ink.Flag));
            items.Add(new DrawText(flag.TextAt, flag.Text, Ink.Flag, flag.Align));
        }
        foreach (var s in schematic.Symbols)
        {
            var shape = nets.Shape(s);
            var (reference, value) = nets.Texts(s);
            var at = shape.LabelAt(s);
            var align = shape.Align(s);
            items.Add(new DrawText(at, reference, Ink.Reference, align, s.Reference));
            if (value.Length > 0) items.Add(new DrawText(new Point2(at.X, at.Y + 0.5f), value, Ink.Value, align, s.Reference));
        }
        if (live is not null) items.AddRange(Live(items, nets, schematic, live));
        return items;
    }

    /// <summary>Solo los rótulos de tensión y corriente, colocados sobre lo ya dibujado (<paramref name="drawn"/>, el esquema sin ellos): la vista los renueva sin reconstruir lo demás.</summary>
    public static IReadOnlyList<DrawText> Live(IReadOnlyList<DrawItem> drawn, Circuit.Circuit circuit, Schematic schematic, ComponentCatalog catalog, SimulationSnapshot live)
    {
        ArgumentNullException.ThrowIfNull(drawn);
        ArgumentNullException.ThrowIfNull(circuit);
        ArgumentNullException.ThrowIfNull(schematic);
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(live);
        return Live(drawn, new SchematicNets(circuit, catalog), schematic, live);
    }

    /// <summary>Caja que ocupa el texto en la rejilla (ancho estimado; At es su línea base).</summary>
    public static (Point2 Min, Point2 Max) TextBox(DrawText text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var width = (text.Ink == Ink.Live ? LiveCharWidth : SymbolShape.CharWidth) * text.Text.Length;
        var x = text.Align > 0 ? text.At.X : text.Align < 0 ? text.At.X - width : text.At.X - width / 2;
        return (new Point2(x, text.At.Y - 0.4f), new Point2(x + width, text.At.Y + 0.1f));
    }

    // Los rótulos en vivo van en letra más pequeña que la referencia y el valor.
    private const float LiveCharWidth = 0.25f;

    /// <summary>
    /// Tensión de cada red que no es la masa y corriente de cada pieza de dos patas. Cada rótulo prueba sus sitios en orden y se queda con el primero que no pisa
    /// otro texto, un símbolo ni un cable (sobre el cable de otra red se leería como su tensión): la tensión, sobre o bajo un tramo horizontal de su red, a un lado
    /// de uno vertical o junto a uno de sus pines; la corriente, bajo o sobre la pieza tumbada y a un lado u otro de la de pie. Si ninguno queda libre no se pinta
    /// (el multímetro la da). Piezas en serie sin nudo entre ellas llevan la misma corriente: se rotula una.
    /// </summary>
    private static List<DrawText> Live(IReadOnlyList<DrawItem> drawn, SchematicNets nets, Schematic schematic, SimulationSnapshot live)
    {
        var circuit = nets.Circuit;
        var labels = new List<DrawText>();
        var texts = drawn.OfType<DrawText>().Select(TextBox).ToList();
        var lines = drawn.OfType<DrawLine>().Select(l => (Min: new Point2(MathF.Min(l.A.X, l.B.X), MathF.Min(l.A.Y, l.B.Y)), Max: new Point2(MathF.Max(l.A.X, l.B.X), MathF.Max(l.A.Y, l.B.Y)))).ToList();
        bool Free((Point2 Min, Point2 Max) box)
        {
            bool Hits((Point2 Min, Point2 Max) other, float margin) => box.Min.X < other.Max.X + margin && box.Max.X > other.Min.X - margin && box.Min.Y < other.Max.Y + margin && box.Max.Y > other.Min.Y - margin;
            return !texts.Any(t => Hits(t, 0.1f)) && !lines.Any(l => Hits(l, 0.05f));
        }
        bool Put(DrawText label)
        {
            var box = TextBox(label);
            if (!Free(box)) return false;
            labels.Add(label);
            texts.Add(box);
            return true;
        }

        var segments = new Dictionary<int, List<Segment>>();
        foreach (var w in schematic.Wires)
        {
            if (circuit.Wires.FirstOrDefault(c => c.Id == w.WireId) is not { } wire) continue;
            var net = nets.NetOf(wire.A);
            if (!segments.TryGetValue(net, out var list)) segments[net] = list = [];
            list.AddRange(w.Drawn());
        }
        foreach (var net in nets.Nets)
        {
            if (nets.IsGround(net.Id) || nets.PortOf(net.Pins[0]) is not null || live.Voltage(net.Pins[0]) is not { } volts) continue;
            var text = Measurement.Format(volts, "V");
            var width = LiveCharWidth * text.Length;
            IEnumerable<DrawText> Places()
            {
                var own = segments.GetValueOrDefault(net.Id) ?? [];
                foreach (var s in own.Where(s => s.A.Y == s.B.Y && Length(s) >= width + 0.2f).OrderByDescending(Length))
                {
                    var x = (s.A.X + s.B.X) / 2;
                    yield return new DrawText(new Point2(x, s.A.Y - 0.2f), text, Ink.Live);
                    yield return new DrawText(new Point2(x, s.A.Y + 0.55f), text, Ink.Live);
                }
                foreach (var s in own.Where(s => s.A.X == s.B.X && Length(s) >= 0.6f).OrderByDescending(Length))
                {
                    var y = (s.A.Y + s.B.Y) / 2 + 0.15f;
                    yield return new DrawText(new Point2(s.A.X + 0.2f, y), text, Ink.Live, 1);
                    yield return new DrawText(new Point2(s.A.X - 0.2f, y), text, Ink.Live, -1);
                }
                foreach (var pin in net.Pins.Where(p => schematic.Symbols.Any(x => x.Reference == p.Component)))
                {
                    var (at, direction) = nets.Pin(pin, schematic);
                    yield return new DrawText(new Point2(at.X + 0.2f + direction.X * 0.2f, at.Y - 0.2f), text, Ink.Live, 1);
                    yield return new DrawText(new Point2(at.X - 0.2f + direction.X * 0.2f, at.Y - 0.2f), text, Ink.Live, -1);
                    // A la altura del nudo, a un lado: entre dos piezas de pie no hay sitio encima.
                    yield return new DrawText(new Point2(at.X + 0.3f, at.Y + 0.15f), text, Ink.Live, 1);
                    yield return new DrawText(new Point2(at.X - 0.3f, at.Y + 0.15f), text, Ink.Live, -1);
                }
            }
            _ = Places().Any(Put);
        }

        // Dos piezas de dos patas unidas por una red de solo esos dos pines van en serie.
        var two = schematic.Symbols.Where(s => nets.Shape(s).Pins.Count == 2).ToList();
        var series = two.ToDictionary(s => s.Reference, s => s.Reference);
        string Root(string r) => series[r] == r ? r : series[r] = Root(series[r]);
        foreach (var net in nets.Nets.Where(n => n.Pins.Count == 2 && n.Pins.All(p => series.ContainsKey(p.Component))))
            series[Root(net.Pins[0].Component)] = Root(net.Pins[1].Component);
        var done = new HashSet<string>();
        foreach (var s in two)
        {
            var amps = live.Current(s.Reference);
            if (Math.Abs(amps) < 1e-9 || done.Contains(Root(s.Reference))) continue;
            var (min, max) = nets.Shape(s).Bounds(s);
            var text = Measurement.Format(Math.Abs(amps), "A");
            var (cx, cy) = ((min.X + max.X) / 2, (min.Y + max.Y) / 2 + 0.15f);
            // Tumbada, bajo el cuerpo o sobre él; de pie, del lado contrario a su referencia o del otro.
            DrawText[] places = s.Rotation % 2 == 0
                ? [new(new Point2(cx, max.Y + 0.75f), text, Ink.Live, 0, s.Reference), new(new Point2(cx, min.Y - 0.3f), text, Ink.Live, 0, s.Reference)]
                : [new(new Point2(max.X + 0.3f, cy), text, Ink.Live, 1, s.Reference), new(new Point2(min.X - 0.3f, cy), text, Ink.Live, -1, s.Reference)];
            if (s.Rotation % 2 != 0 && nets.Shape(s).Align(s) > 0) Array.Reverse(places);
            if (places.Any(Put)) done.Add(Root(s.Reference));
        }
        return labels;
    }

    private static float Length(Segment s) => MathF.Abs(s.B.X - s.A.X) + MathF.Abs(s.B.Y - s.A.Y);
}
