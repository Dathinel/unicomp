// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Buffers.Binary;
using System.IO.Compression;
using Unicomp.App.Services.Thumbnails;

namespace Unicomp.App.Tests.Thumbnails;

public class PngWriterTests
{
    [Fact]
    public void Writes_a_valid_rgba_png_with_straight_alpha()
    {
        // 2×1: un píxel rojo medio transparente premultiplicado (128, 0, 0, 128) y uno transparente.
        byte[] bgra = [0, 0, 128, 128, 0, 0, 0, 0];
        byte[] png = PngWriter.Encode(bgra, 2, 1);

        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }, png[..8]);
        Assert.Equal("IHDR", System.Text.Encoding.ASCII.GetString(png, 12, 4));
        Assert.Equal(2, BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16)));
        Assert.Equal(1, BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20)));
        Assert.Equal((byte)6, png[25]); // RGBA de 8 bits

        int idat = 8 + 25; // tras la firma y el IHDR (4 + 4 + 13 + 4)
        int length = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(idat));
        Assert.Equal("IDAT", System.Text.Encoding.ASCII.GetString(png, idat + 4, 4));
        using var zlib = new ZLibStream(new MemoryStream(png, idat + 8, length), CompressionMode.Decompress);
        using var raw = new MemoryStream();
        zlib.CopyTo(raw);
        // Filtro 0 y luego RGBA directa: el rojo premultiplicado 128 con alfa 128 vuelve a 255.
        Assert.Equal(new byte[] { 0, 255, 0, 0, 128, 0, 0, 0, 0 }, raw.ToArray());
        Assert.Equal("IEND", System.Text.Encoding.ASCII.GetString(png, png.Length - 8, 4));
    }
}
