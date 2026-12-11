// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Numerics;
using Unicomp.App.Gpu;
using Unicomp.App.Services.Animation;
using Unicomp.App.Services.Thumbnails;
using Unicomp.Core.Animation;
using Unicomp.Core.Editor;
using Unicomp.Core.Geometry;
using Unicomp.Core.Meshes;
using Vector3 = System.Numerics.Vector3;

namespace Unicomp.App.Tests;

public class FinalPreviewMatchTests(Xunit.Abstractions.ITestOutputHelper output)
{
    private static readonly OrbitCamera Camera = new() { Yaw = 0, Pitch = 0, Distance = .2f };
    private static TriangleMesh Triangle(PbrSurface? surface) => new(
        [new(-.1f, -.1f, 0), new(0, .15f, 0), new(.1f, -.1f, 0)],
        [Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ], [new(.8f, .3f, .2f, 1), new(.8f, .3f, .2f, 1), new(.8f, .3f, .2f, 1)], [0, 1, 2]) { Surface = surface };

    private static (Vector3 Preview, Vector3 Final) Render(SceneRenderer renderer, GpuMesh mesh, SceneLighting? lighting)
    {
        void Draw() => renderer.Draw(mesh, Matrix4x4.Identity, Vector4.One);
        renderer.Lighting = lighting ?? SceneLighting.Studio;
        renderer.PrepareShadows(Camera, Draw);
        byte[] preview = renderer.RenderToTexture(64, 64, Camera, Draw), final = [];
        renderer.Lighting = lighting;
        renderer.RenderOffline(64, 64, 0, 1, _ => Camera, _ => Draw(), (_, pixels) => final = pixels, CancellationToken.None,
            new() { Samples = 1, AmbientOcclusion = false, ShadowPlane = false, Transparent = true, Shadows = false });
        return (Mean(preview), Mean(final));
    }

    private static Vector3 Mean(byte[] pixels)
    {
        Vector3 sum = default;
        for (int y = 24; y < 40; y++)
        for (int x = 24; x < 40; x++)
        {
            int p = (y * 64 + x) * 4;
            Assert.Equal(255, pixels[p + 3]);
            sum += new Vector3(pixels[p + 2], pixels[p + 1], pixels[p]);
        }
        return sum / (256 * 255f);
    }

    private void Match((Vector3 Preview, Vector3 Final) pair)
    {
        Vector3 difference = Vector3.Abs(pair.Preview - pair.Final);
        output.WriteLine($"Media previa {pair.Preview}; final {pair.Final}; Δ máximo {Math.Max(difference.X, Math.Max(difference.Y, difference.Z)):G6}");
        Assert.True(Math.Max(difference.X, Math.Max(difference.Y, difference.Z)) <= 4f / 255,
            $"Previa {pair.Preview}; final {pair.Final}; diferencia {difference}");
    }

    [AgxTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void Same_lighting_matches_with_and_without_surface(bool surface)
    {
        using var gpu = GpuDevice.Create(); using var renderer = new SceneRenderer(gpu);
        using var mesh = renderer.Upload(Triangle(surface ? new() { BaseColor = [.8f, .3f, .2f, 1], Roughness = .5f } : null));
        byte[] hdr = [.. System.Text.Encoding.ASCII.GetBytes("#?RADIANCE\nFORMAT=32-bit_rle_rgbe\n\n-Y 1 +X 1\n"), 0, 128, 0, 129];
        Match(Render(renderer, mesh, new() { Lights = [new() { Direction = [0, 0, -1] }], Ambient = .2f, Shadows = false, Hdri = hdr }));
    }

    [AgxFact]
    public void Light_color_changes_both_paths_equally()
    {
        using var gpu = GpuDevice.Create(); using var renderer = new SceneRenderer(gpu);
        using var mesh = renderer.Upload(Triangle(new() { BaseColor = [1, 1, 1, 1], Roughness = .5f }));
        var red = Render(renderer, mesh, new() { Ambient = 0, Shadows = false, Lights = [new() { Direction = [0, 0, -1], Color = [1, 0, 0] }] });
        var blue = Render(renderer, mesh, new() { Ambient = 0, Shadows = false, Lights = [new() { Direction = [0, 0, -1], Color = [0, 0, 1] }] });
        Match(red); Match(blue);
        Assert.True(red.Preview.X > red.Preview.Z + .1f && red.Final.X > red.Final.Z + .1f);
        Assert.True(blue.Preview.Z > blue.Preview.X + .1f && blue.Final.Z > blue.Final.X + .1f);
    }

    [AgxFact]
    public void Null_lighting_uses_Studio_in_assembly_scene_and_final()
    {
        using var gpu = GpuDevice.Create(); using var renderer = new SceneRenderer(gpu);
        using var mesh = renderer.Upload(Triangle(null));
        Match(Render(renderer, mesh, null));
        var session = new EditorSession(AnimationRenderLibrary.Load());
        using var live = session.Live;
        using var scene = new AnimationRenderScene(session, renderer, new() { Library = AnimationRenderLibrary.Directory });
        Assert.Null(session.Views.Assembly.Lighting);
        scene.Prepare(0);
        Assert.Same(SceneLighting.Studio, renderer.Lighting);
    }

    [AgxFact]
    public void Color_texture_in_t0_changes_both_paths_equally()
    {
        using var gpu = GpuDevice.Create(); using var renderer = new SceneRenderer(gpu);
        var surface = new PbrSurface { BaseColor = [1, 1, 1, 1], Roughness = .5f };
        using var plain = renderer.Upload(Triangle(surface));
        using var textured = renderer.Upload(Triangle(surface with { ColorTexture = PngWriter.Encode([0, 255, 0, 255], 1, 1) }));
        var lighting = new SceneLighting { Lights = [], Ambient = 1, Shadows = false };
        var before = Render(renderer, plain, lighting); var after = Render(renderer, textured, lighting);
        Match(before); Match(after);
        Assert.True(after.Preview.Y > after.Preview.X + .1f && after.Final.Y > after.Final.X + .1f);
        Assert.True(Vector3.Distance(before.Preview, after.Preview) > .1f);
        Assert.InRange(Vector3.Distance(before.Preview - after.Preview, before.Final - after.Final), 0, 4f / 255);
    }

    [AgxFact]
    public void Final_uniform_background_uses_the_assembly_ambient()
    {
        using var gpu = GpuDevice.Create(); using var renderer = new SceneRenderer(gpu);
        renderer.Lighting = new() { Lights = [], Ambient = .18f, Shadows = false };
        byte[] pixels = [];
        renderer.RenderOffline(64, 64, 0, 1, _ => Camera, _ => { }, (_, result) => pixels = result, CancellationToken.None,
            new() { Samples = 1, Transparent = false, Shadows = false, ShadowPlane = false, AmbientOcclusion = false });
        Assert.InRange(Vector3.Distance(Mean(pixels), Agx.Transform(new(.18f))), 0, .0035f);
    }

    [AgxFact]
    public void Agx_gpu_matches_cpu_for_linear_emission()
    {
        using var gpu = GpuDevice.Create(); using var renderer = new SceneRenderer(gpu);
        foreach (Vector3 linear in new[] { new Vector3(.18f), new Vector3(1, 0, 0), new Vector3(0, 0, 1), new Vector3(.5f, .25f, .1f) })
        {
            using var mesh = renderer.Upload(Triangle(new() { BaseColor = [0, 0, 0, 1], Emission = [linear.X, linear.Y, linear.Z] }));
            var result = Render(renderer, mesh, new() { Lights = [], Ambient = 0, Shadows = false });
            Match(result);
            Vector3 expected = Agx.Transform(linear);
            Vector3 delta = Vector3.Abs(result.Final - expected);
            Assert.True(Math.Max(delta.X, Math.Max(delta.Y, delta.Z)) <= .002f, $"GPU {result.Final}, CPU {expected}");
        }
    }
}
