using System.Globalization;

namespace Unicomp.App.Services.Capture;

/// <summary>
/// Argumentos de <c>--capturar &lt;montaje.unicomp|guia.json&gt; &lt;carpeta&gt; [--vista az,el] [--acercar ref] [--simular s]</c>:
/// la vista en grados (giro horizontal y elevación), la pieza a encuadrar y los segundos simulados antes de medir.
/// </summary>
public sealed record CaptureOptions(string Input, string Output, float? Azimuth = null, float? Elevation = null, string? ZoomTo = null, double Seconds = 0.5)
{
    public const string Flag = "--capturar";
    public const string Usage = "Uso: Unicomp.exe --capturar <montaje.unicomp|guia.json> <carpeta-de-salida> [--vista <az,el en grados>] [--acercar <referencia>] [--simular <segundos>]";
    public const double MaxSeconds = 60;

    public bool IsGuide => Input.EndsWith(".json", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// <c>null</c> sin <see cref="Flag"/>. Con él, las opciones; si algo no vale, <paramref name="error"/> lo dice (y las
    /// opciones llegan igual cuando al menos se sabe la carpeta donde dejar el motivo).
    /// </summary>
    public static CaptureOptions? Parse(IReadOnlyList<string> args, out string? error)
    {
        ArgumentNullException.ThrowIfNull(args);
        error = null;
        int at = IndexOf(args, Flag);
        if (at < 0)
        {
            // «--capturar,a,b» en un solo argumento (comillas mal puestas): es un error, no una orden de abrir la ventana a la vista.
            if (args.Any(a => a.StartsWith(Flag, StringComparison.OrdinalIgnoreCase))) error = Usage;
            return null;
        }

        if (at + 2 >= args.Count || IsOption(args[at + 1]) || IsOption(args[at + 2]))
        {
            error = Usage;
            return null;
        }

        var options = new CaptureOptions(Path.GetFullPath(args[at + 1]), Path.GetFullPath(args[at + 2]));
        if (!options.IsGuide && !options.Input.EndsWith(".unicomp", StringComparison.OrdinalIgnoreCase))
        {
            error = $"La entrada debe ser un montaje .unicomp o una guía .json: {options.Input}";
        }

        if (Value(args, "--vista", ref error) is { } view)
        {
            string[] parts = view.Split(',');
            if (parts.Length == 2 && Number(parts[0]) is { } azimuth && Number(parts[1]) is { } elevation)
            {
                options = options with { Azimuth = (float)azimuth, Elevation = (float)Math.Clamp(elevation, -89, 89) };
            }
            else
            {
                error = $"--vista espera «giro,elevación» en grados (p. ej. 35,30) y llegó «{view}».";
            }
        }

        if (Value(args, "--acercar", ref error) is { } reference)
        {
            options = options with { ZoomTo = reference };
        }

        if (Value(args, "--simular", ref error) is { } seconds)
        {
            if (Number(seconds.Replace(',', '.')) is { } s && s >= 0 && s <= MaxSeconds)
            {
                options = options with { Seconds = s };
            }
            else
            {
                error = $"--simular espera segundos entre 0 y {MaxSeconds} y llegó «{seconds}».";
            }
        }

        return options;
    }

    private static bool IsOption(string arg) => arg.StartsWith("--", StringComparison.Ordinal);

    private static int IndexOf(IReadOnlyList<string> args, string name)
    {
        for (int i = 0; i < args.Count; i++)
        {
            if (args[i].Equals(name, StringComparison.OrdinalIgnoreCase)) return i;
        }

        return -1;
    }

    private static string? Value(IReadOnlyList<string> args, string name, ref string? error)
    {
        int at = IndexOf(args, name);
        if (at < 0)
        {
            return null;
        }

        if (at + 1 < args.Count && !IsOption(args[at + 1]))
        {
            return args[at + 1];
        }

        error = $"{name} necesita un valor. {Usage}";
        return null;
    }

    private static double? Number(string text) =>
        double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double value) && double.IsFinite(value) ? value : null;
}
