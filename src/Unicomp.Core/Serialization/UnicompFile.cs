using System.IO.Compression;

namespace Unicomp.Core.Serialization;

/// <summary>Archivo .unicomp: zip con montaje.json, si hay, miniatura.png y la caché del CAD (cad/cache/, descartable).</summary>
public static class UnicompFile
{
    public const string Extension = ".unicomp";
    private const string AssemblyEntry = "montaje.json";
    private const string ThumbnailEntry = "miniatura.png";

    /// <summary>Guarda el montaje, la miniatura y <paramref name="extra"/>: más entradas, como la caché de formas del CAD (<c>cad/cache/&lt;huella&gt;.*</c>).</summary>
    public static void Save(Stream stream, Assembly assembly, byte[]? thumbnailPng, IReadOnlyDictionary<string, byte[]>? extra = null)
    {
        using var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true);
        using (var writer = new StreamWriter(zip.CreateEntry(AssemblyEntry).Open())) writer.Write(AssemblyJson.Write(assembly));
        if (thumbnailPng is { Length: > 0 })
            using (var entry = zip.CreateEntry(ThumbnailEntry, CompressionLevel.NoCompression).Open()) entry.Write(thumbnailPng);
        foreach (var (name, data) in extra ?? new Dictionary<string, byte[]>())
        {
            if (name is AssemblyEntry or ThumbnailEntry || name.Contains("..", StringComparison.Ordinal)) throw new ArgumentException($"«{name}» no vale como entrada extra.", nameof(extra));
            using var entry = zip.CreateEntry(name, CompressionLevel.Fastest).Open();
            entry.Write(data);
        }
    }

    public static Assembly Load(Stream stream)
    {
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
        var entry = zip.GetEntry(AssemblyEntry) ?? throw new InvalidDataException($"El archivo no trae {AssemblyEntry}.");
        using var reader = new StreamReader(entry.Open());
        return AssemblyJson.Read(reader.ReadToEnd());
    }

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
