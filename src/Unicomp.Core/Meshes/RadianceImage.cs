// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using System.Text;

namespace Unicomp.Core.Meshes;

public sealed record RadianceImage(int Width, int Height, float[] Pixels)
{
    internal static (int Width, int Height, int Offset) ReadHeader(byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        int offset = 0;
        string Line()
        {
            int start = offset;
            while (offset < data.Length && data[offset] != 10) offset++;
            if (offset >= data.Length) throw new InvalidDataException("Cabecera HDRI incompleta.");
            return Encoding.ASCII.GetString(data, start, offset++ - start).TrimEnd('\r');
        }
        if (Line() is not ("#?RADIANCE" or "#?RGBE")) throw new InvalidDataException("El HDRI debe ser Radiance RGBE (.hdr).");
        bool format = false;
        for (string line = Line(); line.Length > 0; line = Line()) if (line == "FORMAT=32-bit_rle_rgbe") format = true;
        string[] resolution = Line().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (!format || resolution.Length != 4 || resolution[0] != "-Y" || resolution[2] != "+X"
            || !int.TryParse(resolution[1], NumberStyles.None, CultureInfo.InvariantCulture, out int height)
            || !int.TryParse(resolution[3], NumberStyles.None, CultureInfo.InvariantCulture, out int width)
            || width < 1 || height < 1 || width > 4096 || height > 2048)
            throw new InvalidDataException("HDRI inválido: orientación -Y +X y máximo 4096 × 2048.");
        return (width, height, offset);
    }

    public static RadianceImage Read(byte[] data)
    {
        var (width, height, offset) = ReadHeader(data);
        byte Byte() => offset < data.Length ? data[offset++] : throw new InvalidDataException("Píxeles HDRI incompletos.");
        var pixels = new float[width * height * 4]; var row = new byte[width * 4];
        for (int y = 0; y < height; y++)
        {
            byte a = Byte(), b = Byte(), c = Byte(), d = Byte();
            if (width >= 8 && a == 2 && b == 2 && (c & 128) == 0)
            {
                if ((c << 8 | d) != width) throw new InvalidDataException("Fila HDRI con ancho distinto.");
                for (int channel = 0; channel < 4; channel++)
                    for (int x = 0; x < width;)
                    {
                        int packet = Byte(), count = packet > 128 ? packet - 128 : packet;
                        if (count == 0 || count > width - x) throw new InvalidDataException("RLE HDRI inválido.");
                        if (packet > 128) { byte value = Byte(); for (int i = 0; i < count; i++) row[(x + i) * 4 + channel] = value; }
                        else for (int i = 0; i < count; i++) row[(x + i) * 4 + channel] = Byte();
                        x += count;
                    }
            }
            else
            {
                row[0] = a; row[1] = b; row[2] = c; row[3] = d;
                for (int i = 4; i < row.Length; i++) row[i] = Byte();
            }
            for (int x = 0; x < width; x++)
            {
                int source = x * 4, target = (y * width + x) * 4;
                float scale = row[source + 3] == 0 ? 0 : MathF.ScaleB(1, row[source + 3] - 136);
                pixels[target] = row[source] * scale; pixels[target + 1] = row[source + 1] * scale; pixels[target + 2] = row[source + 2] * scale; pixels[target + 3] = 1;
            }
        }
        return new(width, height, pixels);
    }
}
