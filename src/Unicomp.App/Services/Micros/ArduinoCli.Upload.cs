using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Unicomp.Core.Code;

namespace Unicomp.App.Services.Micros;

/// <summary>Cómo va una subida a la placa real: la fracción (si se sabe) y la última línea de esptool.</summary>
public readonly record struct UploadProgress(double? Fraction, string Line, bool NeedsBoot);

// Subir a la placa real por USB (diseno-micros-fisica.md §3.3, ronda F2.8): board list para el puerto y upload con barra de avance.
public sealed partial class ArduinoCli
{
    /// <summary>Lo que se espera en «Connecting...» antes de decir que hay que mantener pulsado BOOT (FIRMWARE.md de la estación).</summary>
    public static readonly TimeSpan BootHintAfter = TimeSpan.FromSeconds(4);

    /// <summary>Los puertos con placa (<c>board list</c>), los serie primero.</summary>
    public async Task<IReadOnlyList<BoardPort>> PortsAsync(CancellationToken cancellationToken = default)
    {
        var (json, _, exit) = await RunAsync(["board", "list", "--format", "json"], cancellationToken).ConfigureAwait(false);
        return exit == 0 ? ArduinoPackages.ParsePorts(json) : [];
    }

    /// <summary>
    /// Sube lo compilado de ese sketch y placa (la carpeta de compilación de arduino-cli: hay que compilar antes) al puerto, con la
    /// salida de esptool línea a línea: el porcentaje de «Writing at 0x… (37 %)» y el aviso de BOOT si se queda en «Connecting...».
    /// </summary>
    public async Task<CliOutcome> UploadAsync(string sketch, string fqbn, string port, IProgress<UploadProgress>? progress, CancellationToken cancellationToken = default)
    {
        string folder = SketchFolder(sketch);
        var start = new ProcessStartInfo(Executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        if (ConfigFile is not null)
        {
            start.ArgumentList.Add("--config-file");
            start.ArgumentList.Add(ConfigFile);
        }

        foreach (string a in new[] { "upload", "-p", port, "--fqbn", fqbn, "--verbose", folder }) start.ArgumentList.Add(a);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("No se pudo lanzar arduino-cli.");
        var log = new StringBuilder();
        var connectingSince = (DateTime?)null;
        void Line(string? line)
        {
            if (line is null) return;
            lock (log) log.AppendLine(line);
            if (line.Contains("Connecting", StringComparison.Ordinal)) connectingSince ??= DateTime.UtcNow;
            else if (line.Contains("Chip is", StringComparison.Ordinal) || line.Contains("Chip type", StringComparison.Ordinal)) connectingSince = null;
            bool boot = connectingSince is { } since && DateTime.UtcNow - since > BootHintAfter;
            progress?.Report(new UploadProgress(Percent(line), line, boot));
        }

        process.OutputDataReceived += (_, e) => Line(e.Data);
        process.ErrorDataReceived += (_, e) => Line(e.Data);
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(3));
        try
        {
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            if (cancellationToken.IsCancellationRequested) throw;
            return new CliOutcome(false, "La subida no terminó en 3 minutos", log.ToString());
        }

        string text;
        lock (log) text = log.ToString();
        if (process.ExitCode == 0) return new CliOutcome(true, $"Subido a {port}", text);
        return new CliOutcome(false, UploadError(text, port), text);
    }

    /// <summary>El porcentaje de una línea de esptool («Writing at 0x00010000... (37 %)»), en fracción; null si no lo trae.</summary>
    public static double? Percent(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        var m = PercentRegex().Match(line);
        return m.Success && double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double p) ? Math.Clamp(p / 100, 0, 1) : null;
    }

    /// <summary>Lo que se le dice al alumno cuando falla: el puerto ocupado, sin placa, o que no entró en modo de carga.</summary>
    public static string UploadError(string log, string port)
    {
        ArgumentNullException.ThrowIfNull(log);
        if (log.Contains("Failed to connect", StringComparison.OrdinalIgnoreCase) || log.Contains("No serial data received", StringComparison.OrdinalIgnoreCase))
            return "El ESP32 no entró en modo de carga: mantén pulsado BOOT, vuelve a subir y suéltalo cuando salga «Connecting…»";
        if (log.Contains("Access is denied", StringComparison.OrdinalIgnoreCase) || log.Contains("PermissionError", StringComparison.OrdinalIgnoreCase) || log.Contains("busy", StringComparison.OrdinalIgnoreCase))
            return $"{port} está ocupado: cierra el monitor serie del Arduino IDE (o de otro programa) que lo tenga abierto";
        if (log.Contains("could not open port", StringComparison.OrdinalIgnoreCase) || log.Contains("FileNotFoundError", StringComparison.OrdinalIgnoreCase))
            return $"No hay nada en {port}: revisa el cable USB (que sea de datos) y el controlador del puente (CP210x o CH340)";
        return CompileReport.FirstErrorLine(log) ?? "La subida falló";
    }

    [GeneratedRegex(@"\((\d{1,3}(?:\.\d+)?)\s*%\)")]
    private static partial Regex PercentRegex();
}
