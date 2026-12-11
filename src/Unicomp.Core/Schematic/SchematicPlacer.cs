// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Geometry;

namespace Unicomp.Core.Schematic;

/// <summary>
/// Coloca los símbolos que faltan por flujo de señal, sin mover los que ya están. Las redes de señal (las que llevan cable) unen los símbolos en bloques;
/// el microcontrolador hace de eje: lo que le entrega señal va a su izquierda y lo que él maneja (LED, motores) a su derecha, cada bloque en su franja.
/// Dentro del bloque las columnas salen del camino más largo (lo que entra a un operacional queda a su izquierda y lo que cuelga de su salida a su derecha)
/// y cada símbolo se alinea con el pin del vecino al que se une. Las piezas de dos patas con una en masa o alimentación van de pie, colgadas del pin del que salen.
/// </summary>
internal static class SchematicPlacer
{
    private const int CompactPins = 8;
    private const float BandGap = 2;
    private readonly record struct Unit(string Reference, int Index);
    private sealed record Slot(SymbolPlacement Symbol, (Point2 Min, Point2 Max) Body, (Point2 Min, Point2 Max) Label, List<(Point2 At, int Net)> Pins);

    public static void Place(Circuit.Circuit circuit, Schematic schematic, SchematicNets nets) => new Run(circuit, schematic, nets).Place();

    /// <summary>Los dos símbolos se pisan o quedan a menos del margen; dos pines de la misma red pueden tocarse (dos resistencias de pie en un mismo nudo).</summary>
    public static bool Clash(SchematicNets nets, SymbolPlacement a, SymbolPlacement b) => Clash(SlotOf(nets, a), SlotOf(nets, b));

    /// <summary>Sitio libre más cercano (en espiral por distancia Manhattan) para el símbolo, que no está en el esquema.</summary>
    public static Point2 NearestFree(SchematicNets nets, Schematic schematic, SymbolPlacement symbol)
    {
        var placed = schematic.Symbols.Select(s => SlotOf(nets, s)).ToList();
        return Spiral(symbol.Position, p => IsFree(SlotOf(nets, symbol with { Position = p }), placed, schematic));
    }

    private static Point2 Spiral(Point2 from, Func<Point2, bool> free)
    {
        for (var d = 0; ; d++)
            for (var dx = -d; dx <= d; dx++)
                foreach (var dy in new[] { d - Math.Abs(dx), Math.Abs(dx) - d })
                {
                    var p = new Point2(from.X + dx, from.Y + dy);
                    if (free(p)) return p;
                }
    }

    private static Slot SlotOf(SchematicNets nets, SymbolPlacement s)
    {
        var (body, label) = nets.Boxes(s);
        return new Slot(s, body, label, [.. nets.Shape(s).Pins.Select(p => (s.ToWorld(p.End), nets.NetOf(new PinRef(s.Reference, p.Name))))]);
    }

    private static bool IsFree(Slot slot, List<Slot> placed, Schematic schematic) =>
        !placed.Any(o => Clash(slot, o)) && !schematic.Wires.Any(w => AutoLayoutSchematic.Crosses(w, slot.Body));

    private static bool Clash(Slot a, Slot b)
    {
        (Point2 Min, Point2 Max)[] boxesA = [a.Body, a.Label], boxesB = [b.Body, b.Label];
        // El margen justo (0,5) no es pisarse: sin la holgura, el redondeo de float lo decidía según dónde cayera el bloque en la hoja.
        if (!boxesA.Any(x => boxesB.Any(y => Overlap(Grow(x, AutoLayoutSchematic.LabelMargin - 0.01f), y)))) return false;
        if (boxesA.Any(x => boxesB.Any(y => Overlap(x, y)))) return true;
        return !a.Pins.Any(p => p.Net != 0 && b.Pins.Contains(p));
    }

    private static (Point2 Min, Point2 Max) Grow((Point2 Min, Point2 Max) r, float by) => (new Point2(r.Min.X - by, r.Min.Y - by), new Point2(r.Max.X + by, r.Max.Y + by));

    // Tocarse por el borde no es pisarse.
    private static bool Overlap((Point2 Min, Point2 Max) a, (Point2 Min, Point2 Max) b) => a.Min.X < b.Max.X && a.Max.X > b.Min.X && a.Min.Y < b.Max.Y && a.Max.Y > b.Min.Y;

    private sealed class Run
    {
        private readonly Circuit.Circuit _circuit;
        private readonly Schematic _schematic;
        private readonly SchematicNets _nets;
        private readonly ComponentCatalog _catalog;
        private readonly List<Unit> _units = [];
        private readonly Dictionary<Unit, ComponentDefinition> _defs = [];
        private readonly Dictionary<Unit, List<string>> _pins = [];
        // Redes de señal: las que llevan cable y no son de masa.
        private readonly Dictionary<int, List<(Unit Unit, string Pin)>> _signal = [];
        private readonly Dictionary<Unit, List<Unit>> _adjacent = [];
        private readonly Dictionary<Unit, int> _column = [];
        // Lo que une la salida de un símbolo con su entrada (la realimentación de un operacional) va debajo de él.
        private readonly Dictionary<Unit, Unit> _feedback = [];
        private readonly List<Slot> _placed = [];
        private Unit? _hub;

        public Run(Circuit.Circuit circuit, Schematic schematic, SchematicNets nets)
        {
            (_circuit, _schematic, _nets, _catalog) = (circuit, schematic, nets, nets.Catalog);
            foreach (var c in circuit.Components)
            {
                var def = _catalog.Get(c.DefinitionId);
                for (var u = 0; u < SymbolShapes.Units(def); u++)
                {
                    var unit = new Unit(c.Reference, u);
                    _units.Add(unit);
                    _defs[unit] = def;
                    _pins[unit] = [.. SymbolShapes.Of(def, u).Pins.Select(p => p.Name)];
                    _adjacent[unit] = [];
                }
            }
            foreach (var net in nets.Nets)
            {
                if (nets.IsGround(net.Id) || nets.PortOf(net.Pins[0]) is not null) continue;
                var members = net.Pins.Select(p => (Unit: UnitOf(p), p.Pin)).ToList();
                _signal[net.Id] = members;
                foreach (var a in members)
                    foreach (var b in members)
                        if (a.Unit != b.Unit && !_adjacent[a.Unit].Contains(b.Unit)) _adjacent[a.Unit].Add(b.Unit);
            }
            foreach (var s in schematic.Symbols.Where(s => _defs.ContainsKey(new Unit(s.Reference, s.Unit)))) _placed.Add(SlotOf(nets, s));
        }

        private Unit UnitOf(PinRef pin)
        {
            var owner = _units.FirstOrDefault(u => u.Reference == pin.Component && _pins[u].Contains(pin.Pin));
            return owner.Reference is null ? new Unit(pin.Component, 0) : owner;
        }

        private bool IsPlaced(Unit u) => _schematic.SymbolOf(u.Reference, u.Index) is not null;

        private IEnumerable<int> SignalNets(Unit u) => _signal.Where(n => n.Value.Any(m => m.Unit == u)).Select(n => n.Key);

        private PinRole RoleOf(Unit u, string pin) => _defs[u].Pins.FirstOrDefault(p => p.Name == pin)?.Role ?? PinRole.Passive;

        public void Place()
        {
            var fresh = _placed.Count == 0;
            _hub = _units.Where(u => _defs[u].Electrical.Model == ElectricalModel.Microcontroller && _adjacent[u].Count > 0).Select(u => (Unit?)u).FirstOrDefault();
            if (_hub is { } pivot) _column[pivot] = 0;
            var blocks = Blocks();
            foreach (var block in blocks) Columns(block);
            var attached = blocks.Where(b => _hub is { } h && b.Any(u => _adjacent[u].Contains(h))).ToList();
            var left = attached.Where(b => b.All(u => _column[u] < 0)).OrderBy(HubOrder).ToList();
            foreach (var block in left) PlaceBlock(block, true);
            if (_hub is { } hub && !IsPlaced(hub)) PlaceHub(hub, left, attached.Count > left.Count);
            var right = attached.Except(left).OrderBy(HubOrder).Concat(blocks.Except(attached)).ToList();
            foreach (var block in attached.Except(left).OrderBy(HubOrder)) PlaceBlock(block, true);
            foreach (var block in blocks.Except(attached)) PlaceBlock(block, false);
            // Los desacoplos se arriman a su pieza antes de repartir y viajan con ella; la fuente y el canal sin usar, no (son la esquina).
            bool Corner(Unit u) => SymbolShapes.KindOf(_defs[u]) == SymbolKind.Source || SymbolShapes.Units(_defs[u]) > 1;
            foreach (var unit in _units.Where(u => !IsPlaced(u) && !Corner(u))) PlaceLoose(unit);
            // Los bloques salieron apilados en una columna; en un esquema nuevo con micro se reparten en filas (lo que le entrega señal a su izquierda, lo demás a su derecha) como en una hoja apaisada.
            // La esquina (fuente, canal sin usar) entra en el reparto como una caja más de la derecha: debajo de todo alargaría la hoja.
            if (fresh && _hub is not null && blocks.Count > 1)
            {
                var corner = _units.Where(u => !IsPlaced(u)).ToList();
                foreach (var unit in corner) PlaceLoose(unit);
                Pack(left, [.. right, .. corner.Select(u => new List<Unit> { u })]);
            }
            foreach (var unit in _units.Where(u => !IsPlaced(u))) PlaceLoose(unit);
        }

        /// <summary>Hueco entre bloques al repartirlos: deja sitio a los tramos cortos y las etiquetas de red que salen de su borde.</summary>
        private const float PackGap = 2.5f;

        private static (Point2 Min, Point2 Max) BoxOf(IEnumerable<Slot> slots) =>
            (new Point2(slots.Min(s => MathF.Min(s.Body.Min.X, s.Label.Min.X)), slots.Min(s => MathF.Min(s.Body.Min.Y, s.Label.Min.Y))),
             new Point2(slots.Max(s => MathF.Max(s.Body.Max.X, s.Label.Max.X)), slots.Max(s => MathF.Max(s.Body.Max.Y, s.Label.Max.Y))));

        private static float W((Point2 Min, Point2 Max) b) => b.Max.X - b.Min.X;
        private static float H((Point2 Min, Point2 Max) b) => b.Max.Y - b.Min.Y;

        /// <summary>Filas de a lo sumo <paramref name="width"/>: cada caja va a la primera fila en la que cabe (en orden), si no estrena otra. Devuelve su esquina y lo que ocupa el conjunto.</summary>
        private static (List<Point2> At, float Width, float Height) Shelves(List<(Point2 Min, Point2 Max)> boxes, float width)
        {
            var rows = new List<(float X, float Height)>();
            var where = new List<(int Row, float X)>();
            foreach (var box in boxes)
            {
                var r = rows.FindIndex(row => row.X + W(box) <= width + 0.01f);
                if (r < 0) (r, rows) = (rows.Count, [.. rows, (0, 0)]);
                where.Add((r, rows[r].X));
                rows[r] = (rows[r].X + W(box) + PackGap, MathF.Max(rows[r].Height, H(box)));
            }
            var top = new List<float>();
            for (var (i, y) = (0, 0f); i < rows.Count; y += rows[i].Height + PackGap, i++) top.Add(y);
            return ([.. where.Select(w => new Point2(w.X, top[w.Row]))], rows.Count == 0 ? 0 : rows.Max(r => r.X) - PackGap, rows.Count == 0 ? 0 : top[^1] + rows[^1].Height);
        }

        /// <summary>Reparte los bloques en filas: los que entregan señal al micro a su izquierda, el micro a la derecha de las filas a su altura y el resto a la derecha de todo. Lo suelto (desacoplos) viaja con el bloque que tiene más cerca. El ancho de fila y el orden son los que dejan la hoja apaisada (√2) más pequeña.</summary>
        private void Pack(List<List<Unit>> left, List<List<Unit>> right)
        {
            var groups = left.Concat(right).Select(b => b.ToList()).ToList();
            var hubGroup = _hub is { } h && IsPlaced(h) ? new List<Unit> { h } : [];
            var all = groups.Append(hubGroup).ToList();
            static Point2 Center(Slot s) => new((s.Body.Min.X + s.Body.Max.X) / 2, (s.Body.Min.Y + s.Body.Max.Y) / 2);
            foreach (var loose in _placed.Where(s => !all.Any(g => g.Contains(new Unit(s.Symbol.Reference, s.Symbol.Unit)))).ToList())
            {
                var near = _placed.Where(s => all.Any(g => g.Contains(new Unit(s.Symbol.Reference, s.Symbol.Unit))))
                    .MinBy(s => MathF.Abs(Center(s).X - Center(loose).X) + MathF.Abs(Center(s).Y - Center(loose).Y));
                if (near is null) continue;
                all.First(g => g.Contains(new Unit(near.Symbol.Reference, near.Symbol.Unit))).Add(new Unit(loose.Symbol.Reference, loose.Symbol.Unit));
            }
            List<Slot> SlotsOf(List<Unit> group) => [.. _placed.Where(s => group.Contains(new Unit(s.Symbol.Reference, s.Symbol.Unit)))];
            var leftSlots = groups.Take(left.Count).Select(SlotsOf).Where(s => s.Count > 0).ToList();
            var rightSlots = groups.Skip(left.Count).Select(SlotsOf).Where(s => s.Count > 0).ToList();
            var hub = SlotsOf(hubGroup);
            var leftBoxes = leftSlots.Select(BoxOf).ToList();
            var hubBox = hub.Count > 0 ? BoxOf(hub) : default;
            static IEnumerable<float> Widths(List<(Point2 Min, Point2 Max)> boxes) =>
                boxes.Count == 0 ? [0] : Enumerable.Range(1, boxes.Count).Select(n => boxes.Take(n).Sum(b => W(b) + PackGap) - PackGap).Where(w => w >= boxes.Max(W));

            // El micro entra por la derecha de las filas a su altura, donde deje la hoja más estrecha; lo que maneja va a la derecha de todo.
            (Point2 Hub, float Width, float Height) Around((List<Point2> At, float Width, float Height) l, float rightWidth, float rightHeight)
            {
                if (hub.Count == 0) return (default, l.Width + (rightWidth > 0 ? PackGap + rightWidth : 0), MathF.Max(l.Height, rightHeight));
                var best = (Hub: default(Point2), Width: float.MaxValue, Height: float.MaxValue);
                foreach (var y in l.At.Select(p => p.Y).Prepend(0).Distinct())
                {
                    var x = Enumerable.Range(0, leftBoxes.Count).Where(i => l.At[i].Y < y + H(hubBox) && l.At[i].Y + H(leftBoxes[i]) > y)
                        .Select(i => l.At[i].X + W(leftBoxes[i]) + PackGap).DefaultIfEmpty(0).Max();
                    var width = MathF.Max(l.Width, x + W(hubBox));
                    var candidate = (new Point2(x, y), rightWidth > 0 ? width + PackGap + rightWidth : width, MathF.Max(MathF.Max(l.Height, y + H(hubBox)), rightHeight));
                    if (Sheet(candidate.Item2, candidate.Item3) < Sheet(best.Width, best.Height)) best = candidate;
                }
                return best;
            }

            // Lo que mide la hoja apaisada (proporción √2, la de un A4) en la que cabe el esquema; a igual hoja, la de menos área ocupada.
            static float Sheet(float width, float height) => width == float.MaxValue ? float.MaxValue : MathF.Max(width / MathF.Sqrt(2), height) + width * height * 1e-4f;

            var origin = new Point2(MathF.Floor(_placed.Min(s => MathF.Min(s.Body.Min.X, s.Label.Min.X))), MathF.Floor(_placed.Min(s => MathF.Min(s.Body.Min.Y, s.Label.Min.Y))));
            // Adónde va cada grupo (sus símbolos, su caja y la esquina a la que llega) con esos órdenes y esos anchos de fila, y lo que mide la hoja.
            (List<(List<Slot> Slots, (Point2 Min, Point2 Max) Box, Point2 To)> Moves, float Width, float Height) Layout(List<List<Slot>> ls, List<List<Slot>> rs, float lw, float rw)
            {
                (leftSlots, leftBoxes) = (ls, [.. ls.Select(BoxOf)]);
                var rb = rs.Select(BoxOf).ToList();
                var (lefts, rights) = (Shelves(leftBoxes, lw), Shelves(rb, rw));
                var around = Around(lefts, rights.Width, rights.Height);
                var moves = ls.Select((g, i) => (g, leftBoxes[i], new Point2(origin.X + lefts.At[i].X, origin.Y + lefts.At[i].Y))).ToList();
                if (hub.Count > 0) moves.Add((hub, hubBox, new Point2(origin.X + around.Hub.X, origin.Y + around.Hub.Y)));
                var x0 = origin.X + around.Width - rights.Width;
                moves.AddRange(rs.Select((g, i) => (g, rb[i], new Point2(x0 + rights.At[i].X, origin.Y + rights.At[i].Y))));
                return (moves, around.Width, around.Height);
            }

            // De todos los anchos de fila, en el orden de los pines del micro o de más alto a más bajo, el que deja la hoja más pequeña.
            var chosen = (Sheet: float.MaxValue, Ls: leftSlots, Left: 0f, Right: 0f);
            foreach (var ls in new[] { leftSlots, [.. leftSlots.OrderByDescending(s => H(BoxOf(s)))] })
                foreach (var lw in Widths([.. ls.Select(BoxOf)]))
                    foreach (var rw in Widths([.. rightSlots.Select(BoxOf)]))
                    {
                        var (_, width, height) = Layout(ls, rightSlots, lw, rw);
                        if (Sheet(width, height) < chosen.Sheet - 0.01f) chosen = (Sheet(width, height), ls, lw, rw);
                    }
            foreach (var (slots, box, to) in Layout(chosen.Ls, rightSlots, chosen.Left, chosen.Right).Moves) Move(slots, box, to);
        }

        /// <summary>Lleva el grupo entero (sus símbolos sin cambiar de sitio entre ellos) a que su caja empiece en <paramref name="to"/>, redondeado hacia fuera a la rejilla.</summary>
        private void Move(List<Slot> slots, (Point2 Min, Point2 Max) box, Point2 to)
        {
            var (dx, dy) = (MathF.Ceiling(to.X - box.Min.X), MathF.Ceiling(to.Y - box.Min.Y));
            if (dx == 0 && dy == 0) return;
            foreach (var slot in slots)
            {
                var moved = slot.Symbol with { Position = new Point2(slot.Symbol.Position.X + dx, slot.Symbol.Position.Y + dy) };
                _placed[_placed.IndexOf(slot)] = SlotOf(_nets, moved);
                _schematic.Place(moved);
            }
        }

        // Los bloques se apilan en el orden de los pines del micro a los que llegan.
        private int HubOrder(List<Unit> block) => _signal.Values.Where(n => n.Any(m => m.Unit == _hub) && n.Any(m => block.Contains(m.Unit)))
            .Select(n => _pins[_hub!.Value].IndexOf(n.First(m => m.Unit == _hub).Pin)).DefaultIfEmpty(int.MaxValue).Min();

        /// <summary>Componentes conexas por redes de señal, sin pasar por el micro; un símbolo sin señales no forma bloque.</summary>
        private List<List<Unit>> Blocks()
        {
            var blocks = new List<List<Unit>>();
            var seen = new HashSet<Unit>();
            foreach (var start in _units.Where(u => u != _hub && _adjacent[u].Count > 0))
            {
                if (!seen.Add(start)) continue;
                var block = new List<Unit> { start };
                for (var i = 0; i < block.Count; i++)
                    foreach (var n in _adjacent[block[i]].Where(n => n != _hub && seen.Add(n))) block.Add(n);
                blocks.Add(block);
            }
            return blocks;
        }

        private bool IsLoad(Unit u)
        {
            var def = _defs[u];
            return SymbolShapes.KindOf(def) == SymbolKind.Led || def.IsTwoPinLoad || def.Electrical.Model is ElectricalModel.Motor or ElectricalModel.Relay or ElectricalModel.Bjt or ElectricalModel.Mosfet;
        }

        private bool Drives(Unit u) => SignalNets(u).Any(n => _signal[n].Any(m => m.Unit == u && RoleOf(u, m.Pin) is PinRole.Output or PinRole.PowerOut));

        /// <summary>Columna de cada símbolo del bloque: 0 la del micro; negativas a su izquierda (lo que le entrega señal), positivas a su derecha.</summary>
        private void Columns(List<Unit> block)
        {
            var entries = _hub is { } hub ? block.Where(u => _adjacent[u].Contains(hub)).ToList() : [];
            var hubPins = _hub is { } h ? _signal.Values.Where(n => n.Any(m => block.Contains(m.Unit))).SelectMany(n => n.Where(m => m.Unit == h)).ToList() : [];
            var feeds = entries.Count > 0 && (hubPins.Any(p => RoleOf(_hub!.Value, p.Pin) == PinRole.Input) || block.Any(Drives) || !block.Any(IsLoad));
            var roots = entries.Count > 0 ? entries : block.Where(u => SymbolShapes.KindOf(_defs[u]) == SymbolKind.Source).DefaultIfEmpty(block[0]).ToList();

            // Aristas «va a la izquierda de»: de las entradas de un símbolo con sentido (operacional, sensor) a él y de él a lo que cuelga de su salida.
            var edges = new HashSet<(Unit From, Unit To)>();
            var feedback = new Dictionary<Unit, Unit>();
            foreach (var u in block)
            {
                HashSet<int> With(PinRole role) => [.. _signal.Where(n => n.Value.Any(m => m.Unit == u && RoleOf(u, m.Pin) == role)).Select(n => n.Key)];
                var outputs = With(PinRole.Output);
                // Con salidas, el resto de sus pines de señal hace de entrada (el CURSOR pasivo de un módulo): lo que lo une con una salida es realimentación y va debajo.
                var inputs = outputs.Count > 0 && u != _hub ? [.. SignalNets(u)] : With(PinRole.Input);
                inputs.ExceptWith(outputs);
                foreach (var v in block.Where(v => v != u))
                {
                    bool On(HashSet<int> set, PinRole same) => set.Any(n => _signal[n].Any(m => m.Unit == v && RoleOf(v, m.Pin) != same));
                    var (before, after) = (On(inputs, PinRole.Input), On(outputs, PinRole.Output));
                    if (before && after) feedback[v] = u;
                    else if (before) edges.Add((v, u));
                    else if (after) edges.Add((u, v));
                }
            }
            // El resto se ordena por distancia a la raíz: hacia la izquierda si el bloque alimenta al micro, hacia la derecha si no.
            // El conector de dos patas no hace de eslabón: cuelga debajo de su red (PlaceHanging) y no empuja columnas.
            var order = roots.All(IsHanging) ? new List<Unit>(roots) : [.. roots.Where(r => !IsHanging(r))];
            var parent = new Dictionary<Unit, Unit>();
            for (var i = 0; i < order.Count; i++)
                foreach (var n in _adjacent[order[i]].Where(n => block.Contains(n) && !order.Contains(n) && !IsHanging(n)))
                {
                    order.Add(n);
                    parent[n] = order[i];
                }
            order.AddRange(block.Where(u => !order.Contains(u)));
            edges.RemoveWhere(e => IsHanging(e.From) || IsHanging(e.To));
            foreach (var (child, p) in parent)
            {
                if (feedback.ContainsKey(child) || feedback.ContainsKey(p) || edges.Contains((child, p)) || edges.Contains((p, child))) continue;
                edges.Add(feeds ? (child, p) : (p, child));
            }
            foreach (var u in block) _column[u] = 0;
            for (var pass = 0; pass <= block.Count; pass++)
            {
                var changed = false;
                foreach (var (from, to) in edges)
                {
                    if (feeds && _column[from] > _column[to] - 1) (_column[from], changed) = (_column[to] - 1, true);
                    else if (!feeds && _column[to] < _column[from] + 1) (_column[to], changed) = (_column[from] + 1, true);
                }
                if (!changed) break;
            }
            foreach (var (unit, around) in feedback) (_column[unit], _feedback[unit]) = (_column[around], around);
            if (entries.Count > 0)
                foreach (var u in block) _column[u] += feeds ? -1 : 1;
            _order[block] = order;
        }

        private readonly Dictionary<List<Unit>, List<Unit>> _order = [];

        /// <summary>Orientación del símbolo antes de colocarlo: de pie con la alimentación arriba y la masa abajo si una de sus dos patas (o los extremos de un potenciómetro) va a un riel; la caja de muchos pines, compacta.</summary>
        private SymbolPlacement Template(Unit u)
        {
            var def = _defs[u];
            var s = new SymbolPlacement(u.Reference, default, Unit: u.Index);
            // La caja compacta enseña solo lo cableado y pone las salidas a la derecha: para la de muchos pines y para la que ya los tiene todos cableados.
            var used = _nets.Used(u.Reference).Count;
            if (SymbolShapes.CanCompact(def) && used > 0 && (def.Pins.Count > CompactPins || used == def.Pins.Count)) return s with { Compact = true };
            var pins = _pins[u];
            (PortKind Kind, string Label)? Port(int i) => _nets.PortOf(new PinRef(u.Reference, pins[i]));
            var ends = SymbolShapes.KindOf(def) == SymbolKind.Potentiometer && pins.Count == 3 ? (First: 0, Last: 2)
                : pins.Count == 2 && SymbolShapes.Of(def).Pins.All(p => p.End.Y == 0 && MathF.Abs(p.End.X) == 1) ? (First: 0, Last: 1) : (First: -1, Last: -1);
            if (ends.First < 0 || (Port(ends.First) is null && Port(ends.Last) is null)) return s;
            var lastOnTop = Port(ends.Last)?.Kind == PortKind.Power || (Port(ends.First)?.Kind == PortKind.Ground && Port(ends.Last)?.Kind != PortKind.Ground);
            return s with { Rotation = 1, Mirrored = lastOnTop };
        }

        private bool IsShunt(Unit u) => IsHanging(u) || (Template(u).Rotation == 1 && SignalNets(u).Count() == 1);

        /// <summary>Conector de dos patas (el sensor que se enchufa en él): se dibuja como una pieza en paralelo, debajo de las redes que une, no en serie con ellas.</summary>
        private bool IsHanging(Unit u) => SymbolShapes.KindOf(_defs[u]) == SymbolKind.Connector && _pins[u].Count == 2;

        /// <summary>El conector de dos patas, con las patas hacia arriba y debajo de lo que une: cada pata bajo el lado de su red (la de la izquierda a la izquierda), así ningún cable da la vuelta a la caja.</summary>
        private void PlaceHanging(Unit u, float top, float left)
        {
            var anchors = Anchors(u).ToList();
            if (anchors.Count == 0)
            {
                PlaceInColumn(u, top, left);
                return;
            }
            var pins = _pins[u];
            float? X(string pin) => anchors.Where(a => a.Pin == pin).Select(a => (float?)a.At.X).Average();
            // Girado 270° y volteado, la pata i queda en x = i; girado 90°, en x = −i.
            var ascending = !(X(pins[0]) is { } x0 && X(pins[1]) is { } x1 && x0 > x1);
            var template = Template(u) with { Rotation = ascending ? 3 : 1, Mirrored = ascending };
            var centre = MathF.Round(anchors.Average(a => a.At.X)) + (ascending ? -0.5f : 0.5f);
            var line = anchors.Max(a => a.At.Y);
            for (var d = 2; d <= 12; d++)
                for (var dx = 0; dx <= 8; dx++)
                    foreach (var x in dx == 0 ? [MathF.Round(centre)] : new[] { MathF.Round(centre) + dx, MathF.Round(centre) - dx })
                        if (Put(template with { Position = new Point2(x, line + d + 1) })) return;
            PlaceInColumn(u, top, left);
        }

        private float Bottom() => _placed.Count == 0 ? 0 : _placed.Max(s => MathF.Max(s.Body.Max.Y, s.Label.Max.Y)) + BandGap;

        private void PlaceBlock(List<Unit> block, bool attached)
        {
            var top = block.Any(IsPlaced) ? float.MinValue : Bottom();
            // Lo que cuelga del micro se alinea con él (columna 0); un bloque suelto, con el borde izquierdo de lo que ya hay.
            var left = attached || _placed.Count == 0 || block.Any(IsPlaced) ? 0 : _placed.Min(s => s.Symbol.Position.X) - block.Min(u => _column[u]) * AutoLayoutSchematic.ColumnSpacing;
            var order = _order[block];
            var first = _placed.Count;
            // Primero el esqueleto (lo que va en serie y los símbolos con sentido); después lo que cuelga de él.
            var pending = order.Where(u => !IsPlaced(u) && !IsShunt(u)).ToList();
            while (pending.Count > 0)
            {
                var next = pending.FirstOrDefault(u => Anchors(u).Any(), pending[0]);
                pending.Remove(next);
                PlaceInColumn(next, top, left);
            }
            foreach (var unit in order.Where(u => !IsPlaced(u))) PlaceShunt(unit, top, left);
            if (top != float.MinValue) Lift(first, top);
        }

        /// <summary>El bloque recién colocado sube lo que le sobre: la primera fila se reserva alta por si algo cuelga hacia arriba, y si nada sube quedaba un hueco fijo sobre él.</summary>
        private void Lift(int first, float top)
        {
            var block = _placed.Skip(first).ToList();
            var earlier = _placed.Take(first).ToList();
            if (block.Count == 0) return;
            for (var by = (int)MathF.Floor(block.Min(s => MathF.Min(s.Body.Min.Y, s.Label.Min.Y)) - top); by > 0; by--)
            {
                var lifted = block.Select(s => SlotOf(_nets, s.Symbol with { Position = new Point2(s.Symbol.Position.X, s.Symbol.Position.Y - by) })).ToList();
                if (!lifted.All(s => IsFree(s, earlier, _schematic))) continue;
                _placed.RemoveRange(first, block.Count);
                foreach (var slot in lifted)
                {
                    _schematic.Place(slot.Symbol);
                    _placed.Add(slot);
                }
                return;
            }
        }

        /// <summary>Pines ya colocados de las redes de señal del símbolo: (su pin, el pin vecino, dónde está y hacia dónde sale); antes los de piezas en serie.</summary>
        private IEnumerable<(string Pin, Unit Neighbor, Point2 At, Point2 Out)> Anchors(Unit u)
        {
            var found = new List<(string Pin, Unit Neighbor, Point2 At, Point2 Out, int Rank)>();
            foreach (var net in SignalNets(u))
            {
                var mine = _signal[net].First(m => m.Unit == u).Pin;
                foreach (var (unit, pin) in _signal[net].Where(m => m.Unit != u && IsPlaced(m.Unit)))
                {
                    var (at, direction) = _nets.Pin(new PinRef(unit.Reference, pin), _schematic);
                    var symbol = _schematic.SymbolOf(unit.Reference, unit.Index)!;
                    found.Add((mine, unit, at, direction, _pins[unit].Count == 2 ? symbol.Rotation % 2 == 0 ? 0 : 2 : 1));
                }
            }
            return found.OrderBy(f => f.Rank).Select(f => (f.Pin, f.Neighbor, f.At, f.Out));
        }

        private Point2 Offset(SymbolPlacement template, Unit u, string pin)
        {
            var shape = _nets.Shape(template);
            // Un pin que el símbolo no enseña (L, N y PE de la fuente) cae en su extremo derecho, como en SchematicNets.Pin.
            return template.Turn(shape.Pins.FirstOrDefault(p => p.Name == pin)?.End ?? new Point2(1, 0));
        }

        private bool Put(SymbolPlacement symbol, float top = float.MinValue)
        {
            var slot = SlotOf(_nets, symbol);
            if (MathF.Min(slot.Body.Min.Y, slot.Label.Min.Y) < top || !IsFree(slot, _placed, _schematic)) return false;
            _schematic.Place(symbol);
            _placed.Add(slot);
            return true;
        }

        /// <summary>Símbolo del esqueleto: en su columna respecto al vecino ya colocado y a la altura de su pin; si no cabe, lo más cerca por arriba o por abajo.</summary>
        private void PlaceInColumn(Unit u, float top, float left)
        {
            var template = Template(u);
            var anchors = Anchors(u).ToList();
            if (anchors.Count == 0)
            {
                var x = left + _column[u] * AutoLayoutSchematic.ColumnSpacing;
                // Hueco por encima para lo que sube desde la línea del símbolo (alimentaciones, piezas de pie).
                var start = top == float.MinValue ? 0 : MathF.Ceiling(top) + 4;
                for (var y = start; ; y++)
                    if (Put(template with { Position = new Point2(x, y) }, top)) return;
            }
            var (pin, neighbor, at, _) = anchors[0];
            var below = _feedback.TryGetValue(u, out var around) && IsPlaced(around);
            if (below) neighbor = around;
            var pins = _pins[u];
            if (pins.Count == 2 && template.Rotation == 0)
            {
                // La pata que mira al vecino queda de su lado; con vecinos a los dos lados, cada pata hacia el suyo.
                float? X(int i) => anchors.Where(a => a.Pin == pins[i]).Select(a => (float?)a.At.X).FirstOrDefault();
                var (x0, x1) = (X(0), X(1));
                var flip = x0 is { } a0 && x1 is { } a1 ? a0 > a1 : _column[u] != _column[neighbor] && (_column[u] > _column[neighbor]) == (pin == pins[1]);
                template = template with { Mirrored = flip };
            }
            var offset = Offset(template, u, pin);
            var dx = (_column[u] - _column[neighbor]) * AutoLayoutSchematic.ColumnSpacing;
            var origin = _schematic.SymbolOf(neighbor.Reference, neighbor.Index)!.Position;
            var column = origin.X + dx;
            // En la misma columna (la realimentación de un operacional) va debajo del vecino.
            var row = dx == 0 ? MathF.Max(origin.Y, at.Y) + 3 : at.Y - offset.Y;
            for (var d = 0; ; d++)
                foreach (var y in d == 0 || below ? [row + d] : new[] { row + d, row - d })
                    if (Put(template with { Position = new Point2(column, y) })) return;
        }

        /// <summary>Pieza de pie colgada de la línea del pin vecino: la de masa por debajo, la de alimentación por encima (o por debajo, con la flecha hacia abajo, si arriba no cabe), a un paso, dos, tres… del pin.</summary>
        private void PlaceShunt(Unit u, float top, float left)
        {
            if (IsHanging(u))
            {
                PlaceHanging(u, top, left);
                return;
            }
            var template = Template(u);
            var anchors = Anchors(u).ToList();
            if (anchors.Count == 0)
            {
                PlaceInColumn(u, top, left);
                return;
            }
            var net = SignalNets(u).First();
            var pin = _signal[net].First(m => m.Unit == u).Pin;
            var pins = _pins[u];
            var power = pins.Where(p => p != pin).Any(p => _nets.PortOf(new PinRef(u.Reference, p))?.Kind == PortKind.Power) && pins.Count == 2;
            foreach (var (_, _, at, direction) in anchors)
            {
                var variants = new List<SymbolPlacement> { template };
                if (power) variants.Add(template with { Mirrored = !template.Mirrored });
                // El cursor del potenciómetro mira al pin del que cuelga.
                if (pins.Count == 3 && direction.X > 0) variants[0] = template with { Rotation = 3, Mirrored = !template.Mirrored };
                // La etiqueta, del lado contrario al símbolo del que cuelga; si no cabe, del otro.
                variants = [.. variants.SelectMany(v => direction.X < 0 ? new[] { LabelOnLeft(v), v } : [v, LabelOnLeft(v)])];
                for (var k = 0; k <= 12; k++)
                    foreach (var variant in variants)
                    {
                        var offset = Offset(variant, u, pin);
                        if (Put(variant with { Position = new Point2(at.X + direction.X * k - offset.X, at.Y + direction.Y * k - offset.Y) })) return;
                    }
            }
            Put(template with { Position = Spiral(new Point2(anchors[0].At.X, anchors[0].At.Y + 2), p => IsFree(SlotOf(_nets, template with { Position = p }), _placed, _schematic)) });
        }

        // El ancla pasa de 0,35 a la derecha del cuerpo a 0,35 a su izquierda; ahí el texto se alinea a la derecha (SymbolShape.Align).
        private SymbolPlacement LabelOnLeft(SymbolPlacement s)
        {
            var (min, max) = _nets.Shape(s).Bounds(s);
            return s with { LabelOffset = new Point2(min.X - max.X - 0.7f, 0) };
        }

        /// <summary>El micro, a la derecha de lo que le entrega señal y centrado en altura con ello; si solo maneja cargas, con los pines a la derecha.</summary>
        private void PlaceHub(Unit hub, List<List<Unit>> feeding, bool drives)
        {
            var template = Template(hub);
            var slots = _placed.Where(s => feeding.Any(b => b.Contains(new Unit(s.Symbol.Reference, s.Symbol.Unit)))).ToList();
            if (slots.Count == 0)
            {
                if (drives) template = template with { Mirrored = true };
                var y0 = Bottom();
                for (var y = _placed.Count == 0 ? 0 : MathF.Ceiling(y0) + 1; ; y++)
                    if (Put(template with { Position = new Point2(0, y) })) return;
            }
            var x = MathF.Ceiling(slots.Max(s => MathF.Max(s.Body.Max.X, s.Label.Max.X))) + 6;
            var rows = _nets.Shape(template).Pins.Max(p => p.End.Y);
            var middle = MathF.Round((slots.Min(s => s.Body.Min.Y) + slots.Max(s => s.Body.Max.Y)) / 2 - rows / 2);
            for (var d = 0; ; d++)
                foreach (var y in d == 0 ? [middle] : new[] { middle + d, middle - d })
                    if (Put(template with { Position = new Point2(x, y) })) return;
        }

        /// <summary>Símbolo sin señales (condensador de desacoplo, canal sin usar, fuente que alimenta por símbolos): junto a la pieza con la que comparte alimentación; si no, abajo a la izquierda.</summary>
        private void PlaceLoose(Unit u)
        {
            var template = Template(u);
            var rails = _pins[u].Select(p => new PinRef(u.Reference, p)).Where(p => _nets.PortOf(p)?.Kind == PortKind.Power).Select(_nets.NetOf).ToHashSet();
            // Una fuente no se arrima a nadie: va a la esquina, fuera del camino de los cables. Tampoco el canal sin usar de un operacional doble: junto a su hermano o a otra pieza parecería una etapa más.
            if (SymbolShapes.KindOf(_defs[u]) == SymbolKind.Source || SymbolShapes.Units(_defs[u]) > 1) rails.Clear();
            var partner = _placed.Where(s => s.Pins.Any(p => rails.Contains(p.Net)))
                .OrderBy(s => _defs[new Unit(s.Symbol.Reference, s.Symbol.Unit)].Electrical.Model == ElectricalModel.Microcontroller || s.Pins.Count <= 2 ? 1 : 0).FirstOrDefault();
            var from = partner is not null ? new Point2(partner.Symbol.Position.X + 3, partner.Symbol.Position.Y - 3)
                : new Point2(_placed.Count == 0 ? 0 : _placed.Min(s => s.Symbol.Position.X), _placed.Count == 0 ? 0 : MathF.Ceiling(Bottom()) + 1);
            Put(template with { Position = Spiral(new Point2(MathF.Round(from.X), MathF.Round(from.Y)), p => IsFree(SlotOf(_nets, template with { Position = p }), _placed, _schematic)) });
        }
    }
}
