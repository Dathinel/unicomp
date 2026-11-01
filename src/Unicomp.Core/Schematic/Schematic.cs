using Unicomp.Core.Geometry;

namespace Unicomp.Core.Schematic;

/// <summary>Símbolo en el esquema: origen en rejilla, giro en cuartos de vuelta y volteado horizontal (antes del giro).</summary>
public sealed record SymbolPlacement(string Reference, Point2 Position, int Rotation = 0, bool Mirrored = false)
{
    /// <summary>Punto del símbolo (SymbolShapes, sin girar) a coordenadas del esquema.</summary>
    public Point2 ToWorld(Point2 local)
    {
        var (x, y) = (Mirrored ? -local.X : local.X, local.Y);
        for (var q = (Rotation % 4 + 4) % 4; q > 0; q--) (x, y) = (-y, x);
        return new Point2(Position.X + x, Position.Y + y);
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
