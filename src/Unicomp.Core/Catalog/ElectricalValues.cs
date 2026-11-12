namespace Unicomp.Core.Catalog;

public static class ElectricalValues
{
    /// <summary>Tensión de una salida: en una fuente manda el valor de la instancia, luego el nominal del pin y por último el del modelo.</summary>
    public static double? OutputVolts(ComponentDefinition definition, PinDefinition output, double? instanceValue = null) =>
        output.Role != PinRole.PowerOut ? null : definition.Electrical.Model == ElectricalModel.Supply
            ? instanceValue ?? output.NominalVoltage ?? definition.Electrical.Value
            : output.NominalVoltage;
}
