using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Rodaje.Packages;

namespace Unicomp.Core.Agent;

/// <summary>Fallo de una orden con su código del esquema (docs\api-agentes.md §3); el mensaje va en español.</summary>
public sealed class AgentException(string code, string message, Action<Utf8JsonWriter>? detail = null) : Exception(message)
{
    public string Code { get; } = code;
    public Action<Utf8JsonWriter>? Detail { get; } = detail;

    public static AgentException Path(string reason, string path) =>
        new("path_not_allowed", $"Ruta no permitida ({reason}): {path}", w => w.WriteString("reason", reason));

    public static AgentException NotFound(string kind, string what) =>
        new("not_found", $"No existe: {what}", w => w.WriteString("kind", kind));
}

/// <summary>
/// Qué archivos puede tocar un agente: solo dentro de las carpetas autorizadas, con la extensión de la orden, sin salir por
/// enlaces ni uniones, y nunca en las carpetas vedadas (datos de la app, la del exe) ni en un <c>.git</c>.
/// </summary>
public sealed class AgentPolicy(IEnumerable<string> folders, IEnumerable<string>? forbidden = null)
{
    // Una carpeta relativa dependería de la carpeta de trabajo del proceso: no autoriza nada.
    private readonly string[] _folders = [.. folders.Where(f => !string.IsNullOrWhiteSpace(f) && System.IO.Path.IsPathFullyQualified(f)).Select(Normalize)];
    private readonly string[] _forbidden = [.. (forbidden ?? []).Select(Normalize)];

    public IReadOnlyList<string> Folders => _folders;
    internal Action? BeforeMove { get; set; }

    // Propio y no SafePaths.IsInside: la raíz de una unidad («D:\») ya acaba en barra.
    private static bool Inside(string full, string folder) => full.StartsWith(folder.EndsWith('\\') ? folder : folder + '\\', StringComparison.OrdinalIgnoreCase);

    private static string Normalize(string folder) => System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(folder));

    /// <summary>La ruta completa si se permite; si no, <c>path_not_allowed</c> con el motivo.</summary>
    public string Resolve(string path, params string[] extensions)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (path.Length == 0 || path.Contains('\0', StringComparison.Ordinal)) throw AgentException.Path("outside", path);
        string slashed = path.Replace('/', '\\');
        if (slashed.StartsWith(@"\\?\", StringComparison.Ordinal) || slashed.StartsWith(@"\\.\", StringComparison.Ordinal)) throw AgentException.Path("device", path);
        if (slashed.StartsWith(@"\\", StringComparison.Ordinal)) throw AgentException.Path("unc", path);
        // Solo «X:\…»: una ruta relativa dependería de la carpeta de trabajo de quien lanzó el proceso.
        if (slashed.Length < 3 || !char.IsAsciiLetter(slashed[0]) || slashed[1] != ':' || slashed[2] != '\\') throw AgentException.Path("outside", path);
        // Otro «:» es un flujo alternativo de NTFS (a.svg:oculto).
        if (slashed.IndexOf(':', 2) >= 0) throw AgentException.Path("device", path);
        foreach (string segment in slashed[3..].Split('\\', StringSplitOptions.RemoveEmptyEntries))
        {
            // GetFullPath quita el punto y el espacio finales: «x.svg.» acabaría siendo otro archivo.
            if (segment is "." or "..") continue;
            if (segment[^1] is '.' or ' ' || SafePaths.IsReservedName(segment)) throw AgentException.Path("device", path);
        }

        string full = System.IO.Path.GetFullPath(slashed);
        string? root = _folders.FirstOrDefault(f => Inside(full, f));
        if (root is null) throw AgentException.Path("outside", path);
        if (_forbidden.Any(f => full.Equals(f, StringComparison.OrdinalIgnoreCase) || Inside(full, f))) throw AgentException.Path("denied", path);
        string[] below = full[root.Length..].TrimStart('\\').Split('\\');
        // «~»: un nombre corto 8.3 (VEDADA~1) llegaría a una carpeta vedada sin que el texto coincida.
        if (below.Any(s => s.Equals(".git", StringComparison.OrdinalIgnoreCase) || LooksShortName(s))) throw AgentException.Path("denied", path);
        if (extensions.Length > 0 && !extensions.Contains(System.IO.Path.GetExtension(full), StringComparer.OrdinalIgnoreCase)) throw AgentException.Path("extension", path);
        CheckReparse(root, below, path);
        return full;
    }

    // Un nombre corto 8.3 cabe en 12 caracteres y lleva «~» seguido de una cifra (VEDADA~1): «práctica~final» no lo es.
    private static bool LooksShortName(string segment)
    {
        int at = segment.IndexOf('~', StringComparison.Ordinal);
        return segment.Length <= 12 && at >= 0 && at + 1 < segment.Length && char.IsAsciiDigit(segment[at + 1]);
    }

    // La carpeta autorizada vale tal cual la eligió la persona; por debajo, un enlace o una unión podría sacar la escritura fuera.
    private static void CheckReparse(string root, string[] below, string path)
    {
        string current = root;
        foreach (string segment in below)
        {
            current = System.IO.Path.Combine(current, segment);
            FileAttributes attributes;
            try
            {
                attributes = File.GetAttributes(current);
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                return;
            }

            if (attributes.HasFlag(FileAttributes.ReparsePoint)) throw AgentException.Path("reparse", path);
        }
    }

    /// <summary>Escribe entero o no escribe: archivo nuevo con CreateNew; sobre uno que existe, temporal al lado y cambio de nombre.</summary>
    public void Write(string fullPath, ReadOnlySpan<byte> content, bool overwrite)
    {
        string full = Resolve(fullPath);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
        if (!File.Exists(full))
        {
            using var created = new FileStream(full, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            created.Write(content);
            return;
        }

        if (!overwrite) throw new AgentException("confirmation_required", $"Ya existe {full}.");
        string temporary = full + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        try
        {
            Resolve(fullPath);
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(content);
            }

            BeforeMove?.Invoke();
            // Entre la comprobación y la escritura alguien pudo cambiar el destino por una unión.
            Resolve(fullPath);
            File.Move(temporary, full, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}

/// <summary>Registro de llamadas: una línea JSON por llamada en <c>registro-AAAAMMDD.jsonl</c>, también las rechazadas. Guarda 30 días.</summary>
public sealed class AgentLog(string directory, TimeProvider? time = null)
{
    private const int LongText = 200;
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly Lock _gate = new();
    private bool _pruned;

    public string Directory { get; } = directory;

    private string FileOf(DateTimeOffset now) => Path.Combine(Directory, $"registro-{now:yyyyMMdd}.jsonl");

    /// <summary>Comprueba que hoy se puede escribir, antes de ejecutar una orden que cambia algo: sin rastro no se actúa.</summary>
    public void EnsureWritable()
    {
        try
        {
            lock (_gate)
            {
                System.IO.Directory.CreateDirectory(Directory);
                using var probe = OpenForAppend();
                Prune();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new AgentException("log_failed", "No se puede escribir el registro de llamadas: la orden no se ejecuta.");
        }
    }

    private const int MaxArgsBytes = 16 * 1024;

    // La app con la puerta y un --cli pueden escribir el mismo día: un escritor a la vez, con una espera corta, para no pisarse la línea.
    private FileStream OpenForAppend()
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                return new FileStream(FileOf(_time.GetLocalNow()), FileMode.Append, FileAccess.Write, FileShare.Read);
            }
            catch (IOException) when (attempt < 50)
            {
                Thread.Sleep(10);
            }
        }
    }

    public void Append(string origin, string order, JsonElement args, bool dryRun, string code, long milliseconds)
    {
        // Un texto con UTF-16 mal formado (un sustituto suelto) no se puede leer: la línea se escribe igual, sin los argumentos.
        var redacted = new System.Buffers.ArrayBufferWriter<byte>();
        try
        {
            using var r = new Utf8JsonWriter(redacted);
            Redact(r, args, null);
        }
        catch (InvalidOperationException)
        {
            redacted.ResetWrittenCount();
        }

        var buffer = new System.Buffers.ArrayBufferWriter<byte>();
        using (var w = new Utf8JsonWriter(buffer))
        {
            DateTimeOffset now = _time.GetLocalNow();
            w.WriteStartObject();
            w.WriteString("t", now.ToString("O", System.Globalization.CultureInfo.InvariantCulture));
            w.WriteString("origin", origin);
            w.WriteString("op", order.Length > LongText ? order[..LongText] : order);
            w.WritePropertyName("args");
            if (redacted.WrittenCount is > 0 and <= MaxArgsBytes) w.WriteRawValue(redacted.WrittenSpan, skipInputValidation: true);
            else if (redacted.WrittenCount == 0) w.WriteStringValue("ilegible");
            else
            {
                // Demasiado largo para el registro: queda su tamaño y su huella, como los textos largos.
                w.WriteStartObject();
                w.WriteNumber("len", redacted.WrittenCount);
                w.WriteString("sha256", Convert.ToHexStringLower(SHA256.HashData(redacted.WrittenSpan)));
                w.WriteEndObject();
            }
            w.WriteBoolean("dryRun", dryRun);
            w.WriteString("code", code);
            w.WriteNumber("ms", milliseconds);
            w.WriteEndObject();
        }

        lock (_gate)
        {
            System.IO.Directory.CreateDirectory(Directory);
            using var stream = OpenForAppend();
            stream.Write(buffer.WrittenSpan);
            stream.WriteByte((byte)'\n');
        }
    }

    // Los textos largos (notas, lotes) quedan como longitud y huella; un token nunca se escribe.
    private static void Redact(Utf8JsonWriter w, JsonElement value, string? name)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
                w.WriteStartObject();
                foreach (JsonProperty p in value.EnumerateObject())
                {
                    w.WritePropertyName(p.Name);
                    Redact(w, p.Value, p.Name);
                }

                w.WriteEndObject();
                break;
            case JsonValueKind.Array:
                w.WriteStartArray();
                foreach (JsonElement item in value.EnumerateArray()) Redact(w, item, null);
                w.WriteEndArray();
                break;
            case JsonValueKind.String when name is "token":
                w.WriteStringValue("***");
                break;
            case JsonValueKind.String when value.GetString() is { Length: > LongText } text:
                w.WriteStartObject();
                w.WriteNumber("len", text.Length);
                w.WriteString("sha256", Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text))));
                w.WriteEndObject();
                break;
            case JsonValueKind.Undefined:
                w.WriteNullValue();
                break;
            default:
                value.WriteTo(w);
                break;
        }
    }

    private void Prune()
    {
        if (_pruned) return;
        _pruned = true;
        string limit = $"registro-{_time.GetLocalNow().AddDays(-30):yyyyMMdd}.jsonl";
        foreach (string file in System.IO.Directory.EnumerateFiles(Directory, "registro-????????.jsonl"))
        {
            if (string.CompareOrdinal(Path.GetFileName(file), limit) < 0) File.Delete(file);
        }
    }
}
