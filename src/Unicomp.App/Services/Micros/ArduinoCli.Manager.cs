// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Unicomp.Core.Code;
using Unicomp.Core.Progress;

namespace Unicomp.App.Services.Micros;

/// <summary>El resultado de una orden que instala, quita o actualiza: si fue bien y lo que dijo arduino-cli.</summary>
public sealed record CliOutcome(bool Ok, string Message, string Log);

// Gestor de placas y de bibliotecas (diseno-micros-fisica.md §3.3, ronda F2.5): todo por arduino-cli con salida JSON.
public sealed partial class ArduinoCli
{
    /// <summary>Las plataformas instaladas (<c>core list</c>).</summary>
    public async Task<IReadOnlyList<PlatformInfo>> InstalledPlatformsAsync(CancellationToken cancellationToken = default)
    {
        var (json, _, exit) = await RunAsync(["core", "list", "--format", "json"], cancellationToken).ConfigureAwait(false);
        return exit == 0 ? ArduinoPackages.ParsePlatforms(json) : [];
    }

    /// <summary>Las plataformas del índice que casan con el texto (<c>core search</c>, sin red: usa el índice ya bajado).</summary>
    public async Task<IReadOnlyList<PlatformInfo>> SearchPlatformsAsync(string query, CancellationToken cancellationToken = default)
    {
        var (json, _, exit) = await RunAsync(["core", "search", query ?? "", "--all", "--format", "json"], cancellationToken).ConfigureAwait(false);
        return exit == 0 ? ArduinoPackages.ParsePlatforms(json) : [];
    }

    /// <summary>Las bibliotecas instaladas (<c>lib list</c>), con la última versión del índice.</summary>
    public async Task<IReadOnlyList<LibraryInfo>> InstalledLibrariesAsync(CancellationToken cancellationToken = default)
    {
        var (json, _, exit) = await RunAsync(["lib", "list", "--format", "json"], cancellationToken).ConfigureAwait(false);
        return exit == 0 ? ArduinoPackages.ParseInstalledLibraries(json) : [];
    }

    /// <summary>Las bibliotecas del índice que casan con el texto (<c>lib search</c>), con todas sus versiones.</summary>
    public async Task<IReadOnlyList<LibraryInfo>> SearchLibrariesAsync(string query, CancellationToken cancellationToken = default)
    {
        var (json, _, exit) = await RunAsync(["lib", "search", query ?? "", "--format", "json", "--omit-releases-details"], cancellationToken).ConfigureAwait(false);
        return exit == 0 ? ArduinoPackages.ParseLibrarySearch(json) : [];
    }

    /// <summary>Los ejemplos de las bibliotecas instaladas para esa placa (<c>lib examples --fqbn</c>).</summary>
    public async Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> ExamplesAsync(string? fqbn, CancellationToken cancellationToken = default)
    {
        string[] args = fqbn is { Length: > 0 } ? ["lib", "examples", "--fqbn", fqbn, "--format", "json"] : ["lib", "examples", "--format", "json"];
        var (json, _, exit) = await RunAsync(args, cancellationToken).ConfigureAwait(false);
        return exit == 0 ? ArduinoPackages.ParseExamples(json) : new Dictionary<string, IReadOnlyList<string>>();
    }

    /// <summary>Baja los índices de placas y de bibliotecas (<c>update</c>): lo único que necesita red además de instalar.</summary>
    public Task<CliOutcome> UpdateIndexesAsync(CancellationToken cancellationToken = default) => UpdateIndexesAsync(null, cancellationToken);

    /// <summary>Con <paramref name="progress"/>, cuenta lo que va diciendo arduino-cli (<see cref="ManagerPlans"/>).</summary>
    public Task<CliOutcome> UpdateIndexesAsync(IOperationReporter? progress, CancellationToken cancellationToken = default) => Change(["update"], "Índices de placas y bibliotecas al día", progress, cancellationToken);

    /// <summary>Instala una plataforma en esa versión (<c>core install esp32:esp32@3.3.12</c>), o la última sin versión.</summary>
    public Task<CliOutcome> InstallPlatformAsync(string id, string? version, CancellationToken cancellationToken = default) => InstallPlatformAsync(id, version, null, cancellationToken);

    public Task<CliOutcome> InstallPlatformAsync(string id, string? version, IOperationReporter? progress, CancellationToken cancellationToken = default) =>
        Change(["core", "install", Spec(id, version)], $"Instalada {Spec(id, version)}", progress, cancellationToken);

    public Task<CliOutcome> UninstallPlatformAsync(string id, CancellationToken cancellationToken = default) => UninstallPlatformAsync(id, null, cancellationToken);

    public Task<CliOutcome> UninstallPlatformAsync(string id, IOperationReporter? progress, CancellationToken cancellationToken = default) =>
        Change(["core", "uninstall", id], $"Quitada {id}", progress, cancellationToken);

    /// <summary>Instala una biblioteca en esa versión (<c>lib install RF24@1.6.2</c>) con sus dependencias.</summary>
    public Task<CliOutcome> InstallLibraryAsync(string name, string? version, CancellationToken cancellationToken = default) => InstallLibraryAsync(name, version, null, cancellationToken);

    public Task<CliOutcome> InstallLibraryAsync(string name, string? version, IOperationReporter? progress, CancellationToken cancellationToken = default) =>
        Change(["lib", "install", Spec(name, version)], $"Instalada {Spec(name, version)}", progress, cancellationToken);

    public Task<CliOutcome> UninstallLibraryAsync(string name, CancellationToken cancellationToken = default) => UninstallLibraryAsync(name, null, cancellationToken);

    public Task<CliOutcome> UninstallLibraryAsync(string name, IOperationReporter? progress, CancellationToken cancellationToken = default) =>
        Change(["lib", "uninstall", name], $"Quitada {name}", progress, cancellationToken);

    /// <summary>«nombre@versión», o el nombre solo si no hay versión.</summary>
    public static string Spec(string name, string? version) => string.IsNullOrWhiteSpace(version) ? name : $"{name}@{version.Trim()}";

    private async Task<CliOutcome> Change(string[] arguments, string done, IOperationReporter? progress, CancellationToken cancellationToken)
    {
        var (stdout, stderr, exit) = progress is null
            ? await RunAsync(arguments, cancellationToken).ConfigureAwait(false)
            : await RunStreamingAsync(arguments, new InstallFollower(progress).Line, cancellationToken).ConfigureAwait(false);
        string log = (stdout + stderr).Trim();
        if (exit is null) return new CliOutcome(false, $"arduino-cli no terminó en {Timeout.TotalMinutes:0} min", log);
        if (exit == 0)
        {
            // El daemon cargó plataformas y bibliotecas al iniciar su instancia: tras instalar o quitar, uno nuevo en la próxima compilación.
            if (OperatingSystem.IsWindows()) ArduinoDaemon.CloseAll();
            if (arguments[0] is "core" or "lib") MarkPackagesChanged();
            return new CliOutcome(true, done, log);
        }
        string why = CompileReport.FirstErrorLine(stderr) ?? (stderr.Trim() is { Length: > 0 } e ? e : $"arduino-cli salió con {exit}");
        return new CliOutcome(false, why, log);
    }

    /// <summary>
    /// Lo que dice una línea de arduino-cli al descargar, instalar o quitar, para la barra: la fase («Downloading…», «Installing…»), el
    /// porcentaje («45.20 MiB / 321.75 MiB 14.05%») o el tamaño bajado sobre el total; <c>Phase</c> y <c>Fraction</c> nulos si la línea
    /// no dice nada de eso. shortcut: el formato de las líneas de arduino-cli no se verificó con una descarga real (la de 2 GB del ESP32
    /// cambia la caché de paquetes de todas las sesiones): se reconoce por palabras y por el «%» o «a MiB / b MiB».
    /// </summary>
    public static (string? Phase, double? Fraction) ParseInstallLine(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        string? phase = line.Contains("download", StringComparison.OrdinalIgnoreCase) || line.Contains("descarg", StringComparison.OrdinalIgnoreCase) ? "gestor.descargar"
            : line.Contains("install", StringComparison.OrdinalIgnoreCase) || line.Contains("configur", StringComparison.OrdinalIgnoreCase) || line.Contains("extract", StringComparison.OrdinalIgnoreCase) ? "gestor.instalar"
            : null;
        double? fraction = null;
        if (InstallPercent().Match(line) is { Success: true } p && double.TryParse(p.Groups[1].Value.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double percent))
            fraction = Math.Clamp(percent / 100, 0, 1);
        else if (InstallSizes().Match(line) is { Success: true } s && Bytes(s.Groups[1].Value, s.Groups[2].Value) is { } got && Bytes(s.Groups[3].Value, s.Groups[4].Value) is { } total and > 0)
            fraction = Math.Clamp(got / total, 0, 1);
        // «downloaded» o «installed» a secas: esa fase acabó.
        else if (Regex.IsMatch(line, @"\b(downloaded|installed|descargad[oa]|instalad[oa])\b", RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1))) fraction = 1;
        return (phase, fraction);
    }

    private static double? Bytes(string number, string unit) =>
        double.TryParse(number.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double v)
            ? v * (unit.ToUpperInvariant() switch { "KIB" or "KB" => 1024.0, "MIB" or "MB" => 1048576.0, "GIB" or "GB" => 1073741824.0, _ => 1.0 })
            : null;

    /// <summary>
    /// Lleva las líneas de un «core install» o «lib install» a la barra. arduino-cli baja e instala varios paquetes seguidos, cada uno de 0
    /// a 100 %, sin decir cuántos son: cada paquete acabado deja hecha la mitad de lo que faltaba de la fase (½, ¾, ⅞…), así el primero
    /// (que suele ser pequeño) no llena la fase y la barra sigue avanzando con los siguientes. shortcut: sin el total de paquetes ni sus
    /// tamaños; si arduino-cli los diera, repartir la fase por bytes.
    /// </summary>
    public sealed class InstallFollower(IOperationReporter progress)
    {
        private string? _phase;
        private int _done;
        private double _last;

        public void Line(string line)
        {
            ArgumentNullException.ThrowIfNull(line);
            string text = line.Trim();
            if (text.Length == 0) return;
            var (phase, fraction) = ParseInstallLine(text);
            if (phase is not null && phase != _phase)
            {
                (_phase, _done, _last) = (phase, 0, 0);
                progress.Phase(phase);
            }

            if (fraction is { } f)
            {
                // Bajó el porcentaje sin un «downloaded» antes: empezó otro paquete.
                if (f < _last) _done++;
                _last = f;
                progress.Advance(1 - Math.Pow(0.5, _done) * (1 - f / 2));
                if (f >= 1) (_done, _last) = (_done + 1, 0);
            }

            progress.Detail(text.Length > 90 ? text[..90] : text);
        }
    }

    [GeneratedRegex(@"(\d{1,3}(?:[.,]\d+)?)\s*%")]
    private static partial Regex InstallPercent();

    [GeneratedRegex(@"(\d+(?:[.,]\d+)?)\s*(KiB|MiB|GiB|KB|MB|GB|B)\s*/\s*(\d+(?:[.,]\d+)?)\s*(KiB|MiB|GiB|KB|MB|GB|B)", RegexOptions.IgnoreCase)]
    private static partial Regex InstallSizes();

    /// <summary>Lanza arduino-cli y entrega cada línea (también las que acaban en «\r», como las barras de descarga) a <paramref name="onLine"/> según llega.</summary>
    private async Task<(string Stdout, string Stderr, int? Exit)> RunStreamingAsync(string[] arguments, Action<string> onLine, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo(Executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (string a in ConfigFile is null ? arguments : ["--config-file", ConfigFile, .. arguments]) start.ArgumentList.Add(a);
        using var temp = ProcessTemp.Give(start, "cli");
        using var process = Process.Start(start) ?? throw new InvalidOperationException("No se pudo lanzar arduino-cli.");
        temp.Process = process;
        if (OperatingSystem.IsWindows()) Job.TryAssign(process);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(Timeout);
        async Task<string> Pump(StreamReader reader)
        {
            var text = new StringBuilder();
            while (await reader.ReadLineAsync(timeout.Token).ConfigureAwait(false) is { } line)
            {
                text.AppendLine(line);
                onLine(line);
            }

            return text.ToString();
        }

        var stdout = Pump(process.StandardOutput);
        var stderr = Pump(process.StandardError);
        try
        {
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            return (await stdout.ConfigureAwait(false), await stderr.ConfigureAwait(false), process.ExitCode);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            if (cancellationToken.IsCancellationRequested) throw;
            return ("", "", null);
        }
    }

    /// <summary>
    /// Fija las versiones del proyecto: compila con <c>--dump-profile</c> y escribe en <c>sketch.yaml</c> el perfil con la
    /// plataforma y las bibliotecas que de verdad usó (y la placa por omisión). Devuelve el perfil, o null si no compiló.
    /// </summary>
    public Task<(SketchProfile? Profile, CompileReport Report)> PinVersionsAsync(string sketch, string fqbn, CancellationToken cancellationToken = default) =>
        PinVersionsAsync(sketch, fqbn, null, cancellationToken);

    /// <summary>Con <paramref name="progress"/>, cuenta las fases de la compilación (<see cref="CompilePlans"/>).</summary>
    public async Task<(SketchProfile? Profile, CompileReport Report)> PinVersionsAsync(string sketch, string fqbn, IOperationReporter? progress, CancellationToken cancellationToken = default)
    {
        string folder = SketchFolder(sketch);
        var (report, _) = await CompileAsync(folder, fqbn, true, progress, cancellationToken).ConfigureAwait(false);
        if (!report.Success) return (null, report);
        var profile = SketchYaml.FromBuild(ProfileName(fqbn), fqbn, report);
        SketchYaml.Load(folder).WithProfile(profile).Save(folder);
        return (profile, report);
    }

    /// <summary>El nombre del perfil de una placa: la última parte del FQBN («nodemcu-32s»), como <c>--dump-profile</c>.</summary>
    public static string ProfileName(string fqbn) => fqbn.Split(':') is { Length: >= 3 } parts ? parts[2] : fqbn.Replace(':', '-');
}
