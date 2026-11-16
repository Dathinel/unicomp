using System.Globalization;

namespace Unicomp.Core.Mechanics;

/// <summary>Números con coma decimal sin depender de la cultura del sistema: el exe Native AOT corre en modo de globalización invariante, donde «es-CO» no existe.</summary>
public static class SpanishNumbers
{
    public static CultureInfo Culture { get; } = Make();

    /// <summary>«1 relación», «3 relaciones»: el número con la palabra que le toca.</summary>
    public static string Count(int n, string one, string many) => n.ToString(Culture) + " " + (n == 1 ? one : many);

    private static CultureInfo Make()
    {
        var c = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        c.NumberFormat.NumberDecimalSeparator = ",";
        c.NumberFormat.NumberGroupSeparator = ".";
        return CultureInfo.ReadOnly(c);
    }
}
