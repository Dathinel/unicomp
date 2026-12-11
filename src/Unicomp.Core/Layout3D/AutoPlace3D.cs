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

namespace Unicomp.Core.Layout3D;

/// <summary>Coloca lo que no tiene posición en la protoboard sin pisar nada (en espiral desde el centro) y tiende cables rectos para los cables lógicos sin ruta. Idempotente (B10): una Placement por componente y un cable 3D por conexión del esquema; lo que no cabe en ninguna placa (o no tiene huella) queda suelto en la mesa, en un sitio libre junto a las placas.</summary>
public static class AutoPlace3D
{
    /// <summary>Lo que queda libre entre una pieza suelta y sus vecinas al repartirlas por la mesa.</summary>
    private const float TableGap = 0.005f;
    private const float TableStep = 0.01f;
    /// <summary>Hasta dónde se buscan sitios alrededor de las placas.</summary>
    private const float TableReach = 0.3f;
    /// <summary>Lo que queda entre el asiento de la pieza y la superficie al clavarla (regla provisional: diseno.md §6, pregunta 4).</summary>
    public const float BodyClearance = 0.002f;
    /// <summary>Medio paso es lo que se dobla una pata, con holgura para el redondeo: en la 400 los rieles van corridos medio paso de sus columnas y la pata de tira a riel queda justo ahí. Entre dos huecos a la misma distancia decide <see cref="Breadboard.NearestHole"/>, siempre igual.</summary>
    public const float HoleTolerance = Breadboard.Pitch / 2 + 0.00002f;

    public static void Fill(Circuit.Circuit circuit, Layout3D layout, ComponentCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(circuit);
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(catalog);
        // Una Placement por componente (la última) y ninguna de un componente que ya no existe.
        for (var i = layout.Placements.Count - 1; i >= 0; i--)
        {
            var r = layout.Placements[i].Reference;
            if (circuit.Components.All(c => c.Reference != r) || layout.Placements.FindLastIndex(p => p.Reference == r) != i) layout.Placements.RemoveAt(i);
        }
        var board = layout.NewBoard();
        foreach (var c in circuit.Components)
        {
            if (layout.PlacementOf(c.Reference) is not null) continue;
            var def = catalog.Get(c.DefinitionId);
            // Lo que no cabe clavado (un micro más ancho que la placa, una placa llena) va a la mesa: sus cables saldrán de sus pines.
            var placed = board is not null && def.Footprint is not null ? FindFree(board, def, c.Reference, circuit, layout, catalog) : null;
            layout.Place(placed ?? FreeStanding(def, c.Reference, circuit, layout, catalog));
        }

        var builder = Nets(circuit, layout, catalog);
        foreach (var w in circuit.Wires)
        {
            if (layout.Wires.Any(l => l.CircuitWireId == w.Id) || builder.Connected(w.A, w.B)) continue;
            var a = FreeTerminal(w.A, circuit, layout, catalog, board);
            var b = FreeTerminal(w.B, circuit, layout, catalog, board);
            layout.AddWire(a, b, w.Color, w.Id);
            builder.Wire(a, b);
        }
    }

    /// <summary>Primer sitio donde cabe la pieza, probando placa a placa (la primera antes) los huecos de anclaje en espiral desde el centro de cada una y los cuatro giros en cada uno: cada pata en un hueco de las tiras (nunca en un riel) de una tira distinta y sin otra pata ni cable, y su caja (Bounds) sin cruzar la de otra pieza. Null si de verdad no cabe.</summary>
    public static Placement? FindFree(BoardSet board, ComponentDefinition definition, string reference, Circuit.Circuit circuit, Layout3D layout, ComponentCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(board);
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(circuit);
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(catalog);
        var blocked = OccupiedHoles(circuit, layout, catalog).Where(board.IsValid).Select(board.NetOf).ToHashSet();
        var bodies = Bodies(circuit, layout, catalog);
        var anchors = board.Boards.SelectMany(b => Breadboard.TerminalRows.SelectMany(r => Enumerable.Range(1, b.Columns).Select(c => b.At(r, c))).OrderBy(h => b.LocalPosition(h).Length));
        foreach (var anchor in anchors)
            for (var rotation = 0; rotation < 360; rotation += 90)
            {
                var candidate = PlacementAt(board, definition, reference, anchor, rotation);
                var holes = PinHoles(board, candidate, definition, circuit.Component(reference).LegSpan).Select(x => x.Hole).ToList();
                if (!holes.All(h => Breadboard.TerminalRows.Contains(h.Row) && board.IsValid(h) && !blocked.Contains(board.NetOf(h)))) continue;
                // Girada, una pieza puede dejar dos patas en la misma tira (resistencia vertical en f30 y j30): sería un cortocircuito.
                if (holes.Select(board.NetOf).Distinct().Count() != holes.Count) continue;
                if (definition.Package == Package.Dip && !CrossesChannel(holes)) continue;
                if (BoxOf(definition, candidate) is { } box && bodies.Any(box.Intersects)) continue;
                return candidate;
            }
        return null;
    }

    /// <summary>Suelta en la mesa, en el sitio libre más cercano a las placas: su caja (sizeMm del catálogo, girada) no pisa ninguna placa ni otra pieza y deja <see cref="TableGap"/> con ellas. Prefiere la izquierda y el fondo, que es donde se deja lo que va fuera. También al colocar con el ratón una pieza sin huella sobre una placa.</summary>
    public static Placement FreeStanding(ComponentDefinition definition, string reference, Circuit.Circuit circuit, Layout3D layout, ComponentCatalog catalog, float rotationDegrees = 0)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(circuit);
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(catalog);
        var floors = layout.Placements.Where(p => p.Reference != reference)
            .Select(p => FloorOf(catalog.Get(circuit.Component(p.Reference).DefinitionId), p)).OfType<FloorRect>().ToList();
        var boards = layout.NewBoard()?.Boards.Select(b => b.Bounds).ToList() ?? [];
        floors.AddRange(layout.Boards.Select(BoardSet.Floor));
        float minX = boards.Count == 0 ? 0 : boards.Min(b => b.Min.X), maxX = boards.Count == 0 ? 0 : boards.Max(b => b.Max.X);
        float minZ = boards.Count == 0 ? 0 : boards.Min(b => b.Min.Z), maxZ = boards.Count == 0 ? 0 : boards.Max(b => b.Max.Z);
        var size = BoxOf(definition, OnTable(definition, reference, 0, 0, rotationDegrees)) is { } own ? own.Max - own.Min : new Vector3(0.01f, 0.01f, 0.01f);
        float halfX = size.X / 2 + TableGap;
        var footprint = FloorOf(definition, OnTable(definition, reference, 0, 0, rotationDegrees)) ?? new FloorRect(0, 0, 0.005f, 0.005f, rotationDegrees);
        bool Free(float x, float z) => !floors.Any((footprint with { X = x, Z = z, HalfX = footprint.HalfX + TableGap, HalfZ = footprint.HalfZ + TableGap }).Overlaps);

        var spots = new List<(float Score, float X, float Z)>();
        for (float x = minX - TableReach; x <= maxX + TableReach; x += TableStep)
            for (float z = minZ - TableReach; z <= maxZ + TableReach; z += TableStep)
            {
                float dx = MathF.Max(0, MathF.Max(minX - x, x - maxX)), dz = MathF.Max(0, MathF.Max(minZ - z, z - maxZ));
                spots.Add((MathF.Sqrt(dx * dx + dz * dz) + (x > maxX ? 0.03f : 0) + (z > maxZ ? 0.03f : 0), x, z));
            }
        foreach (var (_, x, z) in spots.OrderBy(s => s.Score))
            if (Free(x, z)) return OnTable(definition, reference, x, z, rotationDegrees);
        // Mesa llena hasta donde se busca: en fila hacia la izquierda, más allá de todo.
        for (float x = minX - TableReach - halfX; ; x -= 2 * halfX)
            if (Free(x, 0)) return OnTable(definition, reference, x, 0, rotationDegrees);
    }

    /// <summary>Suelta en la mesa (sin clavar): la caja de la pieza centrada en (x, z), con ese giro (cualquiera) y apoyada por su punto más bajo en la mesa, que es donde apoyan las placas: y = 0 es su superficie y la mesa queda <see cref="Breadboard.SurfaceHeight"/> más abajo.</summary>
    public static Placement OnTable(ComponentDefinition definition, string reference, float x, float z, float rotationDegrees)
    {
        ArgumentNullException.ThrowIfNull(definition);
        var origin = new Placement(reference, new Vector3(0, -Breadboard.SurfaceHeight - (definition.Bounds?.Min.Y ?? 0), 0), ((rotationDegrees % 360) + 360) % 360);
        var center = CenterOf(definition, origin);
        return origin with { Position = new Vector3(x - center.X, origin.Position.Y, z - center.Z) };
    }

    /// <summary>Centro de la caja de la pieza colocada; su origen si el catálogo no trae medidas.</summary>
    public static Vector3 CenterOf(ComponentDefinition definition, Placement placement) =>
        BoxOf(definition, placement) is { } box ? (box.Min + box.Max) * 0.5f : placement?.Position ?? Vector3.Zero;

    /// <summary>Caja de la pieza colocada (sus Bounds giradas y desplazadas), o null si el catálogo no trae medidas.</summary>
    public static Aabb? BoxOf(ComponentDefinition definition, Placement placement)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(placement);
        return definition.Bounds?.Placed(placement.Position.ToNumerics(), placement.RotationDegrees);
    }

    /// <summary>Lo que la pieza colocada ocupa en la mesa (su caja girada, no la envolvente), o null si el catálogo no trae medidas.</summary>
    public static FloorRect? FloorOf(ComponentDefinition definition, Placement placement)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(placement);
        return definition.Bounds?.Floor(placement.Position.ToNumerics(), placement.RotationDegrees);
    }

    private static List<Aabb> Bodies(Circuit.Circuit circuit, Layout3D layout, ComponentCatalog catalog) =>
        layout.Placements.Select(p => BoxOf(catalog.Get(circuit.Component(p.Reference).DefinitionId), p)).OfType<Aabb>().ToList();

    /// <summary>Redes físicas actuales: pines clavados por su huella más los cables.</summary>
    public static NetBuilder Nets(Circuit.Circuit circuit, Layout3D layout, ComponentCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(circuit);
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(catalog);
        var board = layout.NewBoard();
        var builder = new NetBuilder(board, new PinIdentity(circuit, catalog));
        foreach (var p in layout.Placements)
            foreach (var (pin, hole) in PinHoles(board, p, circuit, catalog))
                if (board!.IsValid(hole)) builder.Plug(new PinRef(p.Reference, pin), hole);
        foreach (var w in layout.Wires)
            if ((w.A.Hole is not { } a || board!.IsValid(a)) && (w.B.Hole is not { } b || board!.IsValid(b))) builder.Wire(w.A, w.B);
        return builder;
    }

    /// <summary>Huecos con una pata o un extremo de cable, sin contar los del componente <paramref name="except"/>.</summary>
    public static HashSet<Hole> OccupiedHoles(Circuit.Circuit circuit, Layout3D layout, ComponentCatalog catalog, string? except = null)
    {
        ArgumentNullException.ThrowIfNull(circuit);
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(catalog);
        var board = layout.NewBoard();
        return layout.Placements.Where(p => p.Reference != except)
            .SelectMany(p => PinHoles(board, p, circuit, catalog).Select(x => x.Hole))
            .Concat(layout.Wires.SelectMany(w => new[] { w.A.Hole, w.B.Hole }).OfType<Hole>())
            .ToHashSet();
    }

    /// <summary>Hueco donde cae cada pin de la huella: columna de la huella (las patas se abren a un paso) y z del modelo (las filas no son equidistantes: el canal mide 3 pasos), girados desde el ancla; el que no cae a medio paso de ningún hueco queda en «?» (inválido). Con <paramref name="legSpan"/> (B9) la pata que no es de anclaje de una huella de <see cref="CanSpan"/> cae a esa cantidad de huecos.</summary>
    public static IEnumerable<(string Pin, Hole Hole)> PinHoles(BoardSet? board, Placement placement, ComponentDefinition definition, int? legSpan = null)
    {
        ArgumentNullException.ThrowIfNull(placement);
        ArgumentNullException.ThrowIfNull(definition);
        if (board is null || placement.Anchor is not { } anchor || definition.Footprint is not { } fp) yield break;
        // Ancla fuera de placa (montaje escrito a mano): las patas quedan en «?» y avisa PIN_A_MEDIAS, no un fallo.
        if (!board.IsValid(anchor))
        {
            foreach (var p in fp.Pins) yield return (p.Pin, new Hole("?", 0));
            yield break;
        }
        var origin = board.Position(anchor);
        var anchorZ = definition.Pin(AnchorPin(fp).Pin).Position.Z;
        bool spanned = legSpan is not null && CanSpan(fp);
        foreach (var p in fp.Pins)
        {
            int columns = spanned && p.ColumnOffset != 0 ? Math.Sign(p.ColumnOffset) * legSpan!.Value : p.ColumnOffset;
            var offset = new Vector3(columns * Breadboard.Pitch, 0, definition.Pin(p.Pin).Position.Z - anchorZ).RotateY(placement.RotationDegrees);
            var (hole, distance) = board.NearestHole(origin + offset);
            yield return (p.Pin, distance <= HoleTolerance ? hole : new Hole("?", 0));
        }
    }

    /// <summary>Los huecos de una pieza colocada con la separación de patas de su instancia.</summary>
    public static IEnumerable<(string Pin, Hole Hole)> PinHoles(BoardSet? board, Placement placement, Circuit.Circuit circuit, ComponentCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(placement);
        ArgumentNullException.ThrowIfNull(circuit);
        ArgumentNullException.ThrowIfNull(catalog);
        var c = circuit.Component(placement.Reference);
        // Un modelo que el catálogo no tiene (montaje escrito a mano) deja la pieza sin huecos, no un fallo.
        return catalog.Find(c.DefinitionId) is { } def ? PinHoles(board, placement, def, c.LegSpan) : [];
    }

    /// <summary>Huella cuya separación de patas se puede editar (B9): dos patas en la misma fila, una de ellas la de anclaje (axiales y radiales).</summary>
    public static bool CanSpan(Footprint? footprint) =>
        footprint is { Pins: [{ RowOffset: 0 } a, { RowOffset: 0 } b] } && a.ColumnOffset != b.ColumnOffset && (a.ColumnOffset == 0 || b.ColumnOffset == 0);

    /// <summary>Separación vigente en huecos: la de la instancia o, sin ella, la de la huella; null si la pieza no la admite.</summary>
    public static int? LegSpanOf(ComponentDefinition definition, int? legSpan)
    {
        ArgumentNullException.ThrowIfNull(definition);
        return CanSpan(definition.Footprint) ? legSpan ?? definition.Footprint!.Pins.Max(p => Math.Abs(p.ColumnOffset)) : null;
    }

    /// <summary>Separación que deja la otra pata en <paramref name="other"/> con el ancla en <paramref name="anchor"/>: los dos huecos en la misma fila o columna según el giro, a un número entero de pasos y hacia el lado al que abre la huella; null si no.</summary>
    public static int? LegSpanBetween(BoardSet board, ComponentDefinition definition, Hole anchor, Hole other, float rotationDegrees)
    {
        ArgumentNullException.ThrowIfNull(board);
        ArgumentNullException.ThrowIfNull(definition);
        if (!CanSpan(definition.Footprint)) return null;
        int sign = Math.Sign(definition.Footprint!.Pins.Sum(p => p.ColumnOffset));
        var local = (board.Position(other) - board.Position(anchor)).RotateY(-rotationDegrees);
        float steps = local.X / (Breadboard.Pitch * sign);
        int span = (int)MathF.Round(steps);
        return span >= 1 && MathF.Abs(local.Z) <= HoleTolerance && MathF.Abs(steps - span) * Breadboard.Pitch <= HoleTolerance ? span : null;
    }

    /// <summary>Huecos a los dos lados del canal: lo que necesita un DIP para no cortocircuitar sus pines enfrentados.</summary>
    public static bool CrossesChannel(IEnumerable<Hole> holes)
    {
        ArgumentNullException.ThrowIfNull(holes);
        return holes.Select(h => Array.IndexOf(Breadboard.TerminalRows, h.Row)).Where(i => i >= 0).Select(i => i < 5).Distinct().Count() == 2;
    }

    private static FootprintPin AnchorPin(Footprint fp) => fp.Pins.FirstOrDefault(p => p is { ColumnOffset: 0, RowOffset: 0 }) ?? fp.Pins[0];

    /// <summary>Dónde queda el origen del componente con su pin de anclaje (el de huella 0,0) sobre el hueco. Pata hacia abajo: entra hasta dejar el asiento a <see cref="BodyClearance"/> de la superficie, nunca más de su largo. Sin huella o con el header de lado (módulos): apoyado por la base de su caja.</summary>
    public static Placement PlacementAt(BoardSet board, ComponentDefinition definition, string reference, Hole anchor, float rotationDegrees)
    {
        ArgumentNullException.ThrowIfNull(board);
        ArgumentNullException.ThrowIfNull(definition);
        var hole = board.Position(anchor);
        var pin = definition.Footprint is { } fp ? definition.Pin(AnchorPin(fp).Pin) : null;
        var over = pin is null ? Vector3.Zero : pin.Position.RotateY(rotationDegrees);
        float y;
        if (pin is { Direction.Y: < -0.5f })
        {
            float leg = MathF.Max(0, definition.SeatY - pin.Position.Y);
            y = -pin.Position.Y - Math.Clamp(leg - BodyClearance, 0, leg);
        }
        else
        {
            y = -(definition.Bounds?.Min.Y ?? 0);
        }
        return new Placement(reference, hole + new Vector3(-over.X, y, -over.Z), rotationDegrees, anchor);
    }

    /// <summary>Posición y dirección de salida de un pin en el mundo.</summary>
    public static (Vector3 Position, Vector3 Direction) PinPosition(Placement placement, PinDefinition pin)
    {
        ArgumentNullException.ThrowIfNull(placement);
        ArgumentNullException.ThrowIfNull(pin);
        return (placement.Position + pin.Position.RotateY(placement.RotationDegrees), pin.Direction.RotateY(placement.RotationDegrees));
    }

    /// <summary>Como <see cref="PinPosition(Placement, PinDefinition)"/> pero, con separación propia (B9), en el hueco al que se dobló la pata, a la misma profundidad de punta.</summary>
    public static (Vector3 Position, Vector3 Direction) PinPosition(BoardSet? board, Placement placement, ComponentDefinition definition, int? legSpan, string pin)
    {
        ArgumentNullException.ThrowIfNull(definition);
        var (position, direction) = PinPosition(placement, definition.Pin(pin));
        if (legSpan is null || board is null) return (position, direction);
        var hole = PinHoles(board, placement, definition, legSpan).FirstOrDefault(x => definition.Pin(x.Pin).Matches(pin)).Hole;
        if (!board.IsValid(hole)) return (position, direction);
        var h = board.Position(hole);
        return (new Vector3(h.X, position.Y, h.Z), direction);
    }

    private static bool SameSide(string a, string b) =>
        (Array.IndexOf(Breadboard.TerminalRows, a) < 5) == (Array.IndexOf(Breadboard.TerminalRows, b) < 5);

    /// <summary>Grosor habitual de la placa de un módulo: sus pines machos asoman por encima a esa altura de la base del cuerpo.</summary>
    public const float ModuleBoardThickness = 0.0016f;

    /// <summary>Extremo de arriba de un pin que baja de una pieza suelta: donde asoma sobre la placa del módulo (pin macho) o donde la pata sale del cuerpo. La punta queda debajo, apoyada en la mesa y tapada por la pieza.</summary>
    public static Vector3 LoosePinTop(Placement placement, ComponentDefinition definition, PinDefinition pin)
    {
        ArgumentNullException.ThrowIfNull(placement);
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(pin);
        float top = MathF.Max(pin.Position.Y, pin.Kind == PinKind.Male ? ModuleBoardThickness : definition.SeatY);
        return placement.Position + new Vector3(pin.Position.X, top, pin.Position.Z).RotateY(placement.RotationDegrees);
    }

    /// <summary>Extremo accesible del cable: en la superficie si el pin está clavado; por arriba si baja de una pieza suelta (<see cref="LoosePinTop"/>); en su punta si está al aire.</summary>
    public static (Vector3 Position, Vector3 Direction) PinConnection(BoardSet? board, Placement placement, ComponentDefinition definition, int? legSpan, string pin)
    {
        ArgumentNullException.ThrowIfNull(placement);
        ArgumentNullException.ThrowIfNull(definition);
        var at = PinPosition(board, placement, definition, legSpan, pin);
        if (at.Direction.Y >= -0.5f) return at;
        if (placement.Anchor is null) return (LoosePinTop(placement, definition, definition.Pin(pin)), Vector3.Up);
        if (board is null) return at;
        var hole = PinHoles(board, placement, definition, legSpan).FirstOrDefault(x => definition.Pin(x.Pin).Matches(pin)).Hole;
        return board.IsValid(hole) ? (board.Position(hole), Vector3.Up) : at;
    }

    /// <summary>Hueco libre de la tira del pin si está clavado (su columna, o el más cercano de su tramo de riel) y ninguna pieza lo tapa; si no, el pin mismo (header hembra, borne de fuente, pata bajo un módulo).</summary>
    public static Terminal FreeTerminal(PinRef pin, Circuit.Circuit circuit, Layout3D layout, ComponentCatalog catalog, BoardSet? board)
    {
        ArgumentNullException.ThrowIfNull(circuit);
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(catalog);
        var placement = layout.PlacementOf(pin.Component);
        if (placement is null || board is null) return Terminal.Of(pin);
        string name = new PinIdentity(circuit, catalog).Of(pin).Pin;
        var pinHole = PinHoles(board, placement, circuit, catalog).FirstOrDefault(x => x.Pin == name).Hole;
        if (pinHole == default || !board.IsValid(pinHole)) return Terminal.Of(pin);
        var taken = OccupiedHoles(circuit, layout, catalog);
        var strip = Breadboard.TerminalRows.Contains(pinHole.Row)
            ? Breadboard.TerminalRows.Where(r => SameSide(r, pinHole.Row)).Select(r => pinHole with { Row = r })
            : Enumerable.Range(1, board.Boards[pinHole.Board].RailHoles).OrderBy(c => Math.Abs(c - pinHole.Column)).Select(c => pinHole with { Column = c }).Where(h => board.NetOf(h) == board.NetOf(pinHole));
        // Bajo el cuerpo de una pieza (las tiras que tapa un ESP32, un módulo apoyado) no entra un cable: atravesaría la pieza.
        var bodies = Bodies(circuit, layout, catalog);
        foreach (var h in strip)
        {
            var at = board.Position(h);
            if (!taken.Contains(h) && !bodies.Any(b => at.X > b.Min.X && at.X < b.Max.X && at.Z > b.Min.Z && at.Z < b.Max.Z)) return Terminal.Of(h);
        }
        return Terminal.Of(pin);
    }

    /// <summary>Ruta de un cable físico con las posiciones actuales; null si falta algún extremo.</summary>
    public static WireRoute? Route(LayoutWire wire, Circuit.Circuit circuit, Layout3D layout, ComponentCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(wire);
        ArgumentNullException.ThrowIfNull(layout);
        var board = layout.NewBoard();
        var a = Position(wire.A, circuit, layout, catalog, board);
        var b = Position(wire.B, circuit, layout, catalog, board);
        if (a is null || b is null) return null;
        // D3: vértices arrastrados por el usuario — los extremos siempre se resuelven de los terminales en vivo;
        // el Arco conserva su bezier solo con exactamente sus 2 puntos de control interiores.
        if (wire.Points is { Count: > 0 } free)
        {
            var points = new List<Vector3>(free.Count + 2) { a.Value.Pos };
            points.AddRange(free);
            points.Add(b.Value.Pos);
            var shape = wire.Shape == WireShape.Arc ? (free.Count == 2 ? WireShape.Arc : WireShape.Straight) : wire.Shape;
            return new WireRoute(shape, points);
        }
        if (wire.Shape == WireShape.Arc && HarnessOf(wire, circuit, layout, catalog, board) is { } harness)
        {
            bool fromA = FromA(wire, circuit, layout, catalog);
            var route = WireRoute.Harness(fromA ? a.Value.Pos : b.Value.Pos, fromA ? b.Value.Pos : a.Value.Pos, harness.AlongX, harness.Lane, Bodies(circuit, layout, catalog));
            return fromA ? route : route with { Points = [.. route.Points.Reverse()] };
        }
        return WireRoute.Build(wire.Shape, a.Value.Pos, a.Value.Dir, b.Value.Pos, b.Value.Dir, Bodies(circuit, layout, catalog), a.Value.Reach, b.Value.Reach);
    }

    private static bool IsLoose(Layout3D layout, PinRef pin) => layout.PlacementOf(pin.Component) is { Anchor: null };

    /// <summary>Si el mazo sale del extremo A: el que está en una pieza suelta y, si los dos lo están, el de la pieza más baja (el micro, no el módulo con antena, que el cable no tiene que saltar).</summary>
    private static bool FromA(LayoutWire wire, Circuit.Circuit circuit, Layout3D layout, ComponentCatalog catalog)
    {
        float? Top(Terminal t) => t.Pin is { } p && IsLoose(layout, p) ? BoxOf(catalog.Get(circuit.Component(p.Component).DefinitionId), layout.PlacementOf(p.Component)!)?.Max.Y ?? 0 : null;
        return (Top(wire.A), Top(wire.B)) switch
        {
            ({ } a, { } b) => a <= b,
            ({ }, null) => true,
            _ => false,
        };
    }

    /// <summary>Mazo de un Arco largo que sale de una pieza suelta (el micro en la mesa, un módulo): el eje por el que corre (el de más recorrido) y su carril, repartido con los demás cables de esa pieza que corren por el mismo eje y hacia el mismo lado. Null si el cable no va en mazo.</summary>
    // Los carriles salen de todos los cables a la vez: se calculan una vez por estado del montaje, no una por cable (47 cables, 228 ms → 5).
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Layout3D, Tuple<int, Dictionary<string, (bool AlongX, float Lane)>>> HarnessCache = new();

    private static (bool AlongX, float Lane)? HarnessOf(LayoutWire wire, Circuit.Circuit circuit, Layout3D layout, ComponentCatalog catalog, BoardSet? board)
    {
        var state = new HashCode();
        foreach (var p in layout.Placements) state.Add(p);
        foreach (var w in layout.Wires) state.Add(w);
        foreach (var b in layout.Boards) state.Add(b);
        foreach (var c in circuit.Components) state.Add((c.Reference, c.DefinitionId, c.LegSpan));
        state.Add(catalog);
        int hash = state.ToHashCode();
        // shortcut: el estado se compara por su hash; un choque dejaría unos carriles viejos hasta el siguiente cambio.
        if (!HarnessCache.TryGetValue(layout, out var cached) || cached.Item1 != hash)
        {
            cached = Tuple.Create(hash, Harnesses(circuit, layout, catalog, board));
            HarnessCache.AddOrUpdate(layout, cached);
        }
        return cached.Item2.TryGetValue(wire.Id, out var lane) ? lane : null;
    }

    /// <summary>El carril de cada cable en mazo: el de cada pieza, eje, sentido y lado ocupa una banda de carriles que corre fuera de las protoboards y de las piezas que cruza (salvo las de destino), y dos bandas que corren a la vez no se pisan.</summary>
    private static Dictionary<string, (bool AlongX, float Lane)> Harnesses(Circuit.Circuit circuit, Layout3D layout, ComponentCatalog catalog, BoardSet? board)
    {
        var groups = layout.Wires.Where(w => w.Points is not { Count: > 0 } && w.Shape == WireShape.Arc)
            .Select(w => (Wire: w, Key: HarnessKey(w, circuit, layout, catalog, board)))
            .Where(x => x.Key is not null)
            .GroupBy(x => (x.Key!.Value.Piece, x.Key!.Value.AlongX, x.Key!.Value.Sign, x.Key!.Value.Side))
            .OrderByDescending(g => g.Count()).ThenBy(g => g.Key.Piece, StringComparer.Ordinal).ThenBy(g => g.Key.AlongX).ThenBy(g => g.Key.Sign).ThenBy(g => g.Key.Side)
            .Select(g => g.ToList()).ToList();
        var boxes = layout.Placements.Select(p => (Piece: (string?)p.Reference, Box: BoxOf(catalog.Get(circuit.Component(p.Reference).DefinitionId), p)))
            .Where(b => b.Box is not null).Select(b => (b.Piece, Box: b.Box!.Value))
            .Concat((board?.Boards ?? []).Select(b => (Piece: (string?)null, Box: b.Bounds))).ToList();
        var centers = WireRoute.Bands([.. groups.Select(g =>
        {
            var first = g[0].Key!.Value;
            float from = g.Min(x => MathF.Min(x.Key!.Value.Start, x.Key!.Value.Turn)), to = g.Max(x => MathF.Max(x.Key!.Value.Start, x.Key!.Value.Turn));
            var targets = g.Select(x => x.Key!.Value.Destination).ToHashSet();
            // Lo que el recorrido cruza de verdad (no lo que roza por el canto, como el micro del que salen los pines de su borde) queda prohibido al carril.
            var blocked = boxes.Where(b => b.Piece is null || !targets.Contains(b.Piece))
                .Where(b => MathF.Min(to, first.AlongX ? b.Box.Max.X : b.Box.Max.Z) - MathF.Max(from, first.AlongX ? b.Box.Min.X : b.Box.Min.Z) > HarnessClearance)
                .Select(b => first.AlongX ? (b.Box.Min.Z - HarnessClearance, b.Box.Max.Z + HarnessClearance) : (b.Box.Min.X - HarnessClearance, b.Box.Max.X + HarnessClearance)).ToList();
            return (first.AlongX, first.Center, (g.Count - 1) / 2f * WireRoute.LaneSpacing, from, to, first.Side, (IReadOnlyList<(float, float)>)blocked);
        })]);
        var result = new Dictionary<string, (bool AlongX, float Lane)>(StringComparer.Ordinal);
        for (var i = 0; i < groups.Count; i++)
        {
            var key = groups[i][0].Key!.Value;
            var lanes = WireRoute.Lanes(centers[i], [.. groups[i].Select(x => (x.Key!.Value.Turn * key.Sign, x.Key!.Value.Target))]);
            for (var j = 0; j < lanes.Length; j++) result[groups[i][j].Wire.Id] = (key.AlongX, lanes[j]);
        }
        return result;
    }

    /// <summary>Holgura entre un mazo y las cajas que rodea, y lo que el recorrido tiene que meterse en una caja para que cuente como cruzarla.</summary>
    private const float HarnessClearance = 0.003f;

    /// <summary>Datos del cable en mazo: a un hueco corre a lo largo de su protoboard y entra por su canto largo, en perpendicular a la fila (no a lo largo de ella, sobre otros huecos); entre piezas, por el eje de más recorrido. Side: hacia qué lado de la pieza busca su carril.</summary>
    private static (string Piece, bool AlongX, int Sign, int Side, float Center, float Start, float Turn, float Target, string? Destination)? HarnessKey(LayoutWire wire, Circuit.Circuit circuit, Layout3D layout, ComponentCatalog catalog, BoardSet? board)
    {
        bool fromA = FromA(wire, circuit, layout, catalog);
        var (from, to) = fromA ? (wire.A, wire.B) : (wire.B, wire.A);
        if (from.Pin is not { } pin || !IsLoose(layout, pin) || Position(from, circuit, layout, catalog, board) is not { } s || Position(to, circuit, layout, catalog, board) is not { } e) return null;
        float dx = e.Pos.X - s.Pos.X, dz = e.Pos.Z - s.Pos.Z;
        if (dx * dx + dz * dz < WireRoute.HarnessMin * WireRoute.HarnessMin) return null;
        // Un pin de una pieza pinchada (un header) es como su hueco.
        var hole = to.Hole ?? (to.Pin is { } tp ? layout.PlacementOf(tp.Component)?.Anchor : null);
        Aabb? plate = hole is { } h && board is not null && h.Board < board.Boards.Count ? board.Boards[h.Board].Bounds : null;
        bool alongX = plate is { } pb ? pb.Max.X - pb.Min.X >= pb.Max.Z - pb.Min.Z : MathF.Abs(dx) >= MathF.Abs(dz);
        float run = alongX ? dx : dz;
        if (MathF.Abs(run) < 1e-6f) return null;
        var (definition, placement) = (catalog.Get(circuit.Component(pin.Component).DefinitionId), layout.PlacementOf(pin.Component)!);
        var center = CenterOf(definition, placement);
        float c = alongX ? center.Z : center.X, sPerp = alongX ? s.Pos.Z : s.Pos.X, ePerp = alongX ? e.Pos.Z : e.Pos.X;
        int side = (sPerp + ePerp) / 2 >= c ? 1 : -1;
        if (plate is { } p)
        {
            // A un hueco entra por el canto de la placa: el que mira a la pieza si está entera fuera de ella; si está a su altura (el micro al lado), el más cercano al hueco.
            float min = alongX ? p.Min.Z : p.Min.X, max = alongX ? p.Max.Z : p.Max.X;
            var own = BoxOf(definition, placement) ?? new Aabb(center, center);
            float ownMin = alongX ? own.Min.Z : own.Min.X, ownMax = alongX ? own.Max.Z : own.Max.X;
            side = ownMax < min ? 1 : ownMin > max ? -1 : ePerp >= (min + max) / 2 ? 1 : -1;
        }
        return (pin.Component, alongX, MathF.Sign(run), side, c, alongX ? s.Pos.X : s.Pos.Z, alongX ? e.Pos.X : e.Pos.Z, ePerp, to.Pin?.Component);
    }

    /// <summary>Dónde nace el extremo, hacia dónde sale y lo que le falta para dejar atrás la caja de su propia pieza si sale de lado (el borne de una fuente, hundido en su carcasa).</summary>
    private static (Vector3 Pos, Vector3 Dir, float Reach)? Position(Terminal t, Circuit.Circuit circuit, Layout3D layout, ComponentCatalog catalog, BoardSet? board)
    {
        if (t.Hole is { } h) return board is null || !board.IsValid(h) ? null : (board.Position(h), Vector3.Up, 0);
        var pin = t.Pin!.Value;
        if (layout.PlacementOf(pin.Component) is not { } p) return null;
        var c = circuit.Component(pin.Component);
        var def = catalog.Get(c.DefinitionId);
        var (at, direction) = PinConnection(board, p, def, c.LegSpan, pin.Pin);
        return (at, direction, Reach(at, direction, BoxOf(def, p)));
    }

    private static float Reach(Vector3 at, Vector3 direction, Aabb? own)
    {
        if (own is not { } box || MathF.Abs(direction.Y) > 0.5f) return 0;
        if (at.X < box.Min.X || at.X > box.Max.X || at.Z < box.Min.Z || at.Z > box.Max.Z) return 0;
        float reach = float.MaxValue;
        if (MathF.Abs(direction.X) > 1e-6f) reach = MathF.Min(reach, ((direction.X > 0 ? box.Max.X : box.Min.X) - at.X) / direction.X);
        if (MathF.Abs(direction.Z) > 1e-6f) reach = MathF.Min(reach, ((direction.Z > 0 ? box.Max.Z : box.Min.Z) - at.Z) / direction.Z);
        return reach == float.MaxValue ? 0 : reach;
    }
}
