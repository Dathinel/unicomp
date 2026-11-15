using System.Globalization;

namespace Unicomp.Core.Mechanics;

/// <summary>Números con coma decimal sin depender de la cultura del sistema: el exe Native AOT corre en modo de globalización invariante, donde «es-CO» no existe.</summary>
public static class SpanishNumbers
{
    public static CultureInfo Culture { get; } = Make();

    private static CultureInfo Make()
    {
        var c = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        c.NumberFormat.NumberDecimalSeparator = ",";
        c.NumberFormat.NumberGroupSeparator = ".";
        return CultureInfo.ReadOnly(c);
    }
}
