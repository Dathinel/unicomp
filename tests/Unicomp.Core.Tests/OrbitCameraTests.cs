// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Numerics;
using Vector3 = System.Numerics.Vector3;
using Unicomp.Core.Geometry;

namespace Unicomp.Core.Tests;

public class OrbitCameraTests
{
    [Fact]
    public void View_puts_target_in_front_of_the_eye_at_distance()
    {
        var camera = new OrbitCamera { Target = new Vector3(1, 2, 3), Distance = 5 };
        Vector3 seen = Vector3.Transform(camera.Target, camera.View);
        Assert.Equal(0, seen.X, 1e-4);
        Assert.Equal(0, seen.Y, 1e-4);
        Assert.Equal(-5, seen.Z, 1e-4);
        Assert.Equal(5, Vector3.Distance(camera.Position, camera.Target), 1e-4);
    }

    [Fact]
    public void Projection_maps_near_and_far_to_zero_and_one()
    {
        var camera = new OrbitCamera();
        Matrix4x4 p = camera.Projection(16f / 9);
        Vector4 near = Vector4.Transform(new Vector4(0, 0, -OrbitCamera.Near, 1), p);
        Vector4 far = Vector4.Transform(new Vector4(0, 0, -OrbitCamera.Far, 1), p);
        Assert.Equal(0, near.Z / near.W, 1e-4);
        Assert.Equal(1, far.Z / far.W, 1e-4);
    }

    [Fact]
    public void Ray_through_screen_center_points_at_the_target()
    {
        var camera = new OrbitCamera { Target = new Vector3(0.1f, 0, 0.2f), Distance = 1 };
        Ray ray = camera.Ray(0, 0, 16f / 9);
        Assert.Equal(camera.Position, ray.Origin);
        Assert.Equal(1, ray.Direction.Length(), 1e-4);
        Assert.InRange(ray.DistanceTo(camera.Target), 0, 1e-3f);
    }

    [Fact]
    public void Orthographic_rays_are_parallel_and_start_where_the_screen_point_is()
    {
        var camera = new OrbitCamera { Distance = 0.3f };
        camera.TopView();
        Ray center = camera.Ray(0, 0, 1);
        Ray right = camera.Ray(0.5f, 0, 1);
        Assert.InRange(Vector3.Dot(center.Direction, right.Direction), 0.9999f, 1);
        // Medio ancho de pantalla a la derecha: la mitad del alto visible (2·d·tan(fov/2)) / 2.
        float expected = 0.5f * camera.Distance * MathF.Tan(camera.FieldOfView / 2);
        var hitCenter = center.At(center.HitPlaneY(0)!.Value);
        var hitRight = right.At(right.HitPlaneY(0)!.Value);
        Assert.Equal(expected, Vector3.Distance(hitCenter, hitRight), 1e-3);
    }

    [Fact]
    public void Orbit_clamps_pitch_and_zoom_clamps_distance()
    {
        var camera = new OrbitCamera();
        camera.Orbit(0, 10);
        Assert.True(camera.Pitch < MathF.PI / 2);
        camera.Zoom(1000);
        Assert.Equal(OrbitCamera.MinDistance, camera.Distance);
        camera.Zoom(-1000);
        Assert.Equal(OrbitCamera.MaxDistance, camera.Distance);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ZoomAt_keeps_the_point_under_the_cursor_still(bool orthographic)
    {
        var camera = new OrbitCamera { Distance = 0.5f };
        if (orthographic) camera.TopView();
        const float ndcX = 0.6f, ndcY = -0.4f, aspect = 16f / 9;
        Ray before = camera.Ray(ndcX, ndcY, aspect);
        Vector3 anchor = before.At(before.HitPlaneY(0)!.Value);
        camera.ZoomAt(3, anchor);
        Assert.Equal(0.5f * MathF.Pow(0.9f, 3), camera.Distance, 1e-5);
        Ray after = camera.Ray(ndcX, ndcY, aspect);
        Assert.InRange(Vector3.Distance(after.At(after.HitPlaneY(0)!.Value), anchor), 0, 1e-4f);
    }

    [Fact]
    public void Pan_moves_target_in_the_screen_plane_and_keeps_distance()
    {
        var camera = new OrbitCamera { Distance = 2 };
        Vector3 oldTarget = camera.Target;
        Vector3 before = camera.Position - camera.Target;
        camera.Pan(0.5f, 0.25f);
        Assert.Equal(before, camera.Position - camera.Target);
        // La escena sigue al ratón: arrastrar a la derecha y abajo deja el punto anterior a la derecha y abajo del centro.
        Vector3 seen = Vector3.Transform(oldTarget, camera.View);
        Assert.True(seen.X > 0);
        Assert.True(seen.Y < 0);
    }
}
