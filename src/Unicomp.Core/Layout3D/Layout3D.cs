using Unicomp.Core.Geometry;
using Unicomp.Core.Nets;

namespace Unicomp.Core.Layout3D;

/// <summary>Componente en el 3D: posición del origen, giro sobre y, y hueco donde está clavado su primer pin (si lo está).</summary>
public sealed record Placement(string Reference, Vector3 Position, float RotationDegrees = 0, Hole? Anchor = null);

/// <summary>Cable físico entre dos terminales; CircuitWireId enlaza con el cable lógico que realiza, si nació de uno. Shape (v2) decide el trazado; un v1 carga con Arco. Points (D3) son los vértices interiores arrastrados por el usuario — los extremos siempre salen de los terminales; null usa el trazado calculado.</summary>
public sealed record LayoutWire(string Id, Terminal A, Terminal B, string? Color = null, string? CircuitWireId = null, WireShape Shape = WireShape.Arc, List<Vector3>? Points = null);

/// <summary>Vista 3D del Circuit: posición y rotación en protoboard y ruta de cada cable.</summary>
public sealed class Layout3D
{
    public BreadboardKind? Board { get; set; } = BreadboardKind.Points830;
    /// <summary>Rieles partidos por la mitad (D-005); se guarda desde el formato 2.</summary>
    public bool SplitRails { get; set; }
    public List<Placement> Placements { get; init; } = [];
    public List<LayoutWire> Wires { get; init; } = [];
    public int NextWireId { get; set; } = 1;

    /// <summary>La protoboard de este montaje, o null si no tiene.</summary>
    public Breadboard? NewBoard() => Board is { } kind ? new Breadboard(kind) { SplitRails = SplitRails } : null;

    public Placement? PlacementOf(string reference) => Placements.FirstOrDefault(p => p.Reference == reference);

    public void Place(Placement placement)
    {
        ArgumentNullException.ThrowIfNull(placement);
        Placements.RemoveAll(p => p.Reference == placement.Reference);
        Placements.Add(placement);
    }

    public LayoutWire AddWire(Terminal a, Terminal b, string? color = null, string? circuitWireId = null, WireShape? shape = null)
    {
        var w = new LayoutWire("c" + NextWireId++, a, b, color, circuitWireId, shape ?? DefaultShape(a, b));
        Wires.Add(w);
        return w;
    }

    /// <summary>Forma si nadie la elige: Puente para un jumper de hueco a hueco de 5 huecos o menos; Arco para el resto.</summary>
    public WireShape DefaultShape(Terminal a, Terminal b)
    {
        if (a.Hole is not { } ha || b.Hole is not { } hb || NewBoard() is not { } board || !board.IsValid(ha) || !board.IsValid(hb)) return WireShape.Arc;
        var d = board.Position(ha) - board.Position(hb);
        return MathF.Max(MathF.Abs(d.X), MathF.Abs(d.Z)) <= 5 * Breadboard.Pitch + 1e-5f ? WireShape.Bridge : WireShape.Arc;
    }

    public void Remove(string reference)
    {
        Placements.RemoveAll(p => p.Reference == reference);
        Wires.RemoveAll(w => w.A.Pin?.Component == reference || w.B.Pin?.Component == reference);
    }
}
