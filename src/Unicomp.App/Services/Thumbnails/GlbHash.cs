// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Security.Cryptography;

namespace Unicomp.App.Services.Thumbnails;

/// <summary>Identidad de un GLB por su contenido (primeros 8 bytes del SHA-256, en hexadecimal): la misma clave para la miniatura en disco y para la malla subida a la GPU.</summary>
public static class GlbHash
{
    public const int Chars = 16;

    public static string Of(string path)
    {
        using var stream = File.OpenRead(path);
        return Hex(SHA256.HashData(stream));
    }

    public static string Of(ReadOnlySpan<byte> glb) => Hex(SHA256.HashData(glb));

    private static string Hex(byte[] sha) => Convert.ToHexStringLower(sha.AsSpan(0, Chars / 2));
}
