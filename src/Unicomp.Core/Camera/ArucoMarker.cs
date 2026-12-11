// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Numerics;
using Unicomp.Core.Geometry;
using Vec3 = System.Numerics.Vector3;

namespace Unicomp.Core.Camera;

/// <summary>
/// Marcadores ArUco del diccionario <c>DICT_4X4_50</c> de OpenCV (los 50 patrones, sacados de <c>cv2.aruco.generateImageMarker</c>) y su
/// malla para ponerlos en la escena: un cuadrado de 6 × 6 celdas (borde negro de una celda y 4 × 4 de datos) con un margen blanco, tendido
/// en el plano XZ con la cara hacia +Y. Visto desde arriba con el arriba de la imagen hacia −Z, sale derecho: la celda (columna c, fila r)
/// está en x = (c + ½ − 3)·celda, z = (r + ½ − 3)·celda.
/// </summary>
public static class ArucoMarker
{
    public const int Count = 50;

    /// <summary>Lado de la rejilla de celdas con su borde.</summary>
    public const int Cells = 6;

    // Bit (fila · 4 + columna) = celda blanca de los 4 × 4 de datos.
    private static readonly ushort[] Patterns =
    [
        0x4CAD, 0x59F0, 0xB4CC, 0x6299, 0x792A, 0xB39E, 0x7479, 0x4F23, 0x5B7F, 0x6AF3, 0x899F, 0xE588, 0xED70, 0xF054, 0x8D24, 0x7C64,
        0xA662, 0x0066, 0x7A36, 0xF56E, 0xD161, 0xD40D, 0xAB33, 0x41BB, 0xE27F, 0x8E29, 0x2735, 0x2AA5, 0xC484, 0xF62C, 0xA822, 0x4DEA,
        0xF379, 0xD30F, 0x7510, 0x9490, 0xAE18, 0xFF20, 0x6FB0, 0x5A38, 0x18E8, 0x1454, 0x314C, 0x4D1C, 0x1724, 0xD774, 0xFCB4, 0x26D2,
        0x740A, 0xC80A,
    ];

    /// <summary>¿La celda (columna, fila) de la rejilla de 6 × 6 es blanca? El borde es negro.</summary>
    public static bool IsWhite(int id, int column, int row)
    {
        if (id is < 0 or >= Count) throw new ArgumentOutOfRangeException(nameof(id), "El diccionario 4x4_50 tiene los marcadores 0 a 49.");
        if (column is < 1 or > 4 || row is < 1 or > 4) return false;
        return (Patterns[id] >> ((row - 1) * 4 + column - 1) & 1) != 0;
    }

    /// <summary>Las esquinas del marcador (arriba izquierda, arriba derecha, abajo derecha, abajo izquierda, como las da <c>detectMarkers</c>) en su marco local, en metros.</summary>
    public static Vec3[] Corners(double sideMeters)
    {
        float h = (float)(sideMeters / 2);
        return [new(-h, 0, -h), new(h, 0, -h), new(h, 0, h), new(-h, 0, h)];
    }

    /// <summary>La malla del marcador de lado <paramref name="sideMeters"/> (la rejilla de 6 × 6 celdas) con un margen blanco de <paramref name="marginMeters"/>.</summary>
    public static TriangleMesh Mesh(int id, double sideMeters, double marginMeters = 0.01)
    {
        var positions = new List<Vec3>();
        var colors = new List<Vector4>();
        var indices = new List<uint>();
        var white = new Vector4(1, 1, 1, 1);
        var black = new Vector4(0.02f, 0.02f, 0.02f, 1);
        void Quad(float x0, float z0, float x1, float z1, Vector4 color)
        {
            uint first = (uint)positions.Count;
            positions.AddRange([new Vec3(x0, 0, z0), new Vec3(x1, 0, z0), new Vec3(x1, 0, z1), new Vec3(x0, 0, z1)]);
            colors.AddRange([color, color, color, color]);
            indices.AddRange([first, first + 2, first + 1, first, first + 3, first + 2]);
        }

        float cell = (float)(sideMeters / Cells), half = (float)(sideMeters / 2), outer = half + (float)marginMeters;
        // El margen son cuatro franjas que no tocan las celdas: nada se pisa y no hay lucha de profundidad.
        Quad(-outer, -outer, outer, -half, white);
        Quad(-outer, half, outer, outer, white);
        Quad(-outer, -half, -half, half, white);
        Quad(half, -half, outer, half, white);
        for (int r = 0; r < Cells; r++)
            for (int c = 0; c < Cells; c++)
                Quad((c - 3) * cell, (r - 3) * cell, (c - 2) * cell, (r - 2) * cell, IsWhite(id, c, r) ? white : black);
        var normals = Enumerable.Repeat(Vec3.UnitY, positions.Count).ToList();
        return new TriangleMesh(positions, normals, colors, indices);
    }
}
