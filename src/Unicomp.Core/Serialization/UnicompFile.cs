// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.IO.Compression;

namespace Unicomp.Core.Serialization;

/// <summary>
/// Archivo .unicomp: zip con montaje.json, si hay, miniatura.png, las mallas de las piezas importadas (mecanica/&lt;Id&gt;.stl, STL binario)
/// y la caché del CAD (cad/cache/, descartable).
/// </summary>
public static class UnicompFile
{
    public const string Extension = ".unicomp";
    private const string AssemblyEntry = "montaje.json";
    private const string ThumbnailEntry = "miniatura.png";
    public const string MeshFolder = "mecanica/";

    /// <summary>Guarda el montaje, la miniatura, las mallas importadas y <paramref name="extra"/>: más entradas, como la caché de formas del CAD (<c>cad/cache/&lt;huella&gt;.*</c>).</summary>
    public static void Save(Stream stream, Assembly assembly, byte[]? thumbnailPng, IReadOnlyDictionary<string, byte[]>? extra = null) =>
        Prepare(assembly, thumbnailPng, extra)(stream);

    /// <summary>
    /// Toma del montaje lo que se escribe (el JSON, las mallas y las entradas extra, que son inmutables) y devuelve quién lo escribe:
    /// comprimir las mallas puede ir en otro hilo (el autoguardado de las monedas comprime 234 STL) aunque el montaje siga cambiando.
    /// </summary>
    public static Action<Stream> Prepare(Assembly assembly, byte[]? thumbnailPng, IReadOnlyDictionary<string, byte[]>? extra = null)
    {
        var entries = PrepareEntries(assembly, thumbnailPng, extra);
        return stream => WriteZip(stream, entries());
    }

    /// <summary>Como <see cref="Prepare"/>, pero devuelve quién arma las entradas (nombre y bytes): para el zip o para la carpeta <c>.unicompdir</c>.</summary>
    public static Func<List<KeyValuePair<string, byte[]>>> PrepareEntries(Assembly assembly, byte[]? thumbnailPng, IReadOnlyDictionary<string, byte[]>? extra = null)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        string json = AssemblyJson.Write(assembly);
        // Solo las mallas que usa alguna pieza: las de un import deshecho se quedan fuera.
        var mechanics = assembly.Mechanics;
        var meshes = mechanics.Parts.Select(p => p.MeshFile).OfType<string>().Distinct(StringComparer.Ordinal)
            .Where(mechanics.Meshes.ContainsKey).Select(f => (File: f, Mesh: mechanics.Meshes[f])).ToList();
        var files = mechanics.UsedFiles().Concat(Takes(assembly)).Concat(new[] { assembly.Lighting?.HdriFile }.OfType<string>())
            .Distinct(StringComparer.Ordinal).Where(mechanics.Files.ContainsKey).Select(f => (Name: f, Data: mechanics.Files[f])).ToList();
        foreach (var (name, bytes) in files.Where(f => f.Name.StartsWith(ProjectAssets.Folder, StringComparison.Ordinal))) ProjectAssets.Check(name, bytes);
        var entries = (extra ?? new Dictionary<string, byte[]>()).ToList();
        foreach (var (name, _) in entries)
            if (name is AssemblyEntry or ThumbnailEntry || IsAttached(name) || name.Contains("..", StringComparison.Ordinal))
                throw new ArgumentException($"«{name}» no vale como entrada extra.", nameof(extra));
        entries.InsertRange(0, files.Select(f => new KeyValuePair<string, byte[]>(f.Name, f.Data)));
        return () =>
        {
            var all = new List<KeyValuePair<string, byte[]>> { new(AssemblyEntry, new System.Text.UTF8Encoding(false).GetBytes(json)) };
            if (thumbnailPng is { Length: > 0 }) all.Add(new(ThumbnailEntry, thumbnailPng));
            all.AddRange(meshes.Select(m => new KeyValuePair<string, byte[]>(m.File, m.Mesh.ToStl("Unicomp " + m.File))));
            all.AddRange(entries);
            return all;
        };
    }

    /// <summary>
    /// Escribe el zip de forma determinista (ronda E0): mismas entradas, mismos bytes. montaje.json y la miniatura primero y
    /// el resto por nombre ordinal, con fecha fija y compresión según el nombre; así la carpeta <c>.unicompdir</c> vuelve al
    /// mismo <c>.unicomp</c> byte a byte (<see cref="UnicompFolder"/>).
    /// </summary>
    public static void WriteZip(Stream stream, IEnumerable<KeyValuePair<string, byte[]>> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var ordered = entries.OrderBy(e => e.Key == AssemblyEntry ? 0 : e.Key == ThumbnailEntry ? 1 : 2).ThenBy(e => e.Key, StringComparer.Ordinal).ToList();
        for (int i = 1; i < ordered.Count; i++)
            if (ordered[i].Key == ordered[i - 1].Key) throw new ArgumentException($"«{ordered[i].Key}» está dos veces.", nameof(entries));
        using var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true);
        foreach (var (name, data) in ordered)
        {
            var entry = zip.CreateEntry(name, Compression(name));
            entry.LastWriteTime = FixedTime;
            using var s = entry.Open();
            s.Write(data);
        }
    }

    /// <summary>La fecha de todas las entradas: el zip no guarda cuándo se guardó (eso es del sistema de archivos y de Git).</summary>
    private static readonly DateTimeOffset FixedTime = new(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static CompressionLevel Compression(string name) =>
        name == AssemblyEntry ? CompressionLevel.Optimal
        : name.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? CompressionLevel.NoCompression // la miniatura y las texturas ya vienen comprimidas
        : name.StartsWith(MeshFolder, StringComparison.Ordinal) && name.EndsWith(".stl", StringComparison.OrdinalIgnoreCase) ? CompressionLevel.Optimal
        : CompressionLevel.Fastest;

    /// <summary>Todas las entradas del zip con su contenido (lo que <see cref="UnicompFolder"/> reparte en archivos).</summary>
    public static List<KeyValuePair<string, byte[]>> ReadAll(Stream stream)
    {
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
        var result = new List<KeyValuePair<string, byte[]>>(zip.Entries.Count);
        foreach (var entry in zip.Entries)
        {
            if (entry.FullName.EndsWith('/')) continue;
            using var s = entry.Open();
            using var memory = new MemoryStream();
            s.CopyTo(memory);
            result.Add(new(entry.FullName, memory.ToArray()));
        }
        return result;
    }

    internal const string AssemblyName = AssemblyEntry;
    internal const string ThumbnailName = ThumbnailEntry;

    public static Assembly Load(Stream stream)
    {
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
        var entry = zip.GetEntry(AssemblyEntry) ?? throw new InvalidDataException($"El archivo no trae {AssemblyEntry}.");
        Assembly assembly;
        using (var reader = new StreamReader(entry.Open())) assembly = AssemblyJson.Read(reader.ReadToEnd());
        // Un .stl entre las fuentes de un .scad (import("pieza.stl")) es una fuente, no la malla de una pieza: va a Files tal cual.
        foreach (var e in zip.Entries.Where(e => e.FullName.StartsWith(MeshFolder, StringComparison.Ordinal) && !e.FullName.StartsWith(ScadFolder, StringComparison.Ordinal)
            && e.FullName.EndsWith(".stl", StringComparison.OrdinalIgnoreCase)))
        {
            using var s = e.Open();
            using var memory = new MemoryStream();
            s.CopyTo(memory);
            assembly.Mechanics.Meshes[e.FullName] = Mechanics.PartMesh.FromStl(memory.ToArray());
        }
        foreach (var e in zip.Entries.Where(e => e.FullName.StartsWith(ImportedFolder, StringComparison.Ordinal) || e.FullName.StartsWith(ScadFolder, StringComparison.Ordinal) || e.FullName.StartsWith(AnimFolder, StringComparison.Ordinal) || ProjectAssets.IsValid(e.FullName)))
        {
            if (ProjectAssets.IsValid(e.FullName) && e.Length > ProjectAssets.MaxBytes) throw new InvalidDataException($"La textura «{e.FullName}» supera 8 MB.");
            using var s = e.Open();
            using var memory = new MemoryStream();
            s.CopyTo(memory);
            byte[] bytes = memory.ToArray();
            if (ProjectAssets.IsValid(e.FullName)) ProjectAssets.Check(e.FullName, bytes);
            assembly.Mechanics.Files[e.FullName] = bytes;
        }

        return assembly;
    }

    /// <summary>Los cuerpos importados de STEP (BRep de OCCT; no son caché: son la pieza).</summary>
    public const string ImportedFolder = "cad/importado/";

    /// <summary>Las fuentes de OpenSCAD de las piezas importadas de un .scad.</summary>
    public const string ScadFolder = MeshFolder + "scad/";

    private static bool IsAttached(string name) => name.StartsWith(MeshFolder, StringComparison.Ordinal) || name.StartsWith(ImportedFolder, StringComparison.Ordinal) || name.StartsWith(AnimFolder, StringComparison.Ordinal) || name.StartsWith(ProjectAssets.Folder, StringComparison.Ordinal);

    /// <summary>Las tomas de la simulación (A2, <c>anim/&lt;id&gt;.bin</c>): van con los archivos adjuntos y solo se guardan las que usa la animación.</summary>
    public const string AnimFolder = "anim/";

    private static IEnumerable<string> Takes(Assembly assembly) =>
        (assembly.Animation?.Generated ?? []).Where(g => g.Kind == Animation.GeneratedKind.SimulationTake).Select(g => g.Params.GetValueOrDefault("file"))
            .OfType<string>().Where(f => f.StartsWith(AnimFolder, StringComparison.Ordinal) && assembly.Mechanics.Files.ContainsKey(f));

    /// <summary>Las entradas cuyo nombre empieza por <paramref name="prefix"/> (la caché del CAD); como mucho 256 MB en total, el resto se ignora.</summary>
    public static Dictionary<string, byte[]> ReadEntries(Stream stream, string prefix)
    {
        const long Budget = 256L << 20;
        var result = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
        long total = 0;
        foreach (var entry in zip.Entries)
        {
            if (!entry.FullName.StartsWith(prefix, StringComparison.Ordinal) || entry.Length > Budget - total) continue;
            // La caché es descartable: una entrada dañada (CRC, compresión) se salta y el montaje abre igual.
            try
            {
                using var source = entry.Open();
                using var memory = new MemoryStream();
                source.CopyTo(memory);
                result[entry.FullName] = memory.ToArray();
                total += entry.Length;
            }
            catch (Exception e) when (e is InvalidDataException or IOException)
            {
            }
        }
        return result;
    }

    /// <summary>Solo la miniatura (la página Inicio la enseña sin leer el montaje); <c>null</c> si el archivo no trae.</summary>
    public static byte[]? ReadThumbnail(Stream stream)
    {
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
        if (zip.GetEntry(ThumbnailEntry) is not { } entry) return null;
        using var entryStream = entry.Open();
        using var memory = new MemoryStream();
        entryStream.CopyTo(memory);
        return memory.ToArray();
    }
}
