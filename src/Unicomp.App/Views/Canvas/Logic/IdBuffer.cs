// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Numerics;
using System.Runtime.CompilerServices;
using Unicomp.Core.Geometry;
using Unicomp.Core.Mechanics;

namespace Unicomp.App.Views.Canvas.Logic;

/// <summary>Lo que hay bajo un píxel del búfer de identificadores: la pieza de la escena (desde 1) y su cara (desde 1); (0, 0) es el fondo.</summary>
internal readonly record struct IdHit(int Item, int Face)
{
    public bool IsEmpty => Item == 0;
}

/// <summary>
/// El búfer de identificadores de cara del 3D (diseno-cad.md §8.5), sin WinUI: la malla de ids de cada pieza (sopa de triángulos con la
/// cara en el color), la lectura de un píxel y la de un rectángulo (selección por caja). Las caras de una malla son las del kernel si
/// alguien las registró (piezas modeladas) o las de <see cref="MeshFaces.Segment"/>.
/// </summary>
internal static class IdBuffer
{
    private static readonly ConditionalWeakTable<TriangleMesh, int[]> Faces = new();
    private static readonly ConditionalWeakTable<TriangleMesh, List<MeshFace>> Fitted = new();

    /// <summary>La cara (desde 0) de cada triángulo de una malla, dada por quien la hizo (la teselación del kernel trae la suya).</summary>
    public static void Register(TriangleMesh mesh, int[] faceOfTriangle) => Faces.AddOrUpdate(mesh, faceOfTriangle);

    /// <summary>La cara (desde 0) de cada triángulo.</summary>
    public static int[] FacesOf(TriangleMesh mesh)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        if (Faces.TryGetValue(mesh, out var known)) return known;
        var (faceOf, faces) = MeshFaces.Segment(mesh);
        Fitted.AddOrUpdate(mesh, faces);
        Faces.AddOrUpdate(mesh, faceOf);
        return faceOf;
    }

    /// <summary>Las caras ajustadas (plano o eje) de una malla sin B-rep; null si sus caras vienen del kernel.</summary>
    public static List<MeshFace>? FittedFaces(TriangleMesh mesh)
    {
        FacesOf(mesh);
        return Fitted.TryGetValue(mesh, out var faces) ? faces : null;
    }

    /// <summary>La malla de ids: cada triángulo con sus vértices propios y la cara (desde 1) en R (bajo) y G (alto) del color.</summary>
    public static TriangleMesh IdMesh(TriangleMesh mesh)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        var faces = FacesOf(mesh);
        int n = mesh.Indices.Count;
        var positions = new System.Numerics.Vector3[n];
        var normals = new System.Numerics.Vector3[n];
        var colors = new Vector4[n];
        var indices = new uint[n];
        for (int i = 0; i < n; i++)
        {
            int v = (int)mesh.Indices[i];
            int face = (i / 3 < faces.Length ? faces[i / 3] : -1) + 1;
            positions[i] = mesh.Positions[v];
            normals[i] = mesh.Normals[v];
            colors[i] = new Vector4((face & 0xFF) / 255f, ((face >> 8) & 0xFF) / 255f, 0, 0);
            indices[i] = (uint)i;
        }
        return new TriangleMesh(positions, normals, colors, indices);
    }

    /// <summary>Los triángulos de una cara (desde 0), para pintarla resaltada encima.</summary>
    public static TriangleMesh FaceMesh(TriangleMesh mesh, int face, Vector4 color)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        var faces = FacesOf(mesh);
        var positions = new List<System.Numerics.Vector3>();
        var normals = new List<System.Numerics.Vector3>();
        for (int t = 0; t < faces.Length; t++)
        {
            if (faces[t] != face) continue;
            for (int k = 0; k < 3; k++)
            {
                int v = (int)mesh.Indices[t * 3 + k];
                positions.Add(mesh.Positions[v]);
                normals.Add(mesh.Normals[v]);
            }
        }
        return new TriangleMesh(positions, normals, Enumerable.Repeat(color, positions.Count).ToList(), [.. Enumerable.Range(0, positions.Count).Select(i => (uint)i)]);
    }

    /// <summary>El id del píxel (x, y) de un búfer BGRA de <paramref name="width"/> de ancho.</summary>
    public static IdHit At(ReadOnlySpan<byte> bgra, int width, int height, int x, int y)
    {
        if (x < 0 || y < 0 || x >= width || y >= height) return default;
        int o = (y * width + x) * 4;
        return new IdHit(bgra[o] | bgra[o + 3] << 8, bgra[o + 2] | bgra[o + 1] << 8);
    }

    /// <summary>Lo que se ve dentro del rectángulo (píxeles, en el búfer), con un píxel de cada uno (para lanzar un rayo por él).</summary>
    public static Dictionary<IdHit, (int X, int Y)> Region(ReadOnlySpan<byte> bgra, int width, int height, int x0, int y0, int x1, int y1)
    {
        var found = new Dictionary<IdHit, (int, int)>();
        (x0, x1) = (Math.Clamp(Math.Min(x0, x1), 0, width - 1), Math.Clamp(Math.Max(x0, x1), 0, width - 1));
        (y0, y1) = (Math.Clamp(Math.Min(y0, y1), 0, height - 1), Math.Clamp(Math.Max(y0, y1), 0, height - 1));
        for (int y = y0; y <= y1; y++)
            for (int x = x0; x <= x1; x++)
            {
                var id = At(bgra, width, height, x, y);
                if (!id.IsEmpty) found.TryAdd(id, (x, y));
            }
        return found;
    }

    /// <summary>
    /// Selección por caja (como en SolidWorks): de izquierda a derecha, ventana (solo lo que cae entero dentro: todas sus esquinas
    /// proyectadas); de derecha a izquierda, cruce (lo que se ve dentro, aunque sea en parte).
    /// </summary>
    public static bool Window(int startX, int endX) => endX >= startX;
}
