using System.IO.Compression;

namespace Unicomp.Core.Serialization;

/// <summary>Archivo .unicomp: zip con montaje.json y, si hay, miniatura.png.</summary>
public static class UnicompFile
{
    public const string Extension = ".unicomp";
    private const string AssemblyEntry = "montaje.json";
    private const string ThumbnailEntry = "miniatura.png";

    public static void Save(Stream stream, Assembly assembly, byte[]? thumbnailPng)
    {
        using var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true);
        using (var writer = new StreamWriter(zip.CreateEntry(AssemblyEntry).Open())) writer.Write(AssemblyJson.Write(assembly));
        if (thumbnailPng is { Length: > 0 })
            using (var entry = zip.CreateEntry(ThumbnailEntry, CompressionLevel.NoCompression).Open()) entry.Write(thumbnailPng);
    }

    public static Assembly Load(Stream stream)
    {
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
        var entry = zip.GetEntry(AssemblyEntry) ?? throw new InvalidDataException($"El archivo no trae {AssemblyEntry}.");
        using var reader = new StreamReader(entry.Open());
        return AssemblyJson.Read(reader.ReadToEnd());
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
