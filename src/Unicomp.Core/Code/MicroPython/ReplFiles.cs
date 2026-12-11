// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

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

    private ReplResult Run(string code, Action<string>? output = null)
    {
        var result = repl.Execute(code, output);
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

    /// <summary>
    /// Sube un archivo (se crea o se sustituye, con las carpetas que falten); el avance va de 0 a 1. Se escribe en un temporal
    /// (<c>.part</c>) que solo al final se renombra encima: un fallo o un Cancelar a medias no deja cortado el archivo de antes.
    /// </summary>
    public void Put(string path, ReadOnlySpan<byte> data, Action<double>? progress = null)
    {
        string temp = path + ".part";
        var parents = new List<string>();
        for (int slash = path.IndexOf('/', 1); slash > 0; slash = path.IndexOf('/', slash + 1)) parents.Add(Quote(path[..slash]));
        string mkdirs = parents.Count == 0 ? "" : $"for d in [{string.Join(", ", parents)}]:\n    try:\n        os.mkdir(d)\n    except OSError:\n        pass\n";
        Run($"import os, binascii\n{mkdirs}f = open({Quote(temp)}, 'wb')\nw = f.write\na = binascii.a2b_base64");
        try
        {
            for (int offset = 0; offset < data.Length; offset += UploadChunk)
            {
                var part = data.Slice(offset, Math.Min(UploadChunk, data.Length - offset));
                Run($"w(a('{Convert.ToBase64String(part)}'))");
                progress?.Invoke((double)(offset + part.Length) / data.Length);
            }

            Run($"f.close()\nos.rename({Quote(temp)}, {Quote(path)})");
        }
        catch (Exception e) when (e is ReplException or OperationCanceledException)
        {
            // Cancelado no deja hablar al micro: el .part se queda (el archivo de antes sigue entero) y lo pisa la próxima subida.
            if (!repl.Cancellation.IsCancellationRequested)
                try { repl.Execute($"f.close()\nos.remove({Quote(temp)})"); } catch (ReplException) { }
            throw;
        }

        progress?.Invoke(1);
    }

    public void Put(string path, string text, Action<double>? progress = null) => Put(path, Encoding.UTF8.GetBytes(text), progress);

    /// <summary>
    /// Baja un archivo entero; el avance va llegando con los datos. Cada trozo va en una línea «:hex» y al final «=total»: una línea
    /// dañada o una cuenta que no sale (un byte perdido) es un error, y lo que imprima de fondo el programa del micro no se mezcla.
    /// </summary>
    public byte[] Get(string path, Action<double>? progress = null)
    {
        // El tamaño es la última línea: antes puede colarse lo que imprima de fondo el programa del micro.
        string stat = Run($"import os\nprint(os.stat({Quote(path)})[6])").Output;
        string last = stat.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault() ?? "";
        if (!long.TryParse(last, NumberStyles.None, CultureInfo.InvariantCulture, out long size))
            throw new ReplException($"no llegó el tamaño de {path}");
        long seen = 0;
        var result = Run($"import binascii\nf = open({Quote(path)}, 'rb')\nn = 0\nwhile True:\n    b = f.read({DownloadChunk})\n    if not b: break\n    n += len(b)\n    print(':' + binascii.hexlify(b).decode())\nf.close()\nprint('=%d' % n)",
            text =>
            {
                seen += text.Length;
                // Cada byte son dos cifras hexadecimales (más «:» y el salto de línea de cada trozo).
                if (size > 0) progress?.Invoke(Math.Min(0.99, seen / (2.0 * size)));
            });
        var bytes = new List<byte>();
        long? total = null;
        foreach (string raw in result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            string line = raw.TrimEnd('\r');
            if (line.StartsWith(':'))
            {
                string hex = line[1..];
                if (hex.Length % 2 != 0 || !hex.All(char.IsAsciiHexDigit)) throw new ReplException($"Llegó una línea dañada al bajar {path}: «{(line.Length > 40 ? line[..40] + "…" : line)}».");
                bytes.AddRange(Convert.FromHexString(hex));
            }
            else if (line.StartsWith('=') && long.TryParse(line[1..], NumberStyles.Integer, CultureInfo.InvariantCulture, out long n)) total = n;
        }

        if (total != size || bytes.Count != size)
            throw new ReplException($"{path}: llegaron {bytes.Count} de {size} bytes{(total is { } t && t != size ? $" (el micro leyó {t})" : "")}; no se guarda.");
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
