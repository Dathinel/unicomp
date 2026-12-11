// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

namespace Unicomp.Core.Code;

/// <summary>
/// Los programas de los micros guardados dentro del <c>.unicomp</c> (diseno-micros-fisica.md §3.1): <c>codigo/U1/estacion_meteo/…</c>.
/// El <c>Firmware</c> de un micro es, o la ruta de una carpeta del disco (proyecto enlazado, sin copiarla), o esa ruta relativa que
/// empieza por <see cref="Folder"/> (proyecto dentro del montaje). arduino-cli necesita archivos de verdad: la App los saca a una
/// carpeta de trabajo (<see cref="Materialize"/>) y los vuelve a meter al guardar el montaje (<see cref="Capture"/>).
/// </summary>
public sealed class CodeWorkspace
{
    public const string Folder = "codigo/";
    private readonly Dictionary<string, byte[]> _entries = new(StringComparer.Ordinal);

    /// <summary>Sube cuando cambia algo de dentro: el montaje cuenta como modificado aunque el circuito no cambiara.</summary>
    public int Version { get; private set; }

    public IReadOnlyDictionary<string, byte[]> Entries => _entries;

    public static bool IsEmbedded(string? firmware) => firmware is not null && firmware.StartsWith(Folder, StringComparison.Ordinal);

    /// <summary>Dónde va dentro del montaje el sketch <paramref name="name"/> del micro <paramref name="reference"/>.</summary>
    public static string EmbeddedPath(string reference, string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(reference);
        ArgumentException.ThrowIfNullOrEmpty(name);
        return $"{Folder}{Safe(reference)}/{Safe(name)}";
    }

    private static string Safe(string part) => string.Concat(part.Select(c => char.IsLetterOrDigit(c) || c is '_' or '-' ? c : '_'));

    /// <summary>Lo que trae el archivo al abrirlo (sustituye todo); las entradas con «..», raíz o barras invertidas se ignoran.</summary>
    public void Import(IReadOnlyDictionary<string, byte[]> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        _entries.Clear();
        foreach (var (name, data) in entries)
            if (name.StartsWith(Folder, StringComparison.Ordinal) && Valid(name)) _entries[name] = data;
        Version++;
    }

    private static bool Valid(string name) =>
        !name.Contains("..", StringComparison.Ordinal) && !name.Contains('\\', StringComparison.Ordinal) && !name.Contains(':', StringComparison.Ordinal)
        && !name.EndsWith('/') && name.Split('/').All(p => p.Length > 0);

    public void Clear()
    {
        if (_entries.Count == 0) return;
        _entries.Clear();
        Version++;
    }

    /// <summary>Los archivos de un sketch de dentro, con su ruta relativa a la carpeta del sketch.</summary>
    public IEnumerable<(string Relative, byte[] Data)> Files(string firmware)
    {
        string prefix = firmware.TrimEnd('/') + "/";
        return _entries.Where(e => e.Key.StartsWith(prefix, StringComparison.Ordinal)).OrderBy(e => e.Key, StringComparer.Ordinal).Select(e => (e.Key[prefix.Length..], e.Value));
    }

    /// <summary>Escribe el sketch de dentro en <c>root/firmware</c> (borra lo que sobrara allí) y devuelve esa carpeta.</summary>
    public string Materialize(string root, string firmware)
    {
        ArgumentException.ThrowIfNullOrEmpty(root);
        if (!IsEmbedded(firmware)) throw new ArgumentException($"«{firmware}» no es un programa de dentro del montaje.", nameof(firmware));
        string folder = Path.GetFullPath(Path.Combine(root, firmware.Replace('/', Path.DirectorySeparatorChar)));
        if (!folder.StartsWith(Path.GetFullPath(root), StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("Ruta fuera de la carpeta de trabajo.", nameof(firmware));
        if (Directory.Exists(folder))
            foreach (string f in SketchFiles.Sources(folder)) File.Delete(f);
        foreach (var (relative, data) in Files(firmware))
        {
            string path = Path.Combine(folder, relative.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, data);
        }

        Directory.CreateDirectory(folder);
        return folder;
    }

    /// <summary>Mete en el montaje los fuentes de <paramref name="folder"/> como el sketch <paramref name="firmware"/>; true si algo cambió.</summary>
    public bool Capture(string folder, string firmware)
    {
        ArgumentException.ThrowIfNullOrEmpty(folder);
        if (!IsEmbedded(firmware)) throw new ArgumentException($"«{firmware}» no es un programa de dentro del montaje.", nameof(firmware));
        string prefix = firmware.TrimEnd('/') + "/";
        var fresh = SketchFiles.Sources(folder).ToDictionary(f => prefix + Path.GetRelativePath(folder, f).Replace('\\', '/'), File.ReadAllBytes, StringComparer.Ordinal);
        var old = _entries.Where(e => e.Key.StartsWith(prefix, StringComparison.Ordinal)).ToList();
        bool same = old.Count == fresh.Count && old.All(e => fresh.TryGetValue(e.Key, out var d) && d.AsSpan().SequenceEqual(e.Value));
        if (same) return false;
        foreach (var e in old) _entries.Remove(e.Key);
        foreach (var (k, v) in fresh) _entries[k] = v;
        Version++;
        return true;
    }

    /// <summary>Pone un archivo de un sketch de dentro (lo que hay en el editor, sin pasar por el disco); true si cambió.</summary>
    public bool SetFile(string firmware, string relative, byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (!IsEmbedded(firmware)) throw new ArgumentException($"«{firmware}» no es un programa de dentro del montaje.", nameof(firmware));
        string name = firmware.TrimEnd('/') + "/" + relative.Replace('\\', '/');
        if (!Valid(name)) throw new ArgumentException($"«{relative}» no vale como archivo del sketch.", nameof(relative));
        if (_entries.TryGetValue(name, out var old) && old.AsSpan().SequenceEqual(data)) return false;
        _entries[name] = data;
        Version++;
        return true;
    }

    /// <summary>Quita del montaje un sketch de dentro.</summary>
    public void Remove(string firmware)
    {
        string prefix = firmware.TrimEnd('/') + "/";
        if (_entries.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).ToList() is { Count: > 0 } keys)
        {
            foreach (string k in keys) _entries.Remove(k);
            Version++;
        }
    }
}

/// <summary>Los archivos de un sketch de Arduino y el sketch nuevo de plantilla.</summary>
public static class SketchFiles
{
    /// <summary>Extensiones que son del sketch (las que arduino-cli compila o lee, más notas y datos pequeños).</summary>
    public static bool IsSource(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".ino" or ".pde" or ".h" or ".hpp" or ".c" or ".cpp" or ".s" or ".py" or ".csv" or ".txt" or ".yaml" or ".md" or ".json";

    /// <summary>
    /// Los fuentes del sketch: los de su carpeta y de <c>src\</c> (sin <c>build\</c> ni ocultos), y los <c>.py</c> de <c>lib\</c> (la carpeta
    /// de módulos de MicroPython), en orden.
    /// </summary>
    public static IEnumerable<string> Sources(string folder)
    {
        if (!Directory.Exists(folder)) return [];
        return Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
            .Where(f => Path.GetRelativePath(folder, f).Split(Path.DirectorySeparatorChar) is var parts
                        && !parts.Any(p => p.StartsWith('.')) && !string.Equals(parts[0], "build", StringComparison.OrdinalIgnoreCase)
                        && (parts.Length == 1 || string.Equals(parts[0], "src", StringComparison.OrdinalIgnoreCase)
                            || (string.Equals(parts[0], "lib", StringComparison.OrdinalIgnoreCase) && f.EndsWith(".py", StringComparison.OrdinalIgnoreCase))))
            .Where(IsSource)
            .Order(StringComparer.Ordinal);
    }

    /// <summary>Lo que se edita en la pestaña Código: el .ino principal primero y luego el resto de código, en orden.</summary>
    public static List<string> CodeFiles(string folder)
    {
        string main = Path.Combine(folder, Path.GetFileName(folder.TrimEnd(Path.DirectorySeparatorChar)) + ".ino");
        string mainPy = Path.Combine(folder, "main.py");
        return [.. Sources(folder).Where(f => Path.GetExtension(f).ToLowerInvariant() is ".ino" or ".pde" or ".h" or ".hpp" or ".c" or ".cpp" or ".s" or ".py")
            .OrderBy(f => string.Equals(f, main, StringComparison.OrdinalIgnoreCase) || string.Equals(f, mainPy, StringComparison.OrdinalIgnoreCase) ? 0 : 1).ThenBy(f => f, StringComparer.Ordinal)];
    }

    /// <summary>Un nombre válido de sketch: letras, cifras y «_» (Arduino no admite espacios ni que empiece por cifra).</summary>
    public static string ValidName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        string clean = string.Concat(name.Trim().Select(c => char.IsAsciiLetterOrDigit(c) || c == '_' ? c : '_'));
        if (clean.Length == 0 || char.IsAsciiDigit(clean[0])) clean = "sketch_" + clean;
        return clean.Length > 63 ? clean[..63] : clean;
    }

    /// <summary>El sketch vacío de Arduino, con el comentario de lo que hace cada función.</summary>
    public const string Template = "void setup() {\n  // lo que se hace una vez al arrancar\n  Serial.begin(115200);\n}\n\nvoid loop() {\n  // lo que se repite sin parar\n}\n";
}
