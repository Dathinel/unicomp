namespace Unicomp.Core.Editor;

/// <summary>Colores del código de resistencias; el valor numérico de los diez primeros es su cifra.</summary>
public enum BandColor { Black, Brown, Red, Orange, Yellow, Green, Blue, Violet, Gray, White, Gold, Silver }

/// <summary>Valor en ohmios → cuatro bandas (dos cifras, multiplicador y tolerancia dorada del 5 %).</summary>
public static class ResistorBands
{
    private static readonly string[] Spanish = ["negro", "marrón", "rojo", "naranja", "amarillo", "verde", "azul", "violeta", "gris", "blanco", "dorado", "plateado"];

    /// <summary>null si el valor no es positivo o no cabe en el código (de 0,1 Ω a 99 GΩ); se redondea a dos cifras significativas.</summary>
    public static IReadOnlyList<BandColor>? FromValue(double ohms)
    {
        if (!(ohms > 0)) return null;
        var exponent = (int)Math.Floor(Math.Log10(ohms)) - 1;
        var digits = (int)Math.Round(ohms / Math.Pow(10, exponent), MidpointRounding.AwayFromZero);
        if (digits == 100) { digits = 10; exponent++; }
        if (exponent is < -2 or > 9) return null;
        var multiplier = exponent switch { -2 => BandColor.Silver, -1 => BandColor.Gold, _ => (BandColor)exponent };
        return [(BandColor)(digits / 10), (BandColor)(digits % 10), multiplier, BandColor.Gold];
    }

    public static string Name(BandColor color) => Spanish[(int)color];

    /// <summary>Las bandas de una pieza: solo si es una resistencia, con su valor propio o, sin él, el del catálogo.</summary>
    public static IReadOnlyList<BandColor>? Of(Catalog.ComponentDefinition definition, double? value)
    {
        ArgumentNullException.ThrowIfNull(definition);
        return definition.Electrical.Model == Catalog.ElectricalModel.Resistor ? FromValue(value ?? definition.Electrical.Value) : null;
    }

    /// <summary>Nombre del nodo del GLB que lleva la banda <paramref name="index"/> (la biblioteca exporta <c>&lt;id&gt;_Banda0..3</c>).</summary>
    public static bool IsBandNode(string nodeName, int index) => nodeName.EndsWith("_Banda" + index, StringComparison.Ordinal);

    public static bool IsBandNode(string nodeName) => nodeName.Contains("_Banda", StringComparison.Ordinal);
}
