namespace Unicomp.App.Shell;

/// <summary>
/// El alto del banco sale de su proporción del alto de la ventana (<c>AppSettings.BenchShare</c>), así se adapta al
/// cambiar el tamaño; nunca baja de <see cref="MinHeight"/> ni deja al lienzo por debajo de <see cref="MinCenter"/>.
/// </summary>
internal static class BenchLayout
{
    public const double MinHeight = 120;
    public const double MinCenter = 240;
    public const double MinShare = 0.1;
    public const double MaxShare = 0.6;

    /// <summary><paramref name="others"/> es lo que miden las demás filas (barras, separador, estado).</summary>
    public static double Height(double share, double windowHeight, double others)
    {
        double wanted = Math.Round(Normalize(share) * windowHeight);
        return Math.Clamp(wanted, MinHeight, Math.Max(MinHeight, windowHeight - others - MinCenter));
    }

    public static double ShareOf(double height, double windowHeight) => Normalize(height / Math.Max(1, windowHeight));

    public static double Normalize(double share) => double.IsFinite(share) ? Math.Clamp(share, MinShare, MaxShare) : 0.25;
}
