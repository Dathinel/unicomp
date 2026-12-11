// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Numerics;
using Unicomp.App.Gpu;
using Unicomp.Core.Geometry;
using Vector3 = System.Numerics.Vector3;

namespace Unicomp.App.Tests;

public class AnimationRenderGpuTests
{
    [Fact]
    public void Offline_ring_returns_every_frame_in_order_with_alpha_and_cleans_up_on_cancel()
    {
        using var gpu = GpuDevice.Create();
        using var renderer = new SceneRenderer(gpu);
        var camera = new OrbitCamera();
        var frames = new List<long>();
        renderer.RenderOffline(32, 32, 0, 7, _ => camera, _ => { }, (n, pixels) =>
        {
            frames.Add(n);
            Assert.Equal(32 * 32 * 4, pixels.Length);
            Assert.All(pixels, p => Assert.Equal(0, p));
        }, CancellationToken.None);
        Assert.Equal(Enumerable.Range(0, 7).Select(i => (long)i), frames);
        using var stop = new CancellationTokenSource();
        Assert.Throws<OperationCanceledException>(() => renderer.RenderOffline(32, 32, 0, 7, _ => camera,
            _ => stop.Cancel(), (_, _) => { }, stop.Token));
        int count = 0;
        renderer.RenderOffline(32, 32, 0, 1, _ => camera, _ => { }, (_, _) => count++, CancellationToken.None);
        Assert.Equal(1, count);
    }

    [Fact]
    public void Offline_render_paints_geometry_over_a_transparent_background()
    {
        using var gpu = GpuDevice.Create();
        using var renderer = new SceneRenderer(gpu);
        var mesh = new TriangleMesh(
            [new(-0.05f, -0.05f, 0), new(0, 0.05f, 0), new(0.05f, -0.05f, 0)],
            [Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ], [Vector4.One, Vector4.One, Vector4.One], [0, 1, 2]);
        using var uploaded = renderer.Upload(mesh);
        var camera = new OrbitCamera { Yaw = 0, Pitch = 0, Distance = 0.2f };
        renderer.RenderOffline(64, 64, 0, 1, _ => camera,
            _ => renderer.Draw(uploaded, Matrix4x4.Identity, Vector4.One), (_, pixels) =>
            {
                Assert.Equal(0, pixels[3]);
                Assert.Equal(255, pixels[(32 * 64 + 32) * 4 + 3]);
            }, CancellationToken.None);
    }
}
