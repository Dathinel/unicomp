using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Unicomp.Core.Catalog;

namespace Unicomp.App.Services.Micros;

/// <summary>Lo que dejó una compilación (F1.7): la imagen unida de 4 MiB, o el error tal como lo dio el compilador.</summary>
public sealed record FirmwareBuild(bool Ok, string? Image, string Message, string Log, TimeSpan Elapsed, bool Cached);

/// <summary>
/// Compila un sketch de Arduino con el <c>arduino-cli</c> que haya en el equipo (diseno-micros-fisica.md §3.3; el del Arduino IDE,
/// con sus núcleos y bibliotecas) y deja la imagen unida en una caché propia, por el contenido del sketch: si nada cambió no se
/// vuelve a compilar. No pasa <c>--output-dir</c>: con él, el núcleo del ESP32 copia sus binarios a <c>build\</c> dentro de la
/// carpeta del sketch; la imagen se lee de la carpeta de compilación que dice el JSON, la misma que usa el Arduino IDE para ese
/// sketch (así una compilación hecha en el IDE ya cuenta como caché).
/// </summary>
public sealed partial class ArduinoCli(string executable, string cacheFolder)
{
    /// <summary>Lo más que se espera a una compilación (en frío, con el ESP32, ~90 s en el equipo de Daniel).</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromMinutes(10);

    public string Executable { get; } = executable;

    /// <summary>
    /// El <c>arduino-cli.exe</c>: el de Preferencias (el exe o su carpeta), el del Arduino IDE instalado para todos o para el usuario,
    /// o el del PATH. Null si no hay ninguno.
    /// </summary>
    public static string? Find(string? preferred = null, string? programFiles = null, string? localAppData = null, string? path = null)
    {
        const string exe = "arduino-cli.exe";
        string ide = Path.Combine("Arduino IDE", "resources", "app", "lib", "backend", "resources", exe);
        programFiles ??= Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        localAppData ??= Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        path ??= Environment.GetEnvironmentVariable("PATH") ?? "";
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(preferred))
        {
            string p = preferred.Trim().Trim('"');
            candidates.Add(Directory.Exists(p) ? Path.Combine(p, exe) : p);
        }
        candidates.Add(Path.Combine(programFiles, ide));
        candidates.Add(Path.Combine(localAppData, "Programs", ide));
        candidates.AddRange(path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(d => Path.Combine(d.Trim('"'), exe)));
        return candidates.FirstOrDefault(File.Exists);
    }

    /// <summary>La placa de Arduino de cada ESP32 del catálogo (el NodeMCU-32S tiene la suya; los DevKit son el ESP32 genérico).</summary>
    public static string Fqbn(ComponentDefinition board)
    {
        ArgumentNullException.ThrowIfNull(board);
        return board.Id == "NodeMCU_32S" ? "esp32:esp32:nodemcu-32s" : "esp32:esp32:esp32";
    }

    /// <summary>La carpeta del sketch: la de un <c>.ino</c> o la carpeta misma (Arduino exige que se llamen igual).</summary>
    public static string SketchFolder(string sketch)
    {
        ArgumentException.ThrowIfNullOrEmpty(sketch);
        string full = Path.GetFullPath(sketch);
        return File.Exists(full) ? Path.GetDirectoryName(full)! : full.TrimEnd(Path.DirectorySeparatorChar);
    }

    /// <summary>
    /// La huella del sketch para la caché: la placa y el nombre y contenido de cada archivo fuente de la carpeta (sin <c>build\</c>
    /// ni ocultos), en orden. Las bibliotecas y el núcleo no entran: shortcut: cambiar una biblioteca instalada no invalida la caché,
    /// hasta que el IDE (F2) lleve <c>sketch.yaml</c> con sus versiones.
    /// </summary>
    public static string Fingerprint(string folder, string fqbn)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        sha.AppendData(Encoding.UTF8.GetBytes(fqbn + "\n"));
        foreach (string f in Sources(folder))
        {
            sha.AppendData(Encoding.UTF8.GetBytes(Path.GetRelativePath(folder, f).Replace('\\', '/') + "\n"));
            sha.AppendData(File.ReadAllBytes(f));
        }

        return Convert.ToHexStringLower(sha.GetHashAndReset())[..24];
    }

    /// <summary>Los fuentes del sketch: los de su carpeta y de <c>src\</c> (sin <c>build\</c> ni ocultos), en orden.</summary>
    private static IEnumerable<string> Sources(string folder) =>
        Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
            .Where(f => Path.GetRelativePath(folder, f).Split(Path.DirectorySeparatorChar) is var parts
                        && !parts.Any(p => p.StartsWith('.')) && !string.Equals(parts[0], "build", StringComparison.OrdinalIgnoreCase)
                        && (parts.Length == 1 || string.Equals(parts[0], "src", StringComparison.OrdinalIgnoreCase)))
            .Where(f => Path.GetExtension(f).ToLowerInvariant() is ".ino" or ".h" or ".hpp" or ".c" or ".cpp" or ".s" or ".csv" or ".txt" or ".yaml")
            .Order(StringComparer.Ordinal);

    /// <summary>
    /// La imagen que dejó la última compilación de ese sketch en el Arduino IDE (o en arduino-cli), si es para esa placa, sin
    /// propiedades a mano y más nueva que todos sus fuentes: la carpeta de compilación es la de arduino-cli,
    /// <c>%LOCALAPPDATA%\arduino\sketches\&lt;MD5 de la ruta del sketch&gt;</c>. Así el primer clic tras compilar en el IDE no compila otra vez.
    /// shortcut: supone la caché de compilación por omisión de arduino-cli (no lee su <c>build_cache.path</c>).
    /// </summary>
    public static string? IdeBuild(string folder, string fqbn, string? arduinoCache = null)
    {
        arduinoCache ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "arduino");
        string build = IdeBuildFolder(arduinoCache, folder);
        string merged = Path.Combine(build, Path.GetFileName(folder) + ".ino.merged.bin"), options = Path.Combine(build, "build.options.json");
        if (!File.Exists(merged) || !File.Exists(options) || new FileInfo(merged).Length != McuOpenOptions.FlashBytes) return null;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(options));
            string? Get(string key) => doc.RootElement.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            if (Get("fqbn") != fqbn || !string.Equals(Get("sketchLocation"), folder, StringComparison.OrdinalIgnoreCase) || !string.IsNullOrEmpty(Get("customBuildProperties")))
                return null;
        }
        catch (Exception e) when (e is JsonException or IOException)
        {
            return null;
        }

        DateTime built = File.GetLastWriteTimeUtc(merged);
        return Sources(folder).All(f => File.GetLastWriteTimeUtc(f) < built) ? merged : null;
    }

    /// <summary>La carpeta de compilación que arduino-cli da a un sketch: el MD5 de su ruta, en mayúsculas.</summary>
    public static string IdeBuildFolder(string arduinoCache, string folder)
    {
#pragma warning disable CA5351 // no protege nada: es como arduino-cli nombra la carpeta
        return Path.Combine(arduinoCache, "sketches", Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(folder))));
#pragma warning restore CA5351
    }

    /// <summary>La imagen ya compilada de ese sketch tal como está ahora, o null.</summary>
    public string? Cached(string sketch, string fqbn)
    {
        string image = ImagePath(SketchFolder(sketch), fqbn);
        return File.Exists(image) && new FileInfo(image).Length == McuOpenOptions.FlashBytes ? image : null;
    }

    private string ImagePath(string folder, string fqbn) => Path.Combine(cacheFolder, $"{Path.GetFileName(folder)}-{Fingerprint(folder, fqbn)}.bin");

    /// <summary>Compila (o toma de la caché) y devuelve la imagen unida; en el log va la salida del compilador tal cual.</summary>
    public async Task<FirmwareBuild> BuildAsync(string sketch, string fqbn, CancellationToken cancellationToken = default)
    {
        var clock = Stopwatch.StartNew();
        string folder = SketchFolder(sketch);
        string name = Path.GetFileName(folder);
        if (!File.Exists(Path.Combine(folder, name + ".ino")))
            return new FirmwareBuild(false, null, $"No está «{name}.ino» en «{folder}»", "", clock.Elapsed, false);
        if (Cached(folder, fqbn) is { } done)
            return new FirmwareBuild(true, done, $"«{name}» sin cambios: se usa la imagen ya compilada", "", clock.Elapsed, true);
        if (IdeBuild(folder, fqbn) is { } ide)
            return new FirmwareBuild(true, Keep(ide, folder, fqbn), $"«{name}» ya compilado en el Arduino IDE: se usa esa imagen", "", clock.Elapsed, true);

        var start = new ProcessStartInfo(Executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (string a in new[] { "compile", "--fqbn", fqbn, "--format", "json", folder }) start.ArgumentList.Add(a);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("No se pudo lanzar arduino-cli.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(Timeout);
        var stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
        var stderr = process.StandardError.ReadToEndAsync(timeout.Token);
        try
        {
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            if (cancellationToken.IsCancellationRequested) throw;
            return new FirmwareBuild(false, null, $"arduino-cli no terminó en {Timeout.TotalMinutes:0} min", "", clock.Elapsed, false);
        }

        string json = await stdout.ConfigureAwait(false), errors = await stderr.ConfigureAwait(false);
        var result = Parse(json, name);
        string log = (result.CompilerOut + result.CompilerErr + errors).Trim();
        if (!result.Success || result.MergedImage is not { } merged || !File.Exists(merged))
            return new FirmwareBuild(false, null, FirstError(result.CompilerErr + errors) ?? $"arduino-cli salió con {process.ExitCode}", log, clock.Elapsed, false);
        if (new FileInfo(merged).Length != McuOpenOptions.FlashBytes)
            return new FirmwareBuild(false, null, $"La imagen unida mide {new FileInfo(merged).Length} B y el micro emulado necesita 4 MiB (¿placa sin flash de 4 MB?)", log, clock.Elapsed, false);
        return new FirmwareBuild(true, Keep(merged, folder, fqbn), result.Size ?? "Compilado", log, clock.Elapsed, false);
    }

    /// <summary>Guarda la imagen en la caché por la huella del sketch; las viejas del mismo sketch se borran.</summary>
    private string Keep(string merged, string folder, string fqbn)
    {
        Directory.CreateDirectory(cacheFolder);
        string image = ImagePath(folder, fqbn);
        File.Copy(merged, image + ".tmp", overwrite: true);
        File.Move(image + ".tmp", image, overwrite: true);
        foreach (string old in Directory.EnumerateFiles(cacheFolder, Path.GetFileName(folder) + "-*.bin").Where(f => !string.Equals(f, image, StringComparison.OrdinalIgnoreCase)))
            try { File.Delete(old); } catch (IOException) { }
        return image;
    }

    /// <summary>Lo que importa del JSON de <c>arduino-cli compile --format json</c>.</summary>
    public readonly record struct CompileResult(bool Success, string? MergedImage, string CompilerOut, string CompilerErr, string? Size);

    public static CompileResult Parse(string json, string sketchName)
    {
        if (string.IsNullOrWhiteSpace(json)) return new CompileResult(false, null, "", "", null);
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return new CompileResult(false, null, json, "", null);
            string Text(string key) => root.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
            bool ok = root.TryGetProperty("success", out var s) && s.ValueKind == JsonValueKind.True;
            string? buildPath = root.TryGetProperty("builder_result", out var b) && b.ValueKind == JsonValueKind.Object
                && b.TryGetProperty("build_path", out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;
            string output = Text("compiler_out");
            string? size = output.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).TakeLast(2) is var last && last.Any() ? string.Join(" ", last) : null;
            return new CompileResult(ok, buildPath is null ? null : Path.Combine(buildPath, sketchName + ".ino.merged.bin"), output, Text("compiler_err"), size);
        }
        catch (JsonException)
        {
            return new CompileResult(false, null, json, "", null);
        }
    }

    /// <summary>
    /// La clave del softAP que levanta el sketch (<c>WiFi.softAP("red", "clave")</c>, o con una constante o un <c>#define</c> del
    /// mismo sketch), para que el PC entre en su red WPA2 (parche 0003 del módulo). Null si no la hay o no se puede saber.
    /// shortcut: lee el texto, no compila; una clave que se arma en tiempo de ejecución no se encuentra, y entonces el 3333 de un AP con
    /// clave no responde, hasta que el montaje la fije (§2.5).
    /// </summary>
    public static string? SoftApPassword(string sketchFolder)
    {
        if (!Directory.Exists(sketchFolder)) return null;
        string text = string.Join('\n', Directory.EnumerateFiles(sketchFolder)
            .Where(f => Path.GetExtension(f).ToLowerInvariant() is ".ino" or ".h" or ".hpp" or ".cpp")
            .Order(StringComparer.Ordinal).Select(File.ReadAllText));
        text = LineComment().Replace(text, "");
        if (SoftApCall().Match(text) is not { Success: true } call) return null;
        string argument = call.Groups["pass"].Value.Trim();
        string? value = Literal().Match(argument) is { Success: true } lit ? lit.Groups[1].Value
            : Identifier().IsMatch(argument) && Regex.Match(text, $@"(?:#define\s+{argument}\s+|\b{argument}\s*(?:\[\s*\])?\s*=\s*)""([^""\\]*)""", RegexOptions.None, TimeSpan.FromSeconds(1)) is { Success: true } def
                ? def.Groups[1].Value : null;
        return value is { Length: >= 8 and <= 63 } && value.All(c => c is >= ' ' and <= '~') ? value : null;
    }

    [GeneratedRegex(@"//[^\n]*")]
    private static partial Regex LineComment();

    [GeneratedRegex(@"WiFi\s*\.\s*softAP\s*\(\s*[^,()]+,\s*(?<pass>[^,()]+)\s*[,)]")]
    private static partial Regex SoftApCall();

    [GeneratedRegex(@"^""([^""\\]*)""$")]
    private static partial Regex Literal();

    [GeneratedRegex(@"^[A-Za-z_]\w*$")]
    private static partial Regex Identifier();

    /// <summary>La primera línea con «error» del compilador (la que el alumno tiene que leer), sin la ruta larga.</summary>
    public static string? FirstError(string text) =>
        text.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Contains("error", StringComparison.OrdinalIgnoreCase)) is { } line
            ? line.Length > 300 ? line[..300] + "…" : line
            : null;
}
