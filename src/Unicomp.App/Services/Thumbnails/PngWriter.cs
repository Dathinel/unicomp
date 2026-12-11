// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Buffers.Binary;
using System.IO.Compression;

namespace Unicomp.App.Services.Thumbnails;

/// <summary>PNG RGBA de 8 bits escrito a mano (zlib del BCL): síncrono, sin WinRT, para las miniaturas que se pintan entre cuadros.</summary>
internal static class PngWriter
{
    private static readonly uint[] CrcTable = BuildCrcTable();

    /// <summary><paramref name="bgra"/> con alfa premultiplicada (render fuera de pantalla); el PNG lleva alfa directa.</summary>
    public static byte[] Encode(byte[] bgra, int width, int height)
    {
        var raw = new byte[height * (1 + width * 4)];
        for (int y = 0; y < height; y++)
        {
            int src = y * width * 4;
            int dst = y * (1 + width * 4) + 1;
            for (int x = 0; x < width; x++, src += 4, dst += 4)
            {
                byte a = bgra[src + 3];
                raw[dst] = Straight(bgra[src + 2], a);
                raw[dst + 1] = Straight(bgra[src + 1], a);
                raw[dst + 2] = Straight(bgra[src], a);
                raw[dst + 3] = a;
            }
        }

        using var output = new MemoryStream();
        output.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        var header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height);
        header[8] = 8; // bits por canal
        header[9] = 6; // RGBA
        Chunk(output, "IHDR", header);
        using (var zipped = new MemoryStream())
        {
            using (var zlib = new ZLibStream(zipped, CompressionLevel.Fastest, leaveOpen: true))
            {
                zlib.Write(raw);
            }

            Chunk(output, "IDAT", zipped.ToArray());
        }

        Chunk(output, "IEND", []);
        return output.ToArray();
    }

    private static byte Straight(byte premultiplied, byte alpha) => alpha is 0 or 255 ? premultiplied : (byte)Math.Min(255, premultiplied * 255 / alpha);

    private static void Chunk(Stream output, string type, byte[] data)
    {
        Span<byte> length = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(length, data.Length);
        output.Write(length);
        byte[] typeBytes = System.Text.Encoding.ASCII.GetBytes(type);
        output.Write(typeBytes);
        output.Write(data);
        uint crc = Crc32(Crc32(0xFFFFFFFF, typeBytes), data) ^ 0xFFFFFFFF;
        BinaryPrimitives.WriteUInt32BigEndian(length, crc);
        output.Write(length);
    }

    private static uint Crc32(uint crc, byte[] data)
    {
        foreach (byte b in data)
        {
            crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        }

        return crc;
    }

    private static uint[] BuildCrcTable()
    {
        var table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++)
            {
                c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
            }

            table[n] = c;
        }

        return table;
    }
}
