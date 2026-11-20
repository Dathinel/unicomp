using System.Globalization;
using System.Text;

namespace Unicomp.Core.Code.MicroPython;

/// <summary>Una entrada del sistema de archivos del micro.</summary>
public sealed record MicroFile(string Name, bool IsDirectory, long Size);

/// <summary>
/// Los archivos de la flash del micro por el REPL en crudo (el panel «Archivos del micro», diseno-micros-fisica.md §3.4): listar,
/// subir, bajar, borrar, crear carpetas y ejecutar. Cada operación es un programa corto de MicroPython mandado con
/// <see cref="RawRepl"/>, como hacen <c>mpremote</c> y Thonny; los datos van en base64 (subir) y en hexadecimal (bajar).
/// </summary>
public sealed class ReplFiles(RawRepl repl)
{
    /// <summary>Datos por programa al subir: lo que cabe en el compilador del ESP32 sin apretar el montón (1 KiB en base64 ≈ 1,4 KB de texto).</summary>
    public int UploadChunk { get; set; } = 1024;

    /// <summary>Bytes por lectura al bajar.</summary>
    public int DownloadChunk { get; set; } = 512;

    private static string Quote(string text) =>
        "'" + text.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("'", "\\'", StringComparison.Ordinal).Replace("\n", "\\n", StringComparison.Ordinal).Replace("\r", "\\r", StringComparison.Ordinal) + "'";

    private ReplResult Run(string code)
    {
        var result = repl.Execute(code);
        if (!result.Ok) throw new ReplException(Summary(result.Error));
        return result;
    }

    /// <summary>La última línea del traceback («OSError: [Errno 2] ENOENT»), que es lo que le sirve a quien lo lee.</summary>
    public static string Summary(string error)
    {
        string[] lines = error.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return lines.Length == 0 ? "error sin texto" : lines[^1];
    }

    public IReadOnlyList<MicroFile> List(string path = "/")
    {
        var result = Run($"import os\nfor e in os.ilistdir({Quote(path)}):\n    print('%d\\t%d\\t%s' % ((e[1] & 0x4000) != 0, e[3] if len(e) > 3 else -1, e[0]))");
        var files = new List<MicroFile>();
        foreach (string line in result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            string[] parts = line.TrimEnd('\r').Split('\t', 3);
            if (parts.Length == 3 && long.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out long size))
                files.Add(new MicroFile(parts[2], parts[0] == "1", size));
        }

        return [.. files.OrderByDescending(f => f.IsDirectory).ThenBy(f => f.Name, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>Sube un archivo (se crea o se sustituye); el avance va de 0 a 1.</summary>
    public void Put(string path, ReadOnlySpan<byte> data, Action<double>? progress = null)
    {
        Run($"f = open({Quote(path)}, 'wb')\nimport binascii\nw = f.write\na = binascii.a2b_base64");
        try
        {
            for (int offset = 0; offset < data.Length; offset += UploadChunk)
            {
                var part = data.Slice(offset, Math.Min(UploadChunk, data.Length - offset));
                Run($"w(a('{Convert.ToBase64String(part)}'))");
                progress?.Invoke((double)(offset + part.Length) / data.Length);
            }
        }
        catch
        {
            try { repl.Execute("f.close()"); } catch (ReplException) { }
            throw;
        }

        Run("f.close()");
        progress?.Invoke(1);
    }

    public void Put(string path, string text, Action<double>? progress = null) => Put(path, Encoding.UTF8.GetBytes(text), progress);

    /// <summary>Baja un archivo entero.</summary>
    public byte[] Get(string path, Action<double>? progress = null)
    {
        long size = 0;
        string dir = path.Contains('/', StringComparison.Ordinal) ? path[..path.LastIndexOf('/')] : "";
        string name = path[(path.LastIndexOf('/') + 1)..];
        foreach (var f in List(dir.Length == 0 ? "/" : dir))
            if (f.Name == name) size = f.Size;
        var result = Run($"import binascii\nf = open({Quote(path)}, 'rb')\nwhile True:\n    b = f.read({DownloadChunk})\n    if not b: break\n    print(binascii.hexlify(b).decode())\nf.close()");
        var bytes = new List<byte>();
        foreach (string line in result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            string hex = line.TrimEnd('\r');
            if (hex.Length % 2 == 0 && hex.All(Uri.IsHexDigit)) bytes.AddRange(Convert.FromHexString(hex));
            progress?.Invoke(size > 0 ? Math.Min(1.0, (double)bytes.Count / size) : 0);
        }

        progress?.Invoke(1);
        return [.. bytes];
    }

    public string GetText(string path) => Encoding.UTF8.GetString(Get(path));

    public void Delete(string path) => Run($"import os\nos.remove({Quote(path)})");

    public void MakeDirectory(string path) => Run($"import os\nos.mkdir({Quote(path)})");

    public void RemoveDirectory(string path) => Run($"import os\nos.rmdir({Quote(path)})");

    /// <summary>Borra una carpeta con todo lo que lleva dentro.</summary>
    public void DeleteTree(string path)
    {
        foreach (var f in List(path))
        {
            string child = path.TrimEnd('/') + "/" + f.Name;
            if (f.IsDirectory) DeleteTree(child);
            else Delete(child);
        }

        RemoveDirectory(path);
    }

    /// <summary>Corre un programa sin guardarlo en la flash (F5, «Ejecutar el archivo abierto»); espera a que acabe.</summary>
    public ReplResult RunProgram(string code, Action<string>? output) => repl.Execute(code, output);
}
