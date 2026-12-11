// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace Unicomp.Core.Cad.Kernel;

/// <summary>Lee un STL binario o ASCII como triángulos sueltos (3 vértices propios por triángulo), listo para <see cref="MeshSolid.FromTriangles"/>.</summary>
public static class StlReader
{
    public static (float[] Positions, uint[] Triangles) Read(string path) => Parse(File.ReadAllBytes(path));

    public static (float[] Positions, uint[] Triangles) Parse(ReadOnlySpan<byte> data)
    {
        // Un STL binario puede empezar por «solid» en su cabecera: manda que el tamaño case con el número de triángulos.
        if (data.Length >= 84)
        {
            uint count = BinaryPrimitives.ReadUInt32LittleEndian(data[80..]);
            if (84 + 50L * count == data.Length) return Binary(data, (int)count);
        }
        if (data.Length >= 5 && Encoding.ASCII.GetString(data[..5]) == "solid") return Ascii(Encoding.ASCII.GetString(data));
        throw new InvalidDataException("No es un STL: ni binario con su número de triángulos ni ASCII que empiece por «solid».");
    }

    private static (float[], uint[]) Binary(ReadOnlySpan<byte> data, int count)
    {
        float[] positions = new float[count * 9];
        for (int t = 0; t < count; t++)
        {
            ReadOnlySpan<byte> record = data.Slice(84 + 50 * t + 12, 36);
            for (int k = 0; k < 9; k++) positions[t * 9 + k] = BinaryPrimitives.ReadSingleLittleEndian(record[(4 * k)..]);
        }
        return (positions, Sequence(count * 3));
    }

    private static (float[], uint[]) Ascii(string text)
    {
        var positions = new List<float>();
        foreach (string raw in text.Split('\n'))
        {
            string line = raw.Trim();
            if (!line.StartsWith("vertex", StringComparison.Ordinal)) continue;
            string[] parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 4) throw new InvalidDataException($"Vértice mal escrito en el STL: «{line}».");
            for (int k = 1; k < 4; k++) positions.Add(float.Parse(parts[k], NumberStyles.Float, CultureInfo.InvariantCulture));
        }
        if (positions.Count % 9 != 0) throw new InvalidDataException("El STL tiene triángulos incompletos.");
        return ([.. positions], Sequence(positions.Count / 3));
    }

    private static uint[] Sequence(int n)
    {
        uint[] indices = new uint[n];
        for (int i = 0; i < n; i++) indices[i] = (uint)i;
        return indices;
    }
}
