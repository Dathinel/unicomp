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
                items.Add(new DrawLine(flag.At, new Point2(flag.At.X, flag.At.Y + 0.5f), Ink.Port));
                for (var i = 0; i < 3; i++) items.Add(new DrawLine(new Point2(flag.At.X - 0.4f + 0.15f * i, flag.At.Y + 0.5f + 0.15f * i), new Point2(flag.At.X + 0.4f - 0.15f * i, flag.At.Y + 0.5f + 0.15f * i), Ink.Port));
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
            var align = shape.StartAligned(s) ? 1 : 0;
            items.Add(new DrawText(at, reference, Ink.Reference, align, s.Reference));
            if (value.Length > 0) items.Add(new DrawText(new Point2(at.X, at.Y + 0.5f), value, Ink.Value, align, s.Reference));
        }
        if (live is not null) Live(items, nets, schematic, live);
        return items;
    }

    /// <summary>Tensión de cada red que no es masa junto a su tramo de cable más largo (o a su primer pin si no lleva cable) y corriente de cada pieza de dos patas bajo su cuerpo.</summary>
    private static void Live(List<DrawItem> items, SchematicNets nets, Schematic schematic, SimulationSnapshot live)
    {
        var circuit = nets.Circuit;
        var segments = new Dictionary<int, Segment>();
        foreach (var w in schematic.Wires)
        {
            if (circuit.Wires.FirstOrDefault(c => c.Id == w.WireId) is not { } wire) continue;
            var net = nets.NetOf(wire.A);
            foreach (var segment in w.Drawn())
                if (!segments.TryGetValue(net, out var best) || Length(segment) > Length(best)) segments[net] = segment;
        }
        foreach (var net in nets.Nets)
        {
            if (nets.IsGround(net.Id) || live.Voltage(net.Pins[0]) is not { } volts) continue;
            var text = Measurement.Format(volts, "V");
            if (segments.TryGetValue(net.Id, out var s) && Length(s) >= 1)
            {
                var middle = new Point2((s.A.X + s.B.X) / 2, (s.A.Y + s.B.Y) / 2);
                items.Add(s.A.Y == s.B.Y ? new DrawText(new Point2(middle.X, middle.Y - 0.2f), text, Ink.Live) : new DrawText(new Point2(middle.X + 0.2f, middle.Y + 0.15f), text, Ink.Live, 1));
            }
            else if (nets.PortOf(net.Pins[0]) is null && schematic.Symbols.Any(x => x.Reference == net.Pins[0].Component))
            {
                var (at, direction) = nets.Pin(net.Pins[0], schematic);
                items.Add(new DrawText(new Point2(at.X + 0.2f + direction.X * 0.2f, at.Y - 0.2f), text, Ink.Live, 1));
            }
        }
        foreach (var s in schematic.Symbols)
        {
            var shape = nets.Shape(s);
            var amps = live.Current(s.Reference);
            if (shape.Pins.Count != 2 || Math.Abs(amps) < 1e-9) continue;
            var (min, max) = shape.Bounds(s);
            var text = Measurement.Format(Math.Abs(amps), "A");
            // Tumbada, bajo el cuerpo; de pie, del lado contrario a su referencia.
            if (s.Rotation % 2 == 0) items.Add(new DrawText(new Point2((min.X + max.X) / 2, max.Y + 0.75f), text, Ink.Live, 0, s.Reference));
            else if (shape.LabelAt(s).X < min.X) items.Add(new DrawText(new Point2(max.X + 0.3f, (min.Y + max.Y) / 2 + 0.15f), text, Ink.Live, 1, s.Reference));
            else items.Add(new DrawText(new Point2(min.X - 0.3f, (min.Y + max.Y) / 2 + 0.15f), text, Ink.Live, -1, s.Reference));
        }
    }

    private static float Length(Segment s) => MathF.Abs(s.B.X - s.A.X) + MathF.Abs(s.B.Y - s.A.Y);
}
