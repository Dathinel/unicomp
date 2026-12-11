// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Vector4 = System.Numerics.Vector4;
using Vec3 = System.Numerics.Vector3;
using Unicomp.Core.Geometry;
using Unicomp.Core.Layout3D;

namespace Unicomp.Core.Tests;

public class RayTests
{
    [Fact]
    public void Plane_hit_returns_point_on_the_plane_or_null()
    {
        var ray = new Ray(new Vec3(0, 1, 0), Vec3.Normalize(new Vec3(1, -1, 0)));
        float t = ray.HitPlaneY(0)!.Value;
        Assert.Equal(1, ray.At(t).X, 1e-5);
        Assert.Equal(0, ray.At(t).Y, 1e-5);
        Assert.Null(ray.HitPlaneY(2));
        Assert.Null(new Ray(Vec3.Zero, Vec3.UnitX).HitPlaneY(1));
    }

    [Fact]
    public void Aabb_hit_from_outside_inside_and_miss()
    {
        var box = new Aabb(new Vector3(-1, -1, -1), new Vector3(1, 1, 1));
        Assert.Equal(4, new Ray(new Vec3(0, 0, 5), -Vec3.UnitZ).HitAabb(box)!.Value, 1e-5);
        Assert.Equal(0, new Ray(Vec3.Zero, Vec3.UnitX).HitAabb(box)!.Value, 1e-5);
        Assert.Null(new Ray(new Vec3(0, 3, 5), -Vec3.UnitZ).HitAabb(box));
        Assert.Null(new Ray(new Vec3(0, 0, 5), Vec3.UnitZ).HitAabb(box));
        var placed = new Aabb(new Vector3(0, 0, 0), new Vector3(2, 1, 1)).Placed(new Vec3(10, 0, 0), 90);
        Assert.Equal(10, placed.Min.X, 1e-5);
        Assert.Equal(11, placed.Max.X, 1e-5);
        Assert.Equal(-2, placed.Min.Z, 1e-5);
        Assert.Equal(0, placed.Max.Z, 1e-5);
    }

    [Fact]
    public void Tube_follows_the_route_at_its_radius()
    {
        var route = WireRoute.Build(WireShape.Arc, new Vector3(0, 0, 0), Vector3.Up, new Vector3(0.05f, 0, 0), Vector3.Up, []);
        var mesh = TubeMesh.Build(route, 0.001f, Vector4.One, segments: 10, sides: 6);
        Assert.Equal(11 * 6, mesh.Positions.Count);
        Assert.Equal(10 * 6 * 6, mesh.Indices.Count);
        Assert.All(mesh.Indices, i => Assert.True(i < mesh.Positions.Count));
        for (int s = 0; s <= 10; s++)
        {
            var center = route.At(s / 10f).ToNumerics();
            for (int k = 0; k < 6; k++) Assert.Equal(0.001f, Vec3.Distance(center, mesh.Positions[s * 6 + k]), 1e-6);
        }
        Assert.True(mesh.Max.Y > 0.01f);
    }

    [Fact]
    public void Floor_rectangles_overlap_by_their_turned_shape_not_by_their_envelope()
    {
        var square = new FloorRect(0, 0, 1, 1);
        Assert.False(square.Overlaps(new FloorRect(2, 0, 1, 1)));
        Assert.True(square.Overlaps(new FloorRect(1.9f, 0, 1, 1)));
        // Girado 45° llega con la punta a 1,414.
        var turned = new FloorRect(0, 0, 1, 1, 45);
        Assert.True(turned.Overlaps(new FloorRect(2.3f, 0, 1, 1)));
        Assert.False(turned.Overlaps(new FloorRect(2.5f, 0, 1, 1)));
        // En la esquina vacía de su envolvente cabe otro.
        Assert.False(turned.Overlaps(new FloorRect(1.6f, 1.6f, 0.5f, 0.5f)));
        Assert.True(new FloorRect(1.6f, 1.6f, 0.5f, 0.5f).Overlaps(new FloorRect(0, 0, 1.5f, 1.5f)));
    }
}
