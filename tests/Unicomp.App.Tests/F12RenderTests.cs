// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Numerics;
using Unicomp.App.Gpu;
using Unicomp.Core.Geometry;
using Unicomp.Core.Meshes;
using Vec3 = System.Numerics.Vector3;

namespace Unicomp.App.Tests;

public class F12RenderTests
{
    [Fact]
    public void PBR_cambia_el_color_la_rugosidad_y_la_opacidad_en_D3D()
    {
        using var gpu = GpuDevice.Create(); using var renderer = new SceneRenderer(gpu);
        var mesh = new TriangleMesh([new(-.05f, -.05f, 0), new(0, .05f, 0), new(.05f, -.05f, 0)],
            [Vec3.UnitZ, Vec3.UnitZ, Vec3.UnitZ], [Vector4.One, Vector4.One, Vector4.One], [0, 1, 2]);
        var camera = new OrbitCamera { Yaw = 0, Pitch = 0, Distance = .2f };
        byte[] Render(PbrSurface material)
        {
            mesh.Surface = material; using var uploaded = renderer.Upload(mesh);
            return renderer.RenderToTexture(64, 64, camera, () => renderer.Draw(uploaded, Matrix4x4.Identity, Vector4.One));
        }
        byte[] red = Render(new() { BaseColor = [1, 0, 0, 1] });
        byte[] blue = Render(new() { BaseColor = [0, 0, 1, 1] });
        Assert.False(red.SequenceEqual(blue));
        byte[] metal = Render(new() { BaseColor = [.5f, .5f, .5f, 1], Metallic = 1, Roughness = .1f });
        byte[] plastic = Render(new() { BaseColor = [.5f, .5f, .5f, 1], Metallic = 0, Roughness = .9f });
        Assert.False(metal.SequenceEqual(plastic));
        byte[] transparent = Render(new() { BaseColor = [1, 0, 0, .5f] });
        Assert.InRange(transparent[(32 * 64 + 32) * 4 + 3], (byte)120, (byte)136);
        var green = new byte[] { 0, 255, 0, 255 };
        byte[] png = Services.Thumbnails.PngWriter.Encode(green, 1, 1);
        byte[] textured = Render(new() { BaseColor = [1, 1, 1, 1], ColorTexture = png });
        int center = (32 * 64 + 32) * 4;
        Assert.True(textured[center + 1] > textured[center + 2]);
    }
}
