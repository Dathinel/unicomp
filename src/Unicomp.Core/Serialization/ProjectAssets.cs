using System.Buffers;
using System.Security.Cryptography;
using Unicomp.Core.Meshes;

namespace Unicomp.Core.Serialization;

public static class ProjectAssets
{
    public const string Folder = "texturas/";
    public const int MaxBytes = 8 << 20;
    private static readonly SearchValues<char> HexDigits = SearchValues.Create("0123456789abcdef");

    public static string Name(byte[] bytes, string extension) => Folder + Convert.ToHexStringLower(SHA256.HashData(bytes)) + "." + extension;

    public static bool IsValid(string name) => name.Length == Folder.Length + 68
        && name.StartsWith(Folder, StringComparison.Ordinal) && (name.EndsWith(".png", StringComparison.Ordinal) || name.EndsWith(".hdr", StringComparison.Ordinal))
        && name.AsSpan(Folder.Length, 64).IndexOfAnyExcept(HexDigits) < 0;

    public static string Add(Dictionary<string, byte[]> files, byte[] bytes, string extension)
    {
        Validate(bytes, extension);
        string name = Name(bytes, extension);
        if (!files.TryAdd(name, bytes)) Check(name, files[name]);
        return name;
    }

    public static void Check(string name, byte[] bytes)
    {
        if (!IsValid(name) || bytes.Length > MaxBytes || Name(bytes, name[^3..]) != name)
            throw new InvalidDataException($"La textura «{name}» no coincide con su huella o supera 8 MB.");
        Validate(bytes, name[^3..]);
    }

    internal static void Validate(byte[] bytes, string extension)
    {
        if (bytes.Length > MaxBytes) throw new InvalidDataException("Las texturas y el HDRI deben ocupar como máximo 8 MB.");
        if (extension == "hdr") _ = RadianceImage.Read(bytes);
        else if (extension != "png" || bytes.Length < 8 || !bytes.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }))
            throw new InvalidDataException("Las texturas deben ser PNG de hasta 8 MB.");
    }
}
