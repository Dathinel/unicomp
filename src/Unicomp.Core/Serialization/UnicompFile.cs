using System.IO.Compression;

namespace Unicomp.Core.Serialization;

/// <summary>Archivo .unicomp: zip con montaje.json, si hay, miniatura.png y las mallas de las piezas importadas (mecanica/&lt;Id&gt;.stl, STL binario).</summary>
public static class UnicompFile
{
    public const string Extension = ".unicomp";
    private const string AssemblyEntry = "montaje.json";
    private const string ThumbnailEntry = "miniatura.png";
    public const string MeshFolder = "mecanica/";

    public static void Save(Stream stream, Assembly assembly, byte[]? thumbnailPng) => Prepare(assembly, thumbnailPng)(stream);

    /// <summary>
    /// Toma del montaje lo que se escribe (el JSON y las mallas, que son inmutables) y devuelve quién lo escribe: comprimir las mallas
    /// puede ir en otro hilo (el autoguardado de las monedas comprime 234 STL) aunque el montaje siga cambiando.
    /// </summary>
    public static Action<Stream> Prepare(Assembly assembly, byte[]? thumbnailPng)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        string json = AssemblyJson.Write(assembly);
        // Solo las mallas que usa alguna pieza: las de un import deshecho se quedan fuera.
        var mechanics = assembly.Mechanics;
        var meshes = mechanics.Parts.Select(p => p.MeshFile).OfType<string>().Distinct(StringComparer.Ordinal)
            .Where(mechanics.Meshes.ContainsKey).Select(f => (File: f, Mesh: mechanics.Meshes[f])).ToList();
        return stream =>
        {
            using var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true);
            using (var writer = new StreamWriter(zip.CreateEntry(AssemblyEntry).Open())) writer.Write(json);
            if (thumbnailPng is { Length: > 0 })
                using (var entry = zip.CreateEntry(ThumbnailEntry, CompressionLevel.NoCompression).Open()) entry.Write(thumbnailPng);
            foreach (var (file, mesh) in meshes)
                using (var entry = zip.CreateEntry(file, CompressionLevel.Optimal).Open()) entry.Write(mesh.ToStl("Unicomp " + file));
        };
    }

    public static Assembly Load(Stream stream)
    {
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
        var entry = zip.GetEntry(AssemblyEntry) ?? throw new InvalidDataException($"El archivo no trae {AssemblyEntry}.");
        Assembly assembly;
        using (var reader = new StreamReader(entry.Open())) assembly = AssemblyJson.Read(reader.ReadToEnd());
        foreach (var e in zip.Entries.Where(e => e.FullName.StartsWith(MeshFolder, StringComparison.Ordinal) && e.FullName.EndsWith(".stl", StringComparison.OrdinalIgnoreCase)))
        {
            using var s = e.Open();
            using var memory = new MemoryStream();
            s.CopyTo(memory);
            assembly.Mechanics.Meshes[e.FullName] = Mechanics.PartMesh.FromStl(memory.ToArray());
        }

        return assembly;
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
