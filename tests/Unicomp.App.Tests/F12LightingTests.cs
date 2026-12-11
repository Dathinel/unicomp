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

public class F12LightingTests
{
    [Theory]
    [InlineData(Windows.System.VirtualKey.B, true, "bevel")]
    [InlineData(Windows.System.VirtualKey.R, true, "loop")]
    [InlineData(Windows.System.VirtualKey.R, false, "rotate")]
    [InlineData(Windows.System.VirtualKey.G, false, "move")]
    [InlineData(Windows.System.VirtualKey.S, false, "scale")]
    [InlineData(Windows.System.VirtualKey.E, false, "extrude")]
    [InlineData(Windows.System.VirtualKey.I, false, "inset")]
    [InlineData(Windows.System.VirtualKey.S, true, null)]
    public void Los_atajos_de_malla_distinguen_Control(Windows.System.VirtualKey key, bool control, string? expected) =>
        Assert.Equal(expected, Unicomp.App.Views.Mechanics.Logic.PartPanel.MeshShortcut(key, control));

    [AgxFact]
    public void Cuatro_luces_suman_y_el_HDRI_funciona_sin_luces_directas()
    {
        using var gpu = GpuDevice.Create(); using var renderer = new SceneRenderer(gpu);
        var mesh = new TriangleMesh([new(-.05f, -.05f, 0), new(0, .05f, 0), new(.05f, -.05f, 0)],
            [Vec3.UnitZ, Vec3.UnitZ, Vec3.UnitZ], [Vector4.One, Vector4.One, Vector4.One], [0, 1, 2]);
        using var uploaded = renderer.Upload(mesh);
        var camera = new OrbitCamera { Yaw = 0, Pitch = 0, Distance = .2f };
        void Draw() => renderer.Draw(uploaded, Matrix4x4.Identity, Vector4.One);
        byte[] Render(SceneLighting lighting)
        {
            renderer.Lighting = lighting;
            renderer.PrepareShadows(camera, Draw);
            return renderer.RenderToTexture(64, 64, camera, Draw);
        }
        var light = new SceneLight { Kind = LightKind.Sun, Direction = [0, 0, -1], Energy = .15f };
        var lighting = new SceneLighting { Lights = [light], Shadows = false, Ambient = 0 };
        int center = (32 * 64 + 32) * 4;
        byte[] single = Render(lighting);
        byte[] four = Render(lighting with { Lights = [light, light, light, light] });
        float low = 0, high = 10;
        for (int i = 0; i < 30; i++)
        {
            float middle = (low + high) / 2;
            if (Unicomp.Core.Animation.Agx.Transform(new(middle)).Z < single[center] / 255f) low = middle;
            else high = middle;
        }
        float expected = Unicomp.Core.Animation.Agx.Transform(new((low + high) * 2)).Z * 255;
        Assert.InRange((float)four[center], expected - 3, expected + 3);
        byte[] hdr = [.. System.Text.Encoding.ASCII.GetBytes("#?RADIANCE\nFORMAT=32-bit_rle_rgbe\n\n-Y 1 +X 1\n"), 0, 128, 0, 129];
        byte[] environment = Render(new() { Lights = [], Ambient = 1, Hdri = hdr });
        Assert.True(environment[center + 1] > environment[center] + 100);
        byte[] plain = Render(new() { Lights = [], Ambient = .2f });
        Assert.Equal(plain[center], plain[center + 1]);
    }

    [Fact]
    public void Sin_luces_se_conserva_el_pixel_Lambert_anterior_y_no_quedan_sombras()
    {
        using var gpu = GpuDevice.Create(); using var renderer = new SceneRenderer(gpu);
        var mesh = new TriangleMesh([new(-.05f, -.05f, 0), new(0, .05f, 0), new(.05f, -.05f, 0)],
            [Vec3.UnitZ, Vec3.UnitZ, Vec3.UnitZ], [Vector4.One, Vector4.One, Vector4.One], [0, 1, 2]);
        using var uploaded = renderer.Upload(mesh);
        var camera = new OrbitCamera { Yaw = 0, Pitch = 0, Distance = .2f };
        void Draw() => renderer.Draw(uploaded, Matrix4x4.Identity, Vector4.One);
        byte[] before = renderer.RenderToTexture(64, 64, camera, Draw);
        int center = (32 * 64 + 32) * 4;
        int expected = (int)MathF.Round(255 * (.3f + .7f * MathF.Abs(Vec3.Normalize(new(-.5f, -1, -.7f)).Z)));
        Assert.InRange((int)before[center], expected - 1, expected + 1);
        Assert.Equal((byte)255, before[center + 3]);
        renderer.Lighting = new SceneLighting();
        renderer.PrepareShadows(camera, Draw);
        renderer.Lighting = null;
        renderer.PrepareShadows(camera, Draw);
        Assert.Equal(before, renderer.RenderToTexture(64, 64, camera, Draw));
    }

    [AgxFact]
    public void La_caja_proyecta_una_sombra_sobre_el_plano()
    {
        using var gpu = GpuDevice.Create(); using var renderer = new SceneRenderer(gpu);
        var plane = new TriangleMesh([new(-.09f, -.09f, 0), new(-.09f, .09f, 0), new(.09f, .09f, 0), new(.09f, -.09f, 0)],
            [Vec3.UnitZ, Vec3.UnitZ, Vec3.UnitZ, Vec3.UnitZ], [Vector4.One, Vector4.One, Vector4.One, Vector4.One], [0, 1, 2, 0, 2, 3]);
        using var ground = renderer.Upload(plane);
        using var box = renderer.Upload(TriangleMesh.FromGlb(GlbReader.Read(GlbWriter.Write(EditMesh.Cube(30).Triangulate()))));
        var camera = new OrbitCamera { Yaw = 0, Pitch = 0, Distance = .3f };
        void Box() => renderer.Draw(box, Matrix4x4.CreateTranslation(0, 0, .03f), Vector4.One);
        void Draw() { renderer.Draw(ground, Matrix4x4.Identity, Vector4.One); Box(); }
        byte[] mask = renderer.RenderToTexture(128, 128, camera, Box);
        var lighting = new SceneLighting { Ambient = .1f, Shadows = false,
            Lights = [new() { Kind = LightKind.Sun, Direction = [.8f, -.4f, -1], Energy = .7f }] };
        renderer.Lighting = lighting;
        renderer.PrepareShadows(camera, Draw);
        byte[] bright = renderer.RenderToTexture(128, 128, camera, Draw);
        renderer.Lighting = lighting with { Shadows = true };
        renderer.PrepareShadows(camera, Draw);
        byte[] shadow = renderer.RenderToTexture(128, 128, camera, Draw);
        int darker = 0, unchanged = 0;
        for (int p = 0; p < mask.Length; p += 4)
        {
            if (mask[p + 3] != 0 || bright[p + 3] != 255) continue;
            if (bright[p] - shadow[p] > 15) darker++;
            if (bright[p] == shadow[p]) unchanged++;
        }
        Assert.True(darker > 10, $"Píxeles del plano bajo sombra: {darker}");
        Assert.True(unchanged > 10);
    }

    [AgxFact]
    public void Las_luces_y_las_sombras_cambian_el_render_sin_abrir_ventanas()
    {
        using var gpu = GpuDevice.Create(); using var renderer = new SceneRenderer(gpu);
        var mesh = new TriangleMesh([new(-.05f, -.05f, 0), new(0, .05f, 0), new(.05f, -.05f, 0)],
            [Vec3.UnitZ, Vec3.UnitZ, Vec3.UnitZ], [Vector4.One, Vector4.One, Vector4.One], [0, 1, 2])
            { Surface = new() { BaseColor = [1, 1, 1, 1] } };
        using var uploaded = renderer.Upload(mesh);
        var camera = new OrbitCamera { Yaw = 0, Pitch = 0, Distance = .2f };
        byte[] Render(LightKind kind, float energy)
        {
            renderer.Lighting = new() { Lights = [new() { Kind = kind, Position = [0, 0, .15f], Direction = [0, 0, -1], Energy = energy }] };
            return renderer.RenderToTexture(64, 64, camera, () => renderer.Draw(uploaded, Matrix4x4.Identity, Vector4.One));
        }
        byte[] dark = Render(LightKind.Sun, 0);
        foreach (LightKind kind in Enum.GetValues<LightKind>()) Assert.False(dark.SequenceEqual(Render(kind, 1)));
    }
}
