// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Buffers;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using Unicomp.Core.Meshes;

namespace Unicomp.Core.Serialization;

public static class ProjectAssets
{
    public const string Folder = "texturas/";
    public const int MaxBytes = 8 << 20;
    private static readonly SearchValues<char> HexDigits = SearchValues.Create("0123456789abcdef");
    // Files comparte estos bytes inmutables entre el montaje, deshacer y los guardados.
    private static readonly ConditionalWeakTable<byte[], string> Hashes = new();
    private static readonly ConditionalWeakTable<byte[], object> ValidatedHdri = new();

    internal static string HashOf(byte[] bytes) => Hashes.GetValue(bytes, static data => Convert.ToHexStringLower(SHA256.HashData(data)));

    public static string Name(byte[] bytes, string extension) => Folder + HashOf(bytes) + "." + extension;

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
        if (extension == "hdr")
        {
            if (ValidatedHdri.TryGetValue(bytes, out _)) _ = RadianceImage.ReadHeader(bytes);
            else _ = ValidatedHdri.GetValue(bytes, static data => { _ = RadianceImage.Read(data); return new object(); });
        }
        else if (extension != "png" || bytes.Length < 8 || !bytes.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }))
            throw new InvalidDataException("Las texturas deben ser PNG de hasta 8 MB.");
    }
}
