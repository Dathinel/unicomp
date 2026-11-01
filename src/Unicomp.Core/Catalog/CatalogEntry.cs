namespace Unicomp.Core.Catalog;

/// <summary>Modelo eléctrico con que el simulador y los avisos tratan un componente.</summary>
public enum ElectricalModel
{
    None, Wire, Resistor, Capacitor, Inductor, Supply, Diode, Led, Bjt, Mosfet, Switch, Potentiometer, Relay, Motor, Fuse, Module,
}

/// <summary>Papel eléctrico de un pin, para las reglas de avisos.</summary>
public enum PinRole { Passive, Anode, Cathode, Positive, Negative, PowerOut, PowerIn, Ground, Input, Output, Bidirectional }

/// <summary>Pin del catálogo: MaxVoltage para entradas (3,3 V), NominalVoltage para salidas de alimentación (5 V).</summary>
public sealed record PinSpec(string Name, PinRole Role = PinRole.Passive, double? MaxVoltage = null, double? NominalVoltage = null);

public enum Package { Other, Dip }

/// <summary>Límites eléctricos del catálogo.</summary>
public sealed record ElectricalLimits(double? MaxVoltage = null, double? MaxCurrent = null, double? ForwardVoltage = null, bool Polarized = false);

/// <summary>Entrada del catálogo de componentes (catalogo.json).</summary>
public sealed record CatalogEntry(string Id, string Name)
{
    public ElectricalModel Model { get; init; }
    public ElectricalLimits Limits { get; init; } = new();
    public IReadOnlyList<PinSpec> Pins { get; init; } = [];
    public Package Package { get; init; }
}
