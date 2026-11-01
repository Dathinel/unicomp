using Unicomp.Core.Geometry;

namespace Unicomp.Core.Schematic;

/// <summary>Símbolo en el esquema: origen en rejilla y giro en cuartos de vuelta.</summary>
public sealed record SymbolPlacement(string Reference, Point2 Position, int Rotation = 0);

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
