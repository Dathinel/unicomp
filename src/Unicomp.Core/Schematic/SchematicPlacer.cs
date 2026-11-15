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
        if (!boxesA.Any(x => boxesB.Any(y => Overlap(Grow(x, AutoLayoutSchematic.LabelMargin), y)))) return false;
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
            _hub = _units.Where(u => _defs[u].Electrical.Model == ElectricalModel.Microcontroller && _adjacent[u].Count > 0).Select(u => (Unit?)u).FirstOrDefault();
            if (_hub is { } pivot) _column[pivot] = 0;
            var blocks = Blocks();
            foreach (var block in blocks) Columns(block);
            var attached = blocks.Where(b => _hub is { } h && b.Any(u => _adjacent[u].Contains(h))).ToList();
            var left = attached.Where(b => b.All(u => _column[u] < 0)).OrderBy(HubOrder).ToList();
            foreach (var block in left) PlaceBlock(block, true);
            if (_hub is { } hub && !IsPlaced(hub)) PlaceHub(hub, left, attached.Count > left.Count);
            foreach (var block in attached.Except(left).OrderBy(HubOrder)) PlaceBlock(block, true);
            foreach (var block in blocks.Except(attached)) PlaceBlock(block, false);
            foreach (var unit in _units.Where(u => !IsPlaced(u))) PlaceLoose(unit);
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
                var inputs = With(PinRole.Input);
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
            var order = new List<Unit>(roots);
            var parent = new Dictionary<Unit, Unit>();
            for (var i = 0; i < order.Count; i++)
                foreach (var n in _adjacent[order[i]].Where(n => block.Contains(n) && !order.Contains(n)))
                {
                    order.Add(n);
                    parent[n] = order[i];
                }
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

        private bool IsShunt(Unit u) => Template(u).Rotation == 1 && SignalNets(u).Count() == 1;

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
