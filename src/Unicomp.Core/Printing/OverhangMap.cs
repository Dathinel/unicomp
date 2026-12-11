// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Numerics;
using Unicomp.Core.Geometry;
using Unicomp.Core.Mechanics;

namespace Unicomp.Core.Printing;

/// <summary>
/// El mapa de voladizos para el 3D (diseno-cad.md §9): la malla de la pieza en metros, con normal plana, cada triángulo teñido según
/// <see cref="BuildAnalysis.Facets"/>: rojo pide soporte, ámbar cerca del límite o voladizo corto, azul puente, verde apoya en la cama.
/// </summary>
public static class OverhangMap
{
    public static readonly Vector4 Overhang = new(0.86f, 0.2f, 0.18f, 1);
    public static readonly Vector4 Near = new(0.95f, 0.66f, 0.15f, 1);
    public static readonly Vector4 Bridge = new(0.25f, 0.5f, 0.95f, 1);
    public static readonly Vector4 Bed = new(0.25f, 0.7f, 0.35f, 1);

    public static Vector4 ColorOf(Facet f, Vector4 plain) => f switch
    {
        Facet.Overhang => Overhang,
        Facet.Near => Near,
        Facet.Bridge => Bridge,
        Facet.Bed => Bed,
        _ => plain,
    };

    /// <summary>Los triángulos de la malla, en el mismo orden que <c>MechanicsMesh.FromPartMesh</c> (sin los degenerados), con su color.</summary>
    public static TriangleMesh Build(PartMesh mesh, BuildAnalysis analysis, Vector4 plain)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        ArgumentNullException.ThrowIfNull(analysis);
        var positions = new List<System.Numerics.Vector3>(mesh.Triangles.Length);
        var normals = new List<System.Numerics.Vector3>(mesh.Triangles.Length);
        var colors = new List<Vector4>(mesh.Triangles.Length);
        for (int k = 0; k < mesh.TriangleCount; k++)
        {
            System.Numerics.Vector3 a = mesh.Vertex((int)mesh.Triangles[3 * k]), b = mesh.Vertex((int)mesh.Triangles[3 * k + 1]), c = mesh.Vertex((int)mesh.Triangles[3 * k + 2]);
            var n = System.Numerics.Vector3.Cross(b - a, c - a);
            if (n.LengthSquared() < 1e-20f) continue;
            n = System.Numerics.Vector3.Normalize(n);
            positions.AddRange([a * 0.001f, b * 0.001f, c * 0.001f]);
            normals.AddRange([n, n, n]);
            var color = ColorOf(k < analysis.Facets.Count ? analysis.Facets[k] : Facet.Plain, plain);
            colors.AddRange([color, color, color]);
        }

        return new TriangleMesh(positions, normals, colors, [.. Enumerable.Range(0, positions.Count).Select(i => (uint)i)]);
    }
}
