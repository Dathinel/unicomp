using Unicomp.Core.Geometry;

namespace Unicomp.Core.Catalog;

public enum PinKind { Male, Female, Leg, Terminal, Jst, Pad, Wire }

/// <summary>Modelo eléctrico con que el simulador y los avisos tratan un componente.</summary>
public enum ElectricalModel
{
    None, Wire, Resistor, Capacitor, Inductor, Supply, Diode, Led, Bjt, Mosfet, Switch, Potentiometer, Relay, Motor, Fuse, Microcontroller, Module,
}

public enum SymbolKind { Resistor, Capacitor, Led, Diode, Switch, Source, Ic, Module }

/// <summary>Pin con su posición en metros y su dirección de salida, ya en y arriba.</summary>
public sealed record PinDefinition(string Name, PinKind Kind, Vector3 Position, Vector3 Direction, IReadOnlyList<string>? Aliases = null);

/// <summary>Hueco que ocupa cada pin respecto al de anclaje (el primero), en pasos de protoboard.</summary>
public sealed record FootprintPin(string Pin, int ColumnOffset, int RowOffset);

public sealed record Footprint(float PitchMeters, IReadOnlyList<FootprintPin> Pins);

/// <summary>Valor y límites para la simulación y los avisos (ohmios, faradios, voltios según el modelo).</summary>
public sealed record ElectricalSpec(ElectricalModel Model, double Value = 0, double MaxVoltage = 0, double MaxCurrent = 0);

/// <summary>Ic: n pines sin rótulo; Module: pines rotulados (PinLabels o los nombres de los pines).</summary>
public sealed record SymbolDefinition(SymbolKind Kind, IReadOnlyList<string>? PinLabels = null);

public sealed record ComponentDefinition(
    string Id,
    string Name,
    string Category,
    string ReferencePrefix,
    IReadOnlyList<PinDefinition> Pins,
    ElectricalSpec Electrical,
    SymbolDefinition Symbol,
    Footprint? Footprint = null,
    Aabb? Bounds = null)
{
    public PinDefinition Pin(string name) =>
        Pins.FirstOrDefault(p => p.Name == name || (p.Aliases?.Contains(name) ?? false))
        ?? throw new KeyNotFoundException($"El componente {Id} no tiene el pin {name}.");
}

public sealed record ComponentCatalog(int Version, IReadOnlyList<ComponentDefinition> Components)
{
    public ComponentDefinition Get(string id) =>
        Components.FirstOrDefault(c => c.Id == id) ?? throw new KeyNotFoundException($"El catálogo no tiene el componente {id}.");
}
