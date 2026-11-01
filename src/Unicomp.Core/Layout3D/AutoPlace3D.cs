using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Geometry;
using Unicomp.Core.Nets;

namespace Unicomp.Core.Layout3D;

/// <summary>Coloca lo que no tiene posición en columnas libres de la protoboard sin pisar nada, y tiende cables rectos para los cables lógicos sin ruta.</summary>
public static class AutoPlace3D
{
    private const float OffBoardSpacing = 0.03f;
    /// <summary>Lo que queda entre el asiento de la pieza y la superficie al clavarla (regla provisional: diseno.md §6, pregunta 4).</summary>
    public const float BodyClearance = 0.002f;
    /// <summary>Medio paso: el hueco más cercano es inequívoco y es lo que se dobla una pata.</summary>
    public const float HoleTolerance = Breadboard.Pitch / 2;
    // c para piezas de un lado y j para las que cruzan el canal hacia arriba; el resto por si no caben ahí (DIP desde e o f).
    private static readonly string[] AnchorRows = ["c", "j", "e", "f", "a", "b", "d", "g", "h", "i"];

    public static void Fill(Circuit.Circuit circuit, Layout3D layout, ComponentCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(circuit);
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(catalog);
        var board = layout.NewBoard();
        var used = new HashSet<Hole>();
        foreach (var p in layout.Placements)
            foreach (var (_, h) in PinHoles(board, p, catalog.Get(circuit.Component(p.Reference).DefinitionId))) used.Add(h);
        var offBoard = layout.Placements.Count(p => p.Anchor is null);

        foreach (var c in circuit.Components)
        {
            if (layout.PlacementOf(c.Reference) is not null) continue;
            var def = catalog.Get(c.DefinitionId);
            Placement? placed = null;
            if (board is not null && def.Footprint is not null)
            {
                // Ancla en c para piezas de un lado; en j para las que cruzan el canal (filas negativas).
                foreach (var (row, col) in AnchorRows.SelectMany(r => Enumerable.Range(1, board.Columns).Select(c => (r, c))))
                {
                    if (placed is not null) break;
                    var candidate = PlacementAt(board, def, c.Reference, new Hole(row, col), 0);
                    var holes = PinHoles(board, candidate, def).Select(x => x.Hole).ToList();
                    if (!holes.All(h => board.IsValid(h) && !used.Contains(h))) continue;
                    if (def.Package == Package.Dip && !CrossesChannel(holes)) continue;
                    placed = candidate;
                    // Se reserva la columna entera de cada pin: así quedan huecos libres para los cables que lleguen.
                    foreach (var h in holes)
                        foreach (var free in Breadboard.TerminalRows.Where(r => SameSide(r, h.Row))) used.Add(new Hole(free, h.Column));
                }
            }
            placed ??= new Placement(c.Reference, new Vector3(-0.12f, 0, -0.06f - OffBoardSpacing * offBoard++));
            layout.Place(placed);
        }

        var builder = Nets(circuit, layout, catalog);
        foreach (var w in circuit.Wires)
        {
            if (builder.Connected(w.A, w.B)) continue;
            var a = FreeTerminal(w.A, circuit, layout, catalog, board);
            var b = FreeTerminal(w.B, circuit, layout, catalog, board);
            layout.AddWire(a, b, w.Color, w.Id);
            builder.Wire(a, b);
        }
    }

    /// <summary>Redes físicas actuales: pines clavados por su huella más los cables.</summary>
    public static NetBuilder Nets(Circuit.Circuit circuit, Layout3D layout, ComponentCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(circuit);
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(catalog);
        var board = layout.NewBoard();
        var builder = new NetBuilder(board);
        foreach (var p in layout.Placements)
        {
            var def = catalog.Get(circuit.Component(p.Reference).DefinitionId);
            foreach (var (pin, hole) in PinHoles(board, p, def))
                if (board!.IsValid(hole)) builder.Plug(new PinRef(p.Reference, pin), hole);
        }
        foreach (var w in layout.Wires) builder.Wire(w.A, w.B);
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
            .SelectMany(p => PinHoles(board, p, catalog.Get(circuit.Component(p.Reference).DefinitionId)).Select(x => x.Hole))
            .Concat(layout.Wires.SelectMany(w => new[] { w.A.Hole, w.B.Hole }).OfType<Hole>())
            .ToHashSet();
    }

    /// <summary>Hueco donde cae cada pin de la huella: columna de la huella (las patas se abren a un paso) y z del modelo (las filas no son equidistantes: el canal mide 3 pasos), girados desde el ancla; el que no cae a medio paso de ningún hueco queda en «?» (inválido).</summary>
    public static IEnumerable<(string Pin, Hole Hole)> PinHoles(Breadboard? board, Placement placement, ComponentDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(placement);
        ArgumentNullException.ThrowIfNull(definition);
        if (board is null || placement.Anchor is not { } anchor || definition.Footprint is not { } fp) yield break;
        var origin = board.Position(anchor);
        var anchorZ = definition.Pin(AnchorPin(fp).Pin).Position.Z;
        foreach (var p in fp.Pins)
        {
            var offset = new Vector3(p.ColumnOffset * Breadboard.Pitch, 0, definition.Pin(p.Pin).Position.Z - anchorZ).RotateY(placement.RotationDegrees);
            var (hole, distance) = board.NearestHole(origin + offset);
            yield return (p.Pin, distance <= HoleTolerance ? hole : new Hole("?", 0));
        }
    }

    /// <summary>Huecos a los dos lados del canal: lo que necesita un DIP para no cortocircuitar sus pines enfrentados.</summary>
    public static bool CrossesChannel(IEnumerable<Hole> holes)
    {
        ArgumentNullException.ThrowIfNull(holes);
        return holes.Select(h => Array.IndexOf(Breadboard.TerminalRows, h.Row)).Where(i => i >= 0).Select(i => i < 5).Distinct().Count() == 2;
    }

    private static FootprintPin AnchorPin(Footprint fp) => fp.Pins.FirstOrDefault(p => p is { ColumnOffset: 0, RowOffset: 0 }) ?? fp.Pins[0];

    /// <summary>Dónde queda el origen del componente con su pin de anclaje (el de huella 0,0) sobre el hueco. Pata hacia abajo: entra hasta dejar el asiento a <see cref="BodyClearance"/> de la superficie, nunca más de su largo. Sin huella o con el header de lado (módulos): apoyado por la base de su caja.</summary>
    public static Placement PlacementAt(Breadboard board, ComponentDefinition definition, string reference, Hole anchor, float rotationDegrees)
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

    private static bool SameSide(string a, string b) =>
        (Array.IndexOf(Breadboard.TerminalRows, a) < 5) == (Array.IndexOf(Breadboard.TerminalRows, b) < 5);

    /// <summary>Hueco libre de la columna del pin si está clavado; si no, el pin mismo (header hembra, borne de fuente).</summary>
    private static Terminal FreeTerminal(PinRef pin, Circuit.Circuit circuit, Layout3D layout, ComponentCatalog catalog, Breadboard? board)
    {
        var placement = layout.PlacementOf(pin.Component);
        if (placement is null || board is null) return Terminal.Of(pin);
        var def = catalog.Get(circuit.Component(pin.Component).DefinitionId);
        var pinHole = PinHoles(board, placement, def).FirstOrDefault(x => x.Pin == pin.Pin).Hole;
        if (pinHole == default) return Terminal.Of(pin);
        var taken = OccupiedHoles(circuit, layout, catalog);
        foreach (var row in Breadboard.TerminalRows.Where(r => SameSide(r, pinHole.Row)))
        {
            var h = new Hole(row, pinHole.Column);
            if (!taken.Contains(h)) return Terminal.Of(h);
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
        return WireRoute.Build(wire.Shape, a.Value.Pos, a.Value.Dir, b.Value.Pos, b.Value.Dir, Obstacles(wire, circuit, layout, catalog));
    }

    /// <summary>Cajas de las piezas colocadas, sin las que el cable toca por un pin (la curva nace dentro de ellas).</summary>
    private static List<Aabb> Obstacles(LayoutWire wire, Circuit.Circuit circuit, Layout3D layout, ComponentCatalog catalog)
    {
        var boxes = new List<Aabb>();
        foreach (var p in layout.Placements)
        {
            if (p.Reference == wire.A.Pin?.Component || p.Reference == wire.B.Pin?.Component) continue;
            if (catalog.Get(circuit.Component(p.Reference).DefinitionId).Bounds is { } box) boxes.Add(box.Placed(p.Position.ToNumerics(), p.RotationDegrees));
        }
        return boxes;
    }

    private static (Vector3 Pos, Vector3 Dir)? Position(Terminal t, Circuit.Circuit circuit, Layout3D layout, ComponentCatalog catalog, Breadboard? board)
    {
        if (t.Hole is { } h) return board is null ? null : (board.Position(h), Vector3.Up);
        var pin = t.Pin!.Value;
        if (layout.PlacementOf(pin.Component) is not { } p) return null;
        return PinPosition(p, catalog.Get(circuit.Component(pin.Component).DefinitionId).Pin(pin.Pin));
    }
}
