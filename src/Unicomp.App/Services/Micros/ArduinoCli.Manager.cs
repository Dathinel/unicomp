using Unicomp.Core.Code;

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
    public Task<CliOutcome> UpdateIndexesAsync(CancellationToken cancellationToken = default) => Change(["update"], "Índices de placas y bibliotecas al día", cancellationToken);

    /// <summary>Instala una plataforma en esa versión (<c>core install esp32:esp32@3.3.12</c>), o la última sin versión.</summary>
    public Task<CliOutcome> InstallPlatformAsync(string id, string? version, CancellationToken cancellationToken = default) =>
        Change(["core", "install", Spec(id, version)], $"Instalada {Spec(id, version)}", cancellationToken);

    public Task<CliOutcome> UninstallPlatformAsync(string id, CancellationToken cancellationToken = default) =>
        Change(["core", "uninstall", id], $"Quitada {id}", cancellationToken);

    /// <summary>Instala una biblioteca en esa versión (<c>lib install RF24@1.6.2</c>) con sus dependencias.</summary>
    public Task<CliOutcome> InstallLibraryAsync(string name, string? version, CancellationToken cancellationToken = default) =>
        Change(["lib", "install", Spec(name, version)], $"Instalada {Spec(name, version)}", cancellationToken);

    public Task<CliOutcome> UninstallLibraryAsync(string name, CancellationToken cancellationToken = default) =>
        Change(["lib", "uninstall", name], $"Quitada {name}", cancellationToken);

    /// <summary>«nombre@versión», o el nombre solo si no hay versión.</summary>
    public static string Spec(string name, string? version) => string.IsNullOrWhiteSpace(version) ? name : $"{name}@{version.Trim()}";

    private async Task<CliOutcome> Change(string[] arguments, string done, CancellationToken cancellationToken)
    {
        var (stdout, stderr, exit) = await RunAsync(arguments, cancellationToken).ConfigureAwait(false);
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
    /// Fija las versiones del proyecto: compila con <c>--dump-profile</c> y escribe en <c>sketch.yaml</c> el perfil con la
    /// plataforma y las bibliotecas que de verdad usó (y la placa por omisión). Devuelve el perfil, o null si no compiló.
    /// </summary>
    public async Task<(SketchProfile? Profile, CompileReport Report)> PinVersionsAsync(string sketch, string fqbn, CancellationToken cancellationToken = default)
    {
        string folder = SketchFolder(sketch);
        var (report, _) = await CompileAsync(folder, fqbn, true, cancellationToken).ConfigureAwait(false);
        if (!report.Success) return (null, report);
        var profile = SketchYaml.FromBuild(ProfileName(fqbn), fqbn, report);
        SketchYaml.Load(folder).WithProfile(profile).Save(folder);
        return (profile, report);
    }

    /// <summary>El nombre del perfil de una placa: la última parte del FQBN («nodemcu-32s»), como <c>--dump-profile</c>.</summary>
    public static string ProfileName(string fqbn) => fqbn.Split(':') is { Length: >= 3 } parts ? parts[2] : fqbn.Replace(':', '-');
}
