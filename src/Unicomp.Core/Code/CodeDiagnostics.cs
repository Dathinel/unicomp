using System.Text.Json;

namespace Unicomp.Core.Code;

public enum DiagnosticSeverity
{
    Error,
    Warning,
    Information,
    Hint,
}

/// <summary>
/// Un problema en un archivo: del compilador (arduino-cli) o, en F2.3, del LSP. Línea y columna desde 0; sin fin, el subrayado
/// cubre la palabra que empieza en la columna. <see cref="Source"/> dice de dónde viene, para que cada fuente sustituya solo los suyos.
/// </summary>
public sealed record CodeDiagnostic(string File, TextPosition Start, TextPosition? End, DiagnosticSeverity Severity, string Message, string Source, string? Context = null);

/// <summary>Lo que ocupa el programa contra lo que cabe en la placa (§2.7): flash para el programa y RAM para las globales.</summary>
public sealed record SketchSize(long Program, long ProgramMax, long Data, long DataMax)
{
    public double ProgramFraction => ProgramMax > 0 ? (double)Program / ProgramMax : 0;

    public double DataFraction => DataMax > 0 ? (double)Data / DataMax : 0;

    /// <summary>Como el Arduino IDE: aviso desde el 75 % de la RAM (poca memoria para la pila) y error si algo pasa del máximo.</summary>
    public DiagnosticSeverity? Level => ProgramFraction > 1 || DataFraction > 1 ? DiagnosticSeverity.Error
        : DataFraction >= 0.75 || ProgramFraction >= 0.9 ? DiagnosticSeverity.Warning : null;

    public string Describe() =>
        $"Programa: {Program:N0} B de {ProgramMax:N0} ({ProgramFraction:P0}). Globales: {Data:N0} B de {DataMax:N0} ({DataFraction:P0}), quedan {Math.Max(0, DataMax - Data):N0} B para las locales.";
}

/// <summary>
/// El informe de <c>arduino-cli compile --format json</c> (1.x): éxito, la carpeta de compilación, los diagnósticos que
/// arduino-cli ya saca de GCC (<c>builder_result.diagnostics</c>, con archivo, línea y columna del <c>.ino</c> original) y el
/// tamaño de las secciones contra la placa. No se pasa <c>-fdiagnostics-format=json</c> a GCC: el detector de bibliotecas de
/// arduino-cli 1.6 lee la salida de texto del preprocesador y entra en pánico con JSON (medido el 16-nov).
/// </summary>
public sealed record CompileReport(bool Success, string? BuildPath, IReadOnlyList<CodeDiagnostic> Diagnostics, SketchSize? Size, string CompilerOut, string CompilerErr, string? Error)
{
    /// <summary>Las bibliotecas que usó la compilación, con su versión y de dónde salieron (F2.5, para <c>sketch.yaml</c>).</summary>
    public IReadOnlyList<PackageVersion> Libraries { get; init; } = [];

    /// <summary>La plataforma con que se compiló (<c>esp32:esp32</c> 3.3.12) y la URL de su índice.</summary>
    public PackageVersion? Platform { get; init; }

    /// <summary>El perfil de <c>sketch.yaml</c> que escribió <c>--dump-profile</c>, si se pidió.</summary>
    public string? Profile { get; init; }

    public static CompileReport Parse(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return Failed("arduino-cli no devolvió nada");
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return Failed(json);
            bool ok = root.TryGetProperty("success", out var s) && s.ValueKind == JsonValueKind.True;
            var result = root.TryGetProperty("builder_result", out var b) && b.ValueKind == JsonValueKind.Object ? b : default;
            string? buildPath = Text(result, "build_path") is { Length: > 0 } p ? p : null;
            var diagnostics = new List<CodeDiagnostic>();
            if (result.ValueKind == JsonValueKind.Object && result.TryGetProperty("diagnostics", out var list) && list.ValueKind == JsonValueKind.Array)
            {
                foreach (var d in list.EnumerateArray())
                {
                    if (Text(d, "file") is not { Length: > 0 } file) continue;
                    int line = Number(d, "line"), column = Number(d, "column");
                    string message = Text(d, "message") ?? "";
                    // GCC repite la línea con «^» debajo: para el subrayado y la lista basta la primera.
                    int cut = message.IndexOf('\n', StringComparison.Ordinal);
                    string context = d.TryGetProperty("context", out var ctx) && ctx.ValueKind == JsonValueKind.Array
                        ? string.Join(" ", ctx.EnumerateArray().Select(c => Text(c, "message")).OfType<string>()) : "";
                    diagnostics.Add(new CodeDiagnostic(file, new TextPosition(Math.Max(0, line - 1), Math.Max(0, column - 1)), null, Severity(Text(d, "severity")),
                        cut < 0 ? message : message[..cut], "arduino-cli", context.Length > 0 ? context : null));
                }
            }

            SketchSize? size = null;
            if (result.ValueKind == JsonValueKind.Object && result.TryGetProperty("executable_sections_size", out var sections) && sections.ValueKind == JsonValueKind.Array)
            {
                long text = 0, textMax = 0, data = 0, dataMax = 0;
                foreach (var sec in sections.EnumerateArray())
                {
                    string? name = Text(sec, "name");
                    long size1 = Long(sec, "size"), max = Long(sec, "max_size");
                    if (name == "text") (text, textMax) = (size1, max);
                    else if (name == "data") (data, dataMax) = (size1, max);
                }

                if (textMax > 0) size = new SketchSize(text, textMax, data, dataMax);
            }

            string compilerErr = Text(root, "compiler_err") ?? "";
            string? error = Text(root, "error") is { Length: > 0 } e ? e : null;
            if (!ok && error is null) error = diagnostics.FirstOrDefault(d => d.Severity == DiagnosticSeverity.Error)?.Message ?? FirstErrorLine(compilerErr);
            var libraries = new List<PackageVersion>();
            if (result.ValueKind == JsonValueKind.Object && result.TryGetProperty("used_libraries", out var used) && used.ValueKind == JsonValueKind.Array)
                foreach (var l in used.EnumerateArray())
                    if (Text(l, "name") is { Length: > 0 } n) libraries.Add(new PackageVersion(n, Text(l, "version") ?? "", Text(l, "location"), Text(l, "install_dir")));
            PackageVersion? platform = result.ValueKind == JsonValueKind.Object && result.TryGetProperty("build_platform", out var bp) && Text(bp, "id") is { Length: > 0 } pid
                ? new PackageVersion(pid, Text(bp, "version") ?? "", null, Text(bp, "install_dir"), Text(bp, "package_url")) : null;
            return new CompileReport(ok, buildPath, diagnostics, size, Text(root, "compiler_out") ?? "", compilerErr, error)
            {
                Libraries = libraries,
                Platform = platform,
                Profile = Text(root, "profile_out") is { Length: > 0 } prof ? prof : null,
            };
        }
        catch (JsonException)
        {
            return Failed(json);
        }
    }

    private static CompileReport Failed(string message) => new(false, null, [], null, "", message, message.Length > 300 ? message[..300] + "…" : message);

    private static DiagnosticSeverity Severity(string? text) => text?.ToUpperInvariant() switch
    {
        "WARNING" => DiagnosticSeverity.Warning,
        "NOTE" or "INFO" => DiagnosticSeverity.Information,
        _ => DiagnosticSeverity.Error,
    };

    private static string? Text(JsonElement e, string key) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static int Number(JsonElement e, string key) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int n) ? n : 0;

    private static long Long(JsonElement e, string key) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out long n) ? n : 0;

    /// <summary>La primera línea con «error» (cuando arduino-cli falla antes de compilar: placa sin instalar, biblioteca que falta).</summary>
    public static string? FirstErrorLine(string text) =>
        text.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Contains("error", StringComparison.OrdinalIgnoreCase)) is { } line
            ? line.Length > 300 ? line[..300] + "…" : line
            : null;
}
