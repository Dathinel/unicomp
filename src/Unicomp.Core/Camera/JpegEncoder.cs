// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Runtime.Intrinsics;

namespace Unicomp.Core.Camera;

/// <summary>
/// Codificador JPEG de línea base (JFIF, 4:4:4, tablas de Huffman y de cuantización estándar del Anexo K) para los cuadros de la cámara
/// virtual: sin dependencias de plataforma (nada de GDI+ ni WIC) y por tanto válido en Native AOT. La calidad sigue la escala de libjpeg
/// (1–100), así que los artefactos son los que verá OpenCV con una webcam real a esa calidad.
/// </summary>
public static class JpegEncoder
{
    private static readonly byte[] LumaQuant =
    [
        16, 11, 12, 14, 12, 10, 16, 14, 13, 14, 18, 17, 16, 19, 24, 40,
        26, 24, 22, 22, 24, 49, 35, 37, 29, 40, 58, 51, 61, 60, 57, 51,
        56, 55, 64, 72, 92, 78, 64, 68, 87, 69, 55, 56, 80, 109, 81, 87,
        95, 98, 103, 104, 103, 62, 77, 113, 121, 112, 100, 120, 92, 101, 103, 99,
    ];

    private static readonly byte[] ChromaQuant =
    [
        17, 18, 18, 24, 21, 24, 47, 26, 26, 47, 99, 66, 56, 66, 99, 99,
        99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99,
        99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99,
        99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99,
    ];

    private static readonly byte[] DcBits = [0, 1, 5, 1, 1, 1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0];
    private static readonly byte[] DcChromaBits = [0, 3, 1, 1, 1, 1, 1, 1, 1, 1, 1, 0, 0, 0, 0, 0];
    private static readonly byte[] DcValues = [0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11];
    private static readonly byte[] AcLumaBits = [0, 2, 1, 3, 3, 2, 4, 3, 5, 5, 4, 4, 0, 0, 1, 0x7D];
    private static readonly byte[] AcChromaBits = [0, 2, 1, 2, 4, 4, 3, 4, 7, 5, 4, 4, 0, 1, 2, 0x77];

    private static readonly byte[] AcLumaValues =
    [
        0x01, 0x02, 0x03, 0x00, 0x04, 0x11, 0x05, 0x12, 0x21, 0x31, 0x41, 0x06, 0x13, 0x51, 0x61, 0x07,
        0x22, 0x71, 0x14, 0x32, 0x81, 0x91, 0xA1, 0x08, 0x23, 0x42, 0xB1, 0xC1, 0x15, 0x52, 0xD1, 0xF0,
        0x24, 0x33, 0x62, 0x72, 0x82, 0x09, 0x0A, 0x16, 0x17, 0x18, 0x19, 0x1A, 0x25, 0x26, 0x27, 0x28,
        0x29, 0x2A, 0x34, 0x35, 0x36, 0x37, 0x38, 0x39, 0x3A, 0x43, 0x44, 0x45, 0x46, 0x47, 0x48, 0x49,
        0x4A, 0x53, 0x54, 0x55, 0x56, 0x57, 0x58, 0x59, 0x5A, 0x63, 0x64, 0x65, 0x66, 0x67, 0x68, 0x69,
        0x6A, 0x73, 0x74, 0x75, 0x76, 0x77, 0x78, 0x79, 0x7A, 0x83, 0x84, 0x85, 0x86, 0x87, 0x88, 0x89,
        0x8A, 0x92, 0x93, 0x94, 0x95, 0x96, 0x97, 0x98, 0x99, 0x9A, 0xA2, 0xA3, 0xA4, 0xA5, 0xA6, 0xA7,
        0xA8, 0xA9, 0xAA, 0xB2, 0xB3, 0xB4, 0xB5, 0xB6, 0xB7, 0xB8, 0xB9, 0xBA, 0xC2, 0xC3, 0xC4, 0xC5,
        0xC6, 0xC7, 0xC8, 0xC9, 0xCA, 0xD2, 0xD3, 0xD4, 0xD5, 0xD6, 0xD7, 0xD8, 0xD9, 0xDA, 0xE1, 0xE2,
        0xE3, 0xE4, 0xE5, 0xE6, 0xE7, 0xE8, 0xE9, 0xEA, 0xF1, 0xF2, 0xF3, 0xF4, 0xF5, 0xF6, 0xF7, 0xF8,
        0xF9, 0xFA,
    ];

    private static readonly byte[] AcChromaValues =
    [
        0x00, 0x01, 0x02, 0x03, 0x11, 0x04, 0x05, 0x21, 0x31, 0x06, 0x12, 0x41, 0x51, 0x07, 0x61, 0x71,
        0x13, 0x22, 0x32, 0x81, 0x08, 0x14, 0x42, 0x91, 0xA1, 0xB1, 0xC1, 0x09, 0x23, 0x33, 0x52, 0xF0,
        0x15, 0x62, 0x72, 0xD1, 0x0A, 0x16, 0x24, 0x34, 0xE1, 0x25, 0xF1, 0x17, 0x18, 0x19, 0x1A, 0x26,
        0x27, 0x28, 0x29, 0x2A, 0x35, 0x36, 0x37, 0x38, 0x39, 0x3A, 0x43, 0x44, 0x45, 0x46, 0x47, 0x48,
        0x49, 0x4A, 0x53, 0x54, 0x55, 0x56, 0x57, 0x58, 0x59, 0x5A, 0x63, 0x64, 0x65, 0x66, 0x67, 0x68,
        0x69, 0x6A, 0x73, 0x74, 0x75, 0x76, 0x77, 0x78, 0x79, 0x7A, 0x82, 0x83, 0x84, 0x85, 0x86, 0x87,
        0x88, 0x89, 0x8A, 0x92, 0x93, 0x94, 0x95, 0x96, 0x97, 0x98, 0x99, 0x9A, 0xA2, 0xA3, 0xA4, 0xA5,
        0xA6, 0xA7, 0xA8, 0xA9, 0xAA, 0xB2, 0xB3, 0xB4, 0xB5, 0xB6, 0xB7, 0xB8, 0xB9, 0xBA, 0xC2, 0xC3,
        0xC4, 0xC5, 0xC6, 0xC7, 0xC8, 0xC9, 0xCA, 0xD2, 0xD3, 0xD4, 0xD5, 0xD6, 0xD7, 0xD8, 0xD9, 0xDA,
        0xE2, 0xE3, 0xE4, 0xE5, 0xE6, 0xE7, 0xE8, 0xE9, 0xEA, 0xF2, 0xF3, 0xF4, 0xF5, 0xF6, 0xF7, 0xF8,
        0xF9, 0xFA,
    ];

    private static readonly byte[] ZigZag =
    [
        0, 1, 8, 16, 9, 2, 3, 10, 17, 24, 32, 25, 18, 11, 4, 5, 12, 19, 26, 33, 40, 48, 41, 34, 27, 20, 13, 6, 7, 14, 21, 28,
        35, 42, 49, 56, 57, 50, 43, 36, 29, 22, 15, 23, 30, 37, 44, 51, 58, 59, 52, 45, 38, 31, 39, 46, 53, 60, 61, 54, 47, 55, 62, 63,
    ];

    // T[u, x] = c(u)/2 · cos((2x+1)uπ/16): la DCT de 8×8 es T · bloque · Tᵗ.
    private static readonly float[] Dct = BuildDct();

    private static float[] BuildDct()
    {
        var t = new float[64];
        for (int u = 0; u < 8; u++)
            for (int x = 0; x < 8; x++)
                t[u * 8 + x] = (float)((u == 0 ? Math.Sqrt(0.125) : 0.5) * Math.Cos((2 * x + 1) * u * Math.PI / 16));
        return t;
    }

    private readonly record struct Code(int Bits, int Length);

    private static Code[] BuildCodes(byte[] bits, byte[] values)
    {
        var codes = new Code[256];
        int code = 0, k = 0;
        for (int length = 1; length <= 16; length++)
        {
            for (int i = 0; i < bits[length - 1]; i++) codes[values[k++]] = new Code(code++, length);
            code <<= 1;
        }

        return codes;
    }

    private static readonly Code[] DcLumaCodes = BuildCodes(DcBits, DcValues);
    private static readonly Code[] DcChromaCodes = BuildCodes(DcChromaBits, DcValues);
    private static readonly Code[] AcLumaCodes = BuildCodes(AcLumaBits, AcLumaValues);
    private static readonly Code[] AcChromaCodes = BuildCodes(AcChromaBits, AcChromaValues);

    /// <summary>Codifica una imagen RGB entrelazada (3 bytes por píxel, fila a fila) a JPEG con la calidad dada (1–100).</summary>
    public static byte[] Encode(ReadOnlySpan<byte> rgb, int width, int height, int quality = 85)
    {
        if (width < 1 || height < 1 || rgb.Length < width * height * 3) throw new ArgumentException("El tamaño no cuadra con los píxeles.", nameof(rgb));
        quality = Math.Clamp(quality, 1, 100);
        int scale = quality < 50 ? 5000 / quality : 200 - quality * 2;
        var lumaQ = new int[64];
        var chromaQ = new int[64];
        for (int i = 0; i < 64; i++)
        {
            lumaQ[ZigZag[i]] = Math.Clamp((LumaQuant[i] * scale + 50) / 100, 1, 255);
            chromaQ[ZigZag[i]] = Math.Clamp((ChromaQuant[i] * scale + 50) / 100, 1, 255);
        }

        using var output = new MemoryStream(width * height / 4 + 1024);
        WriteHeader(output, width, height, lumaQ, chromaQ);
        var writer = new BitWriter(output);
        int blocksX = (width + 7) / 8, blocksY = (height + 7) / 8;
        Span<float> y = stackalloc float[64], cb = stackalloc float[64], cr = stackalloc float[64];
        int lastY = 0, lastCb = 0, lastCr = 0;
        for (int by = 0; by < blocksY; by++)
        {
            for (int bx = 0; bx < blocksX; bx++)
            {
                for (int j = 0; j < 8; j++)
                {
                    int py = Math.Min(by * 8 + j, height - 1);
                    for (int i = 0; i < 8; i++)
                    {
                        int px = Math.Min(bx * 8 + i, width - 1);
                        int at = (py * width + px) * 3;
                        float r = rgb[at], g = rgb[at + 1], b = rgb[at + 2];
                        y[j * 8 + i] = 0.299f * r + 0.587f * g + 0.114f * b - 128;
                        cb[j * 8 + i] = -0.168736f * r - 0.331264f * g + 0.5f * b;
                        cr[j * 8 + i] = 0.5f * r - 0.418688f * g - 0.081312f * b;
                    }
                }

                lastY = Block(writer, y, lumaQ, lastY, DcLumaCodes, AcLumaCodes);
                lastCb = Block(writer, cb, chromaQ, lastCb, DcChromaCodes, AcChromaCodes);
                lastCr = Block(writer, cr, chromaQ, lastCr, DcChromaCodes, AcChromaCodes);
            }
        }

        writer.Flush();
        output.WriteByte(0xFF);
        output.WriteByte(0xD9);
        return output.ToArray();
    }

    private static readonly Vector256<float>[] DctColumns = BuildDctColumns();
    private static readonly float[] DctRows = BuildDct();

    // DctColumns[x] = (T[0, x], …, T[7, x]): una fila de píxeles por la transformada son ocho multiplicaciones de un escalar por un vector.
    private static Vector256<float>[] BuildDctColumns()
    {
        var columns = new Vector256<float>[8];
        for (int x = 0; x < 8; x++) columns[x] = Vector256.Create(Dct[x], Dct[8 + x], Dct[16 + x], Dct[24 + x], Dct[32 + x], Dct[40 + x], Dct[48 + x], Dct[56 + x]);
        return columns;
    }

    private static int Block(BitWriter writer, Span<float> pixels, int[] quant, int lastDc, Code[] dc, Code[] ac)
    {
        Span<Vector256<float>> tmp = stackalloc Vector256<float>[8];
        Span<float> freq = stackalloc float[64];
        // Filas: tmp[j] = Σx pixeles[j, x] · T[·, x]; columnas: freq[v] = Σj T[v, j] · tmp[j].
        for (int j = 0; j < 8; j++)
        {
            var sum = Vector256<float>.Zero;
            for (int x = 0; x < 8; x++) sum += Vector256.Create(pixels[j * 8 + x]) * DctColumns[x];
            tmp[j] = sum;
        }

        for (int v = 0; v < 8; v++)
        {
            var sum = Vector256<float>.Zero;
            for (int j = 0; j < 8; j++) sum += Vector256.Create(DctRows[v * 8 + j]) * tmp[j];
            sum.CopyTo(freq.Slice(v * 8, 8));
        }

        Span<int> q = stackalloc int[64];
        for (int i = 0; i < 64; i++) q[i] = (int)MathF.Round(freq[ZigZag[i]] / quant[ZigZag[i]]);
        int diff = q[0] - lastDc;
        int size = Size(diff);
        writer.Put(dc[size]);
        if (size > 0) writer.Put(Extra(diff, size), size);
        int zeros = 0;
        for (int i = 1; i < 64; i++)
        {
            if (q[i] == 0)
            {
                zeros++;
                continue;
            }

            while (zeros > 15)
            {
                writer.Put(ac[0xF0]);
                zeros -= 16;
            }

            size = Size(q[i]);
            writer.Put(ac[(zeros << 4) | size]);
            writer.Put(Extra(q[i], size), size);
            zeros = 0;
        }

        if (zeros > 0) writer.Put(ac[0x00]);
        return q[0];
    }

    private static int Size(int value)
    {
        int magnitude = Math.Abs(value), size = 0;
        while (magnitude > 0)
        {
            size++;
            magnitude >>= 1;
        }

        return size;
    }

    /// <summary>Los bits de un valor de <paramref name="size"/> bits: los negativos, en complemento a uno.</summary>
    private static int Extra(int value, int size) => value >= 0 ? value : value + (1 << size) - 1;

    private static void WriteHeader(MemoryStream output, int width, int height, int[] lumaQ, int[] chromaQ)
    {
        void Marker(byte code, ReadOnlySpan<byte> body)
        {
            output.WriteByte(0xFF);
            output.WriteByte(code);
            output.WriteByte((byte)((body.Length + 2) >> 8));
            output.WriteByte((byte)(body.Length + 2));
            output.Write(body);
        }

        output.WriteByte(0xFF);
        output.WriteByte(0xD8);
        Marker(0xE0, [(byte)'J', (byte)'F', (byte)'I', (byte)'F', 0, 1, 1, 0, 0, 1, 0, 1, 0, 0]);
        foreach (var (id, table) in new[] { (0, lumaQ), (1, chromaQ) })
        {
            var body = new byte[65];
            body[0] = (byte)id;
            for (int i = 0; i < 64; i++) body[1 + i] = (byte)table[ZigZag[i]];
            Marker(0xDB, body);
        }

        Marker(0xC0, [8, (byte)(height >> 8), (byte)height, (byte)(width >> 8), (byte)width, 3, 1, 0x11, 0, 2, 0x11, 1, 3, 0x11, 1]);
        foreach (var (kind, bits, values) in new[] { (0x00, DcBits, DcValues), (0x10, AcLumaBits, AcLumaValues), (0x01, DcChromaBits, DcValues), (0x11, AcChromaBits, AcChromaValues) })
        {
            var body = new byte[1 + 16 + values.Length];
            body[0] = (byte)kind;
            bits.CopyTo(body, 1);
            values.CopyTo(body, 17);
            Marker(0xC4, body);
        }

        Marker(0xDA, [3, 1, 0x00, 2, 0x11, 3, 0x11, 0, 63, 0]);
    }

    private sealed class BitWriter(MemoryStream output)
    {
        private int _buffer, _count;

        public void Put(Code code) => Put(code.Bits, code.Length);

        public void Put(int bits, int length)
        {
            _buffer = (_buffer << length) | (bits & ((1 << length) - 1));
            _count += length;
            while (_count >= 8)
            {
                int b = (_buffer >> (_count - 8)) & 0xFF;
                output.WriteByte((byte)b);
                if (b == 0xFF) output.WriteByte(0);
                _count -= 8;
            }

            _buffer &= (1 << _count) - 1;
        }

        /// <summary>Rellena con unos hasta el byte, como pide el estándar.</summary>
        public void Flush()
        {
            if (_count > 0) Put((1 << (8 - _count)) - 1, 8 - _count);
        }
    }
}
