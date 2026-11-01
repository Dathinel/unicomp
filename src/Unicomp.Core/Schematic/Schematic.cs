using Unicomp.Core.Geometry;

namespace Unicomp.Core.Schematic;

/// <summary>Símbolo en el esquema: origen en rejilla, giro en cuartos de vuelta y volteado horizontal (antes del giro). LabelOffset: a dónde arrastró el alumno la referencia y el valor desde su ancla, en coordenadas del esquema (null, sin mover; opcional en montaje.json).</summary>
public sealed record SymbolPlacement(string Reference, Point2 Position, int Rotation = 0, bool Mirrored = false, Point2? LabelOffset = null)
{
    /// <summary>Punto del símbolo (SymbolShapes, sin girar) a coordenadas del esquema.</summary>
    public Point2 ToWorld(Point2 local)
    {
        var (x, y) = (Mirrored ? -local.X : local.X, local.Y);
        for (var q = (Rotation % 4 + 4) % 4; q > 0; q--) (x, y) = (-y, x);
        return new Point2(Position.X + x, Position.Y + y);
    }

    /// <summary>Dónde van la referencia y el valor: el ancla del símbolo más el desplazamiento que les dio el alumno.</summary>
    public Point2 LabelAt(Point2 anchor)
    {
        var p = ToWorld(anchor);
        return LabelOffset is { } o ? new Point2(p.X + o.X, p.Y + o.Y) : p;
    }
}

/// <summary>Polilínea ortogonal del cable lógico WireId.</summary>
public sealed record WireSegments(string WireId, IReadOnlyList<Point2> Points);

/// <summary>Vista esquemática del Circuit: posición de cada símbolo y segmentos de cada cable.</summary>
public sealed class Schematic
{
    public List<SymbolPlacement> Symbols { get; init; } = [];
    public List<WireSegments> Wires { get; init; } = [];

    public SymbolPlacement? SymbolOf(string reference) => Symbols.FirstOrDefault(s => s.Reference == reference);

    public void Place(SymbolPlacement symbol)
    {
        ArgumentNullException.ThrowIfNull(symbol);
        Symbols.RemoveAll(s => s.Reference == symbol.Reference);
        Symbols.Add(symbol);
    }

    public void Remove(string reference) => Symbols.RemoveAll(s => s.Reference == reference);
}
