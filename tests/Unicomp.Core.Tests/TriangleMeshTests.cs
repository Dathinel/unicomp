// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Numerics;
using Vec3 = System.Numerics.Vector3;
using Unicomp.Core.Catalog;
using Unicomp.Core.Geometry;

namespace Unicomp.Core.Tests;

public class TriangleMeshTests
{
    [Fact]
    public void Fc51_flattens_to_triangles_in_meters()
    {
        var mesh = TriangleMesh.FromGlb(GlbReader.Read(Path.Combine(AppContext.BaseDirectory, "Datos", "FC-51.glb")));
        Assert.Equal(0, mesh.Indices.Count % 3);
        Assert.True(mesh.Indices.Count >= 3);
        Assert.Equal(mesh.Positions.Count, mesh.Normals.Count);
        Assert.Equal(mesh.Positions.Count, mesh.Colors.Count);
        Assert.All(mesh.Indices, i => Assert.True(i < mesh.Positions.Count));
        // El catálogo dice 39,2 x 14,0 x 10,4 mm en marco de Blender; en glTF el ancho sigue en x.
        Assert.InRange(mesh.Max.X - mesh.Min.X, 0.035f, 0.045f);
    }

    [Fact]
    public void Combine_offsets_positions_and_reindexes()
    {
        var a = new TriangleMesh([new(0, 0, 0), new(1, 0, 0), new(0, 1, 0)], [Vec3.UnitZ, Vec3.UnitZ, Vec3.UnitZ], [Vector4.One, Vector4.One, Vector4.One], [0u, 1u, 2u]);
        var b = new TriangleMesh([new(0, 0, 0), new(0, 0, 1)], [Vec3.UnitY, Vec3.UnitY], [Vector4.Zero, Vector4.Zero], [1u, 0u, 1u]);
        var m = TriangleMesh.Combine([(a, Vec3.Zero), (b, new Vec3(5, 0, 0))]);
        Assert.Equal(5, m.Positions.Count);
        Assert.Equal(new Vec3(5, 0, 1), m.Positions[4]);
        Assert.Equal([0u, 1u, 2u, 4u, 3u, 4u], m.Indices);
        Assert.Equal(new Vec3(5, 1, 1), m.Max);
    }
}
