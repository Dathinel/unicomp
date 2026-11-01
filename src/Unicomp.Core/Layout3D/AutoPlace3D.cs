using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Geometry;
using Unicomp.Core.Nets;

namespace Unicomp.Core.Layout3D;

/// <summary>Coloca lo que no tiene posición en columnas libres de la protoboard sin pisar nada, y tiende cables rectos para los cables lógicos sin ruta.</summary>
public static class AutoPlace3D
{
    private const float OffBoardSpacing = 0.03f;
    /// <summary>Lo que entra la pata en el hueco al clavar.</summary>
    public const float PlugDepth = 0.004f;
    private static readonly string[] AnchorRows = ["c", "j"];

    public static void Fill(Circuit.Circuit circuit, Layout3D layout, ComponentCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(circuit);
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(catalog);
        var board = layout.Board is { } kind ? new Breadboard(kind) : null;
        var used = new HashSet<Hole>();
        foreach (var p in layout.Placements)
            foreach (var (_, h) in PinHoles(p, catalog.Get(circuit.Component(p.Reference).DefinitionId))) used.Add(h);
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
                    var anchor = new Hole(row, col);
                    var holes = def.Footprint.Pins.Select(fp => Shift(anchor, fp.ColumnOffset, fp.RowOffset)).ToList();
                    if (!holes.All(h => board.IsValid(h) && !used.Contains(h))) continue;
                    placed = PlacementAt(board, def, c.Reference, anchor, 0);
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
        var builder = new NetBuilder(layout.Board is { } kind ? new Breadboard(kind) : null);
        foreach (var p in layout.Placements)
        {
            var def = catalog.Get(circuit.Component(p.Reference).DefinitionId);
            foreach (var (pin, hole) in PinHoles(p, def)) builder.Plug(new PinRef(p.Reference, pin), hole);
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
        return layout.Placements.Where(p => p.Reference != except)
            .SelectMany(p => PinHoles(p, catalog.Get(circuit.Component(p.Reference).DefinitionId)).Select(x => x.Hole))
            .Concat(layout.Wires.SelectMany(w => new[] { w.A.Hole, w.B.Hole }).OfType<Hole>())
            .ToHashSet();
    }

    public static IEnumerable<(string Pin, Hole Hole)> PinHoles(Placement placement, ComponentDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(placement);
        ArgumentNullException.ThrowIfNull(definition);
        if (placement.Anchor is not { } anchor || definition.Footprint is null) yield break;
        foreach (var fp in definition.Footprint.Pins) yield return (fp.Pin, Shift(anchor, fp.ColumnOffset, fp.RowOffset, placement.RotationDegrees));
    }

    /// <summary>Dónde queda el origen del componente con su pin de anclaje (el de huella 0,0) en el hueco; sin huella, apoyado sobre el hueco.</summary>
    public static Placement PlacementAt(Breadboard board, ComponentDefinition definition, string reference, Hole anchor, float rotationDegrees)
    {
        ArgumentNullException.ThrowIfNull(board);
        ArgumentNullException.ThrowIfNull(definition);
        var hole = board.Position(anchor);
        Vector3 offset;
        if (definition.Footprint is { } fp)
        {
            var anchorPin = fp.Pins.FirstOrDefault(p => p is { ColumnOffset: 0, RowOffset: 0 }) ?? fp.Pins[0];
            offset = definition.Pin(anchorPin.Pin).Position.RotateY(rotationDegrees) * -1 - new Vector3(0, PlugDepth, 0);
        }
        else
        {
            offset = new Vector3(0, -(definition.Bounds?.Min.Y ?? 0), 0);
        }
        return new Placement(reference, hole + offset, rotationDegrees, anchor);
    }

    /// <summary>Posición y dirección de salida de un pin en el mundo.</summary>
    public static (Vector3 Position, Vector3 Direction) PinPosition(Placement placement, PinDefinition pin)
    {
        ArgumentNullException.ThrowIfNull(placement);
        ArgumentNullException.ThrowIfNull(pin);
        return (placement.Position + pin.Position.RotateY(placement.RotationDegrees), pin.Direction.RotateY(placement.RotationDegrees));
    }

    private static Hole Shift(Hole anchor, int columns, int rows, float rotationDegrees = 0)
    {
        // Cuartos de vuelta sobre y: +x pasa a -z, que es el sentido en que crecen las filas.
        for (int q = ((int)MathF.Round(rotationDegrees / 90) % 4 + 4) % 4; q > 0; q--) (columns, rows) = (-rows, columns);
        var r = Array.IndexOf(Breadboard.TerminalRows, anchor.Row) + rows;
        var row = r >= 0 && r < Breadboard.TerminalRows.Length ? Breadboard.TerminalRows[r] : "?";
        return new Hole(row, anchor.Column + columns);
    }

    private static bool SameSide(string a, string b) =>
        (Array.IndexOf(Breadboard.TerminalRows, a) < 5) == (Array.IndexOf(Breadboard.TerminalRows, b) < 5);

    /// <summary>Hueco libre de la columna del pin si está clavado; si no, el pin mismo (header hembra, borne de fuente).</summary>
    private static Terminal FreeTerminal(PinRef pin, Circuit.Circuit circuit, Layout3D layout, ComponentCatalog catalog, Breadboard? board)
    {
        var placement = layout.PlacementOf(pin.Component);
        if (placement is null || board is null) return Terminal.Of(pin);
        var def = catalog.Get(circuit.Component(pin.Component).DefinitionId);
        var pinHole = PinHoles(placement, def).FirstOrDefault(x => x.Pin == pin.Pin).Hole;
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
        var board = layout.Board is { } kind ? new Breadboard(kind) : null;
        var a = Position(wire.A, circuit, layout, catalog, board);
        var b = Position(wire.B, circuit, layout, catalog, board);
        if (a is null || b is null) return null;
        var rise = MathF.Max(0.01f, (a.Value.Pos - b.Value.Pos).Length * 0.4f);
        return new WireRoute(a.Value.Pos, a.Value.Dir, b.Value.Pos, b.Value.Dir, rise);
    }

    private static (Vector3 Pos, Vector3 Dir)? Position(Terminal t, Circuit.Circuit circuit, Layout3D layout, ComponentCatalog catalog, Breadboard? board)
    {
        if (t.Hole is { } h) return board is null ? null : (board.Position(h), Vector3.Up);
        var pin = t.Pin!.Value;
        if (layout.PlacementOf(pin.Component) is not { } p) return null;
        return PinPosition(p, catalog.Get(circuit.Component(pin.Component).DefinitionId).Pin(pin.Pin));
    }
}
