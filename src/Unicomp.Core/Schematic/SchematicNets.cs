// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Geometry;
using Unicomp.Core.Nets;

namespace Unicomp.Core.Schematic;

public enum PortKind { Ground, Power }

/// <summary>Símbolo de masa o flecha de alimentación rotulada que cuelga de un pin en vez de un cable. Align: −1 el rótulo acaba en LabelAt, 0 centrado, 1 empieza.</summary>
public sealed record PowerPort(PinRef Pin, PortKind Kind, string Label, IReadOnlyList<Segment> Lines, Point2 LabelAt, int Align, (Point2 Min, Point2 Max) Bounds);

/// <summary>Etiqueta con el nombre de la red al final de un tramo de cable: une sin dibujarlo lo que lleva el mismo nombre. Ground: en vez del nombre se dibuja el símbolo de masa.</summary>
public sealed record NetFlag(Point2 At, Point2 Direction, string Text, bool Ground = false, int Net = 0)
{
    public int Align => Direction.X > 0 ? 1 : Direction.X < 0 ? -1 : 0;
    public Point2 TextAt => Direction.Y == 0 ? new Point2(At.X + Direction.X * 0.35f, At.Y + 0.15f) : new Point2(At.X, At.Y + (Direction.Y < 0 ? -0.3f : 0.6f));

    /// <summary>Trazos del símbolo de masa de una etiqueta Ground.</summary>
    public IReadOnlyList<Segment> GroundLines => SchematicNets.GroundLines(At, Direction.Y == 0 ? SchematicNets.SideDrop : 0.5f, 1);

    public (Point2 Min, Point2 Max) Bounds
    {
        get
        {
            if (Ground) return (new Point2(At.X - 0.4f, At.Y), new Point2(At.X + 0.4f, GroundLines[^1].A.Y));
            var width = SymbolShape.CharWidth * Text.Length;
            var x = Align > 0 ? TextAt.X : Align < 0 ? TextAt.X - width : TextAt.X - width / 2;
            return (new Point2(MathF.Min(x, At.X), MathF.Min(TextAt.Y - 0.45f, At.Y)), new Point2(MathF.Max(x + width, At.X), MathF.Max(TextAt.Y + 0.1f, At.Y)));
        }
    }
}

/// <summary>
/// Lo que el esquema deduce de las redes del Circuit sin cambiarlo (D-001): qué redes son masa o alimentación y se dibujan con un símbolo en cada pin
/// en vez de cables (las de tres pines o más), el nombre de cada red y qué pines de cada pieza están cableados.
/// </summary>
public sealed class SchematicNets
{
    /// <summary>Pines a partir de los que una red de masa o alimentación se dibuja con símbolos: con dos sigue siendo un cable (si sale largo, partido en dos masas o dos etiquetas).</summary>
    public const int PortPins = 3;
    /// <summary>Lo que baja la masa desde un pin o un tramo que sale de lado: corta, para que sus barras no lleguen a la fila del pin de debajo (a una unidad).</summary>
    internal const float SideDrop = 0.2f;
    private readonly Dictionary<PinRef, int> _net = [];
    private readonly Dictionary<int, (PortKind Kind, string Label)> _ports = [];
    private readonly HashSet<int> _ground = [];
    private readonly Dictionary<int, string> _names = [];
    private readonly Dictionary<string, HashSet<string>> _used = [];
    private readonly IReadOnlyList<PinRef> _reveal;
    private readonly PinIdentity _identity;
    private static readonly HashSet<string> None = [];

    public Circuit.Circuit Circuit { get; }
    public ComponentCatalog Catalog { get; }
    public IReadOnlyList<Net> Nets { get; }

    /// <summary>reveal: pines sin cable que una caja compacta debe enseñar igualmente (los que pide el paso de la guía).</summary>
    public SchematicNets(Circuit.Circuit circuit, ComponentCatalog catalog, IEnumerable<PinRef>? reveal = null)
    {
        ArgumentNullException.ThrowIfNull(circuit);
        ArgumentNullException.ThrowIfNull(catalog);
        _identity = new PinIdentity(circuit, catalog);
        _reveal = [.. (reveal ?? []).Select(_identity.Of)];
        var normalized = circuit.Copy();
        for (int i = 0; i < normalized.Wires.Count; i++)
            normalized.Wires[i] = normalized.Wires[i] with { A = _identity.Of(normalized.Wires[i].A), B = _identity.Of(normalized.Wires[i].B) };
        (Circuit, Catalog, Nets) = (circuit, catalog, normalized.Nets());
        // La masa es una sola: la referencia del simulador (su nodo 0). Otra red con un pin de masa o llamado GND (una segunda fuente sin unir, el nudo que conmuta un MOSFET) no lo es y se dibuja con sus cables.
        var nodes = Sync.CircuitAnalysis.Nodes(circuit, catalog);
        int Node(Net net) => nodes.TryNode(net.Pins[0], out var n) ? n : -net.Id;
        var members = Nets.ToDictionary(n => n.Id, n => n.Pins.Select(p => (Ref: p, Def: Definition(p.Component))).Select(x => (x.Ref, x.Def, Pin: x.Def.Pins.FirstOrDefault(d => d.Name == x.Ref.Pin))).ToList());
        var grounded = Nets.Where(n => members[n.Id].Any(x => x.Pin?.Role == PinRole.Ground || x.Ref.Pin.StartsWith("GND", StringComparison.OrdinalIgnoreCase))).ToList();
        var reference = grounded.Where(n => Node(n) == 0).Select(n => n.Id).ToHashSet();
        if (reference.Count == 0 && grounded.Count > 0) reference.Add(grounded[0].Id);
        var texts = new List<(Net Net, string Text, string Owner, bool Port)>();
        foreach (var net in Nets)
        {
            foreach (var pin in net.Pins)
            {
                _net[pin] = net.Id;
                if (!_used.TryGetValue(pin.Component, out var used)) _used[pin.Component] = used = [];
                used.Add(pin.Pin);
            }
            var pins = members[net.Id];
            if (reference.Contains(net.Id))
            {
                _ground.Add(net.Id);
                _names[net.Id] = "GND";
                if (net.Pins.Count >= PortPins) _ports[net.Id] = (PortKind.Ground, "GND");
                continue;
            }
            if (grounded.Contains(net))
            {
                var pin = pins.First(x => x.Pin?.Role == PinRole.Ground || x.Ref.Pin.StartsWith("GND", StringComparison.OrdinalIgnoreCase)).Ref;
                texts.Add((net, pin.ToString(), pin.Component, false));
                continue;
            }
            var rail = pins.Where(x => x.Pin?.Role == PinRole.PowerOut).Concat(pins.Where(x => x.Pin?.Role == PinRole.PowerIn)).ToList();
            var railName = rail.Select(x => (Text: RailName(x.Ref, x.Def, x.Pin!), Owner: x.Ref.Component)).FirstOrDefault(n => n.Text is not null);
            var named = pins.FirstOrDefault(x => x.Def.Electrical.Model == ElectricalModel.Microcontroller);
            if (net.Pins.Count >= PortPins && rail.Count > 0) texts.Add((net, railName.Text ?? "VCC", railName.Owner ?? rail[0].Ref.Component, true));
            else if (railName.Text is not null) texts.Add((net, railName.Text, railName.Owner, false));
            else if (named.Def is not null) texts.Add((net, named.Ref.Pin, named.Ref.Component, false));
            // Sin riel ni micro, la red se llama por el pin de la pieza de más patas («U3.CURSOR»): un pin es de una sola red, así que no se repite.
            // A igual número de patas desempata la referencia: el nombre no cambia al recablear.
            else _names[net.Id] = pins.OrderByDescending(x => x.Def.Pins.Count).ThenBy(x => x.Ref.Component, StringComparer.Ordinal).ThenBy(x => x.Ref.Pin, StringComparer.Ordinal).First().Ref.ToString();
        }
        // El nombre es la conexión: dos redes distintas nunca llevan el mismo; al repetirse se añade quién lo da («5 V (U4)»).
        var nodeOf = Nets.ToDictionary(n => n.Id, Node);
        foreach (var (net, text, owner, port) in texts)
        {
            var name = texts.Any(t => t.Text == text && nodeOf[t.Net.Id] != nodeOf[net.Id]) ? $"{text} ({owner})" : text;
            if (_names.Any(n => n.Value == name && nodeOf[n.Key] != nodeOf[net.Id])) name = $"{name} N{net.Id}";
            _names[net.Id] = name;
            if (port) _ports[net.Id] = (PortKind.Power, name);
        }
    }

    /// <summary>La tensión del riel con el mismo formato en todos («12 V» de una fuente, «5 V» del VIN del micro, «3,3 V» de un pin 3V3); el nombre del pin (VCC) solo si no dice tensión.</summary>
    private string? RailName(PinRef pin, ComponentDefinition def, PinDefinition definition)
    {
        if (def.Electrical.Model == ElectricalModel.Supply) return Editor.UnitValue.Format(Circuit.Component(pin.Component).Value ?? def.Electrical.Value, "V");
        if (definition.NominalVoltage is { } v) return Editor.UnitValue.Format(v, "V");
        if (char.IsAsciiDigit(pin.Pin[0]) && double.TryParse(pin.Pin.Replace('V', '.').Replace('v', '.').TrimEnd('.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var named))
            return Editor.UnitValue.Format(named, "V");
        return pin.Pin.Length <= 4 && pin.Pin.Contains('V', StringComparison.OrdinalIgnoreCase) ? pin.Pin : null;
    }

    private ComponentDefinition Definition(string reference) => Catalog.Get(Circuit.Component(reference).DefinitionId);

    /// <summary>Red del pin; 0 si no tiene cable.</summary>
    public int NetOf(PinRef pin) => _net.GetValueOrDefault(_identity.Of(pin));

    public string NameOf(int net) => _names.GetValueOrDefault(net, "");

    /// <summary>Masa o alimentación con su rótulo si la red del pin se dibuja con símbolos; null si va con cables.</summary>
    public (PortKind Kind, string Label)? PortOf(PinRef pin) => _ports.TryGetValue(NetOf(pin), out var port) ? port : null;

    public bool IsPort(Wire wire)
    {
        ArgumentNullException.ThrowIfNull(wire);
        return PortOf(wire.A) is not null;
    }

    /// <summary>La red es de masa aunque se dibuje con cable (dos pines): no ordena la señal.</summary>
    public bool IsGround(int net) => _ground.Contains(net);

    /// <summary>Pines cableados de la pieza.</summary>
    public IReadOnlySet<string> Used(string reference) => _used.GetValueOrDefault(reference, None);

    /// <summary>El símbolo tal como se pinta: su unidad y, si es una caja compacta, solo los pines de <see cref="Shown"/>.</summary>
    public SymbolShape Shape(SymbolPlacement symbol)
    {
        ArgumentNullException.ThrowIfNull(symbol);
        var def = Definition(symbol.Reference);
        return SymbolShapes.Of(def, symbol.Unit, symbol.Compact || SymbolShapes.KindOf(def) == SymbolKind.Source ? Shown(symbol) : null);
    }

    /// <summary>Pines que enseña la caja compacta: los que ya enseñaba, en su orden, y detrás los cableados o pedidos que falten.</summary>
    public IReadOnlyList<string> Shown(SymbolPlacement symbol)
    {
        ArgumentNullException.ThrowIfNull(symbol);
        var def = Definition(symbol.Reference);
        var used = Used(symbol.Reference);
        var kept = (symbol.Shown?.Split(' ', StringSplitOptions.RemoveEmptyEntries) ?? []).Where(n => def.Pins.Any(p => p.Name == n)).ToList();
        return [.. kept, .. SymbolShapes.Order(def).Select(i => def.Pins[i].Name).Where(n => !kept.Contains(n) && (used.Contains(n) || _reveal.Contains(new PinRef(symbol.Reference, n))))];
    }

    /// <summary>El símbolo (de la unidad que lo lleva) y el extremo del pin en el esquema; un pin que el símbolo no enseña cae en su extremo derecho.</summary>
    public Point2 PinPosition(PinRef pin, Schematic schematic) => Pin(pin, schematic).At;

    /// <summary>Extremo del pin y hacia dónde sale su cable.</summary>
    public (Point2 At, Point2 Out) Pin(PinRef pin, Schematic schematic)
    {
        ArgumentNullException.ThrowIfNull(schematic);
        pin = _identity.Of(pin);
        var def = Definition(pin.Component);
        if (def.Pins.All(p => p.Name != pin.Pin)) throw new KeyNotFoundException($"{pin} no existe.");
        for (var unit = SymbolShapes.Units(def) - 1; unit >= 0; unit--)
        {
            if (unit > 0 && SymbolShapes.Of(def, unit).Pins.All(p => p.Name != pin.Pin)) continue;
            var symbol = schematic.SymbolOf(pin.Component, unit) ?? throw new InvalidOperationException($"{pin.Component} no está en el esquema.");
            var found = Shape(symbol).Pins.FirstOrDefault(p => p.Name == pin.Pin);
            return found is null ? (symbol.ToWorld(new Point2(1, 0)), new Point2(1, 0)) : (symbol.ToWorld(found.End), symbol.Turn(found.Direction));
        }
        throw new InvalidOperationException($"{pin.Component} no está en el esquema.");
    }

    /// <summary>Masas y flechas de alimentación de los pines del símbolo.</summary>
    public IEnumerable<PowerPort> Ports(SymbolPlacement symbol)
    {
        ArgumentNullException.ThrowIfNull(symbol);
        foreach (var pin in Shape(symbol).Pins)
        {
            var reference = new PinRef(symbol.Reference, pin.Name);
            if (PortOf(reference) is { } port) yield return Glyph(reference, port.Kind, port.Label, symbol.ToWorld(pin.End), symbol.Turn(pin.Direction));
        }
    }

    /// <summary>La masa cuelga hacia abajo y la alimentación apunta hacia arriba; de un pin lateral la masa baja un poco tras un codo corto y la alimentación sigue de lado con el rótulo a continuación; del pin que mira hacia abajo la alimentación es una barra con el rótulo debajo.</summary>
    private static PowerPort Glyph(PinRef pin, PortKind kind, string label, Point2 e, Point2 d)
    {
        var lines = new List<Segment>();
        Point2 at;
        var align = 0;
        if (kind == PortKind.Ground)
        {
            var m = d.Y == 0 ? new Point2(e.X + d.X * 0.5f, e.Y) : e;
            if (m != e) lines.Add(new Segment(e, m));
            lines.AddRange(GroundLines(m, d.Y == 0 ? SideDrop : 0.5f, d.Y < 0 ? -1 : 1));
            at = m;
        }
        else
        {
            var tip = new Point2(e.X + d.X * 0.6f, e.Y + d.Y * 0.6f);
            // Del pin que mira hacia abajo no sale una flecha (apuntando al suelo se leería como masa o riel negativo): un tramo y una barra, sin sentido.
            if (d.Y > 0) lines.AddRange([new Segment(e, tip), new Segment(new Point2(tip.X - 0.3f, tip.Y), new Point2(tip.X + 0.3f, tip.Y))]);
            else lines.AddRange(SymbolShapes.Arrow(e.X, e.Y, tip.X, tip.Y));
            (at, align) = d.Y == 0 ? (new Point2(tip.X + d.X * 0.15f, tip.Y + 0.15f), (int)d.X) : (new Point2(tip.X, tip.Y + (d.Y < 0 ? -0.15f : 0.5f)), 0);
        }
        var points = lines.SelectMany(l => new[] { l.A, l.B }).ToList();
        if (kind == PortKind.Power)
        {
            var width = SymbolShape.CharWidth * label.Length;
            var x = align > 0 ? at.X : align < 0 ? at.X - width : at.X - width / 2;
            points.Add(new Point2(x, at.Y - 0.4f));
            points.Add(new Point2(x + width, at.Y + 0.1f));
        }
        return new PowerPort(pin, kind, label, lines, at, align, (new Point2(points.Min(p => p.X), points.Min(p => p.Y)), new Point2(points.Max(p => p.X), points.Max(p => p.Y))));
    }

    /// <summary>Bajada y tres barras de la masa desde <paramref name="from"/>; sign −1 la dibuja hacia arriba.</summary>
    internal static IReadOnlyList<Segment> GroundLines(Point2 from, float drop, int sign)
    {
        var lines = new List<Segment> { new(from, new Point2(from.X, from.Y + drop * sign)) };
        for (var i = 0; i < 3; i++)
        {
            var (half, y) = (0.4f - 0.15f * i, from.Y + (drop + 0.15f * i) * sign);
            lines.Add(new Segment(new Point2(from.X - half, y), new Point2(from.X + half, y)));
        }
        return lines;
    }

    /// <summary>Texto de la referencia («U1:B» en una pieza de varios símbolos) y del valor.</summary>
    public (string Reference, string Value) Texts(SymbolPlacement symbol)
    {
        ArgumentNullException.ThrowIfNull(symbol);
        var c = Circuit.Component(symbol.Reference);
        var def = Catalog.Get(c.DefinitionId);
        return (SymbolShapes.ReferenceText(def, symbol), symbol.Unit == 0 ? SymbolShapes.LabelText(def, c) : "");
    }

    /// <summary>Cajas que ocupa el símbolo: su cuerpo con las masas y alimentaciones de sus pines, y su referencia con el valor.</summary>
    public ((Point2 Min, Point2 Max) Body, (Point2 Min, Point2 Max) Label) Boxes(SymbolPlacement symbol)
    {
        var shape = Shape(symbol);
        var (min, max) = shape.Bounds(symbol);
        foreach (var port in Ports(symbol))
            (min, max) = (new Point2(MathF.Min(min.X, port.Bounds.Min.X), MathF.Min(min.Y, port.Bounds.Min.Y)), new Point2(MathF.Max(max.X, port.Bounds.Max.X), MathF.Max(max.Y, port.Bounds.Max.Y)));
        var (reference, value) = Texts(symbol);
        return ((min, max), shape.LabelBox(symbol, reference, value));
    }

    /// <summary>Etiquetas de red: los dos lados del hueco de cada cable partido, una por punto.</summary>
    public IReadOnlyList<NetFlag> Flags(Schematic schematic)
    {
        ArgumentNullException.ThrowIfNull(schematic);
        var flags = new Dictionary<Point2, NetFlag>();
        foreach (var w in schematic.Wires.Where(w => w.Gap > 0 && w.Gap < w.Points.Count))
        {
            if (Circuit.Wires.FirstOrDefault(c => c.Id == w.WireId) is not { } wire) continue;
            var net = NetOf(wire.A);
            Add(w.Points[w.Gap - 1], w.Gap >= 2 ? w.Points[w.Gap - 2] : w.Points[w.Gap - 1]);
            Add(w.Points[w.Gap], w.Gap + 1 < w.Points.Count ? w.Points[w.Gap + 1] : w.Points[w.Gap]);
            void Add(Point2 at, Point2 from) => flags.TryAdd(at, new NetFlag(at, Direction(from, at), NameOf(net), IsGround(net), net));
        }
        return [.. flags.Values];
    }

    private static Point2 Direction(Point2 from, Point2 to)
    {
        var (dx, dy) = (to.X - from.X, to.Y - from.Y);
        return dx == 0 && dy == 0 ? new Point2(1, 0) : MathF.Abs(dx) >= MathF.Abs(dy) ? new Point2(MathF.Sign(dx), 0) : new Point2(0, MathF.Sign(dy));
    }

    /// <summary>Puntos de unión: donde se juntan tres o más tramos de la misma red (los cables de una red comparten tronco) o un cable pasa por el extremo de un pin.</summary>
    public IReadOnlyList<Point2> Junctions(Schematic schematic)
    {
        ArgumentNullException.ThrowIfNull(schematic);
        var edges = new HashSet<(int Net, int X, int Y, bool Horizontal)>();
        foreach (var w in schematic.Wires)
        {
            if (Circuit.Wires.FirstOrDefault(c => c.Id == w.WireId) is not { } wire) continue;
            var net = NetOf(wire.A);
            foreach (var segment in w.Drawn())
            {
                var (ax, ay, bx, by) = (Half(segment.A.X), Half(segment.A.Y), Half(segment.B.X), Half(segment.B.Y));
                if (ay == by) for (var x = Math.Min(ax, bx); x < Math.Max(ax, bx); x++) edges.Add((net, x, ay, true));
                else if (ax == bx) for (var y = Math.Min(ay, by); y < Math.Max(ay, by); y++) edges.Add((net, ax, y, false));
            }
        }
        var degree = new Dictionary<(int Net, int X, int Y), int>();
        void Count((int, int, int) key) => degree[key] = degree.GetValueOrDefault(key) + 1;
        foreach (var (net, x, y, horizontal) in edges)
        {
            Count((net, x, y));
            Count(horizontal ? (net, x + 1, y) : (net, x, y + 1));
        }
        foreach (var s in schematic.Symbols)
            foreach (var pin in Shape(s).Pins)
            {
                var at = s.ToWorld(pin.End);
                var key = (NetOf(new PinRef(s.Reference, pin.Name)), Half(at.X), Half(at.Y));
                if (key.Item1 != 0 && degree.ContainsKey(key)) Count(key);
            }
        return [.. degree.Where(d => d.Value >= 3).Select(d => new Point2(d.Key.X / 2f, d.Key.Y / 2f))];
    }

    private static int Half(float v) => (int)MathF.Round(v * 2);
}
