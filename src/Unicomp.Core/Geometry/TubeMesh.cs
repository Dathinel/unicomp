// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Numerics;
using Unicomp.Core.Layout3D;
using Vec3 = System.Numerics.Vector3;

namespace Unicomp.Core.Geometry;

/// <summary>Tubo de un color a lo largo de la ruta de un cable: un anillo de <c>sides</c> vértices por punto de <see cref="WireRoute.Sample"/> (el arco en <c>segments</c> tramos; las poligonales en sus vértices, con la esquina a inglete).</summary>
public static class TubeMesh
{
    public static TriangleMesh Build(WireRoute route, float radius, Vector4 color, int segments = 24, int sides = 8)
    {
        ArgumentNullException.ThrowIfNull(route);
        var centers = route.Sample(segments);
        var positions = new List<Vec3>(centers.Count * sides);
        var normals = new List<Vec3>(positions.Capacity);
        var indices = new List<uint>((centers.Count - 1) * sides * 6);
        for (int s = 0; s < centers.Count; s++)
        {
            var center = centers[s].ToNumerics();
            var tangent = (centers[Math.Min(centers.Count - 1, s + 1)] - centers[Math.Max(0, s - 1)]).ToNumerics();
            tangent = tangent.Length() < 1e-9f ? Vec3.UnitY : Vec3.Normalize(tangent);
            var helper = MathF.Abs(tangent.Y) < 0.9f ? Vec3.UnitY : Vec3.UnitX;
            var n = Vec3.Normalize(Vec3.Cross(helper, tangent));
            var b = Vec3.Cross(tangent, n);
            for (int k = 0; k < sides; k++)
            {
                float a = k * 2 * MathF.PI / sides;
                var normal = n * MathF.Cos(a) + b * MathF.Sin(a);
                positions.Add(center + normal * radius);
                normals.Add(normal);
            }
            if (s == 0) continue;
            uint ring = (uint)((s - 1) * sides), next = (uint)(s * sides);
            for (int k = 0; k < sides; k++)
            {
                uint k1 = (uint)((k + 1) % sides);
                indices.AddRange([ring + (uint)k, next + (uint)k, next + k1, ring + (uint)k, next + k1, ring + k1]);
            }
        }
        return new TriangleMesh(positions, normals, Enumerable.Repeat(color, positions.Count).ToList(), indices);
    }
}
