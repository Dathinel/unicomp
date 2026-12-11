// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.App.Services.Animation;
using System.Numerics;
using System.Text.Json;
using Unicomp.App.Gpu;
using Unicomp.Core.Animation;
using Unicomp.Core.Geometry;
using Unicomp.Core.Catalog;
using Unicomp.Core.Editor;
using Unicomp.Core.Serialization;
using Unicomp.App.Tests.Theme;
using Vector3 = System.Numerics.Vector3;

namespace Unicomp.App.Tests;

public class FinalRenderTests
{
    [Fact]
    public void Render_final_can_be_selected_and_its_options_survive_the_queue()
    {
        var options = new FinalRenderSettings { Samples = 32, Exposure = 2, EnvironmentRotation = .7f, GroundY = -.02f, ShadowPlane = false };
        List<AnimationRenderEntry> jobs = [new("a4", new() { FinalRender = options }, AnimationRenderState.Pending)];
        string json = JsonSerializer.Serialize(jobs, AnimationQueueJson.Default.ListAnimationRenderEntry);
        Assert.Equal(options, JsonSerializer.Deserialize(json, AnimationQueueJson.Default.ListAnimationRenderEntry)![0].Request.FinalRender);
    }

    [Fact]
    public void Sampling_is_repeatable_bounded_and_changes_coverage_in_both_projections()
    {
        var offsets = Enumerable.Range(0, 64).Select(FinalSampling.Offset).ToArray();
        Assert.Equal(64, offsets.Distinct().Count());
        Assert.All(offsets, p => { Assert.InRange(p.X, -.5f, .5f); Assert.InRange(p.Y, -.5f, .5f); });
        Assert.InRange(offsets.Average(p => p.X), -.02, .02);
        Assert.InRange(offsets.Average(p => p.Y), -.03, .03);
        foreach (bool orthographic in new[] { false, true })
        {
            var camera = new OrbitCamera { Orthographic = orthographic };
            var p = new Vector4(.01f, .02f, -.3f, 1);
            var a = Vector4.Transform(p, camera.Projection(1));
            var b = Vector4.Transform(p, FinalSampling.Jitter(camera.Projection(1), new(.25f, -.25f), 100, 100));
            Assert.InRange(b.X / b.W - a.X / a.W, .004999f, .005001f);
            Assert.InRange(b.Y / b.W - a.Y / a.W, .004999f, .005001f);
        }
    }

    [AgxFact]
    public void Accumulation_averages_linear_premultiplied_values_before_tone_mapping()
    {
        Vector4 mean = FinalAccumulation.Add(default, new(8, 0, 0, 1), 1);
        mean = FinalAccumulation.Add(mean, Vector4.Zero, 2);
        Assert.Equal(new Vector4(4, 0, 0, .5f), mean);
        Assert.Throws<ArgumentOutOfRangeException>(() => FinalAccumulation.Weight(0));
        Vector3 previous = default;
        for (int i = -10; i <= 10; i++)
        {
            Vector3 mapped = Agx.Transform(new Vector3(MathF.Pow(2, i)));
            Assert.InRange(mapped.X, previous.X, 1);
            Assert.InRange(MathF.Abs(mapped.X - mapped.Y), 0, .001f);
            previous = mapped;
        }
        Vector3 bright = Agx.Transform(new Vector3(1000, 0, 0));
        Assert.True(bright.Y > .6f && bright.Z > .6f);
    }

    [Fact]
    public void Hdri_preserves_hdr_energy_and_constant_environment_in_sh_and_prefilter()
    {
        var map = new HdriEnvironment(16, 8, Enumerable.Repeat(new Vector4(4, 2, 1, 1), 128).ToArray());
        Assert.Equal(new Vector4(4, 2, 1, 1), map.Sample(Vector3.UnitX));
        Assert.All(map.Levels.SelectMany(p => p), p => Assert.InRange(Vector4.Distance(p, new(4, 2, 1, 1)), 0, .00001f));
        Assert.InRange(map.Irradiance[0].X * .282095f, 3.9f, 4.1f);
        Assert.All(HdriEnvironment.IntegrateBrdf(4), p => { Assert.True(float.IsFinite(p.X + p.Y)); Assert.InRange(p.X + p.Y, 0, 1.1f); });
        Assert.Contains(HdriEnvironment.Studio().Levels[0], p => p.X > 1);
        Assert.Throws<ArgumentException>(() => new HdriEnvironment(2, 2, [new(float.NaN), Vector4.One, Vector4.One, Vector4.One]));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(65)]
    public void Invalid_sample_count_is_rejected(int samples) => Assert.Throws<ArgumentOutOfRangeException>(() => new FinalRenderSettings { Samples = samples }.Validate());

    [AgxFact]
    public void Standalone_preview_refines_a_snapshot_without_writing_outputs_or_changing_the_editor()
    {
        string library = AnimationRenderLibrary.Directory;
        var session = new EditorSession(AnimationRenderLibrary.Load());
        using var live = session.Live;
        session.Views.AddComponent("Resistencia_4k7", free3D: new Unicomp.Core.Geometry.Vector3(0, 0, 0));
        string before = AssemblyJson.Write(session.Views.Assembly);
        int completed = 0;
        AnimationExporter.Preview(UnicompFile.Prepare(session.Views.Assembly, null), new() { Library = library,
            Width = 64, Height = 36, FinalRender = new() { Samples = 4 } }, 0, (done, total, png) =>
        {
            Assert.Equal(4, total); Assert.InRange(done, completed + 1, total); completed = done;
            Assert.Equal(new byte[] { 137, 80, 78, 71 }, png[..4]);
        }, CancellationToken.None);
        Assert.Equal(4, completed);
        Assert.Equal(before, AssemblyJson.Write(session.Views.Assembly));
        using var stop = new CancellationTokenSource(); stop.Cancel();
        Assert.Throws<OperationCanceledException>(() => AnimationExporter.Preview(_ => Assert.Fail("No debe capturar tras cancelar."),
            new(), 0, (_, _, _) => Assert.Fail("No debe publicar tras cancelar."), stop.Token));
    }

    [AgxFact]
    public void Png_resume_keeps_valid_frames_and_rejects_changed_final_exposure()
    {
        string library = AnimationRenderLibrary.Directory;
        var session = new EditorSession(AnimationRenderLibrary.Load());
        using var live = session.Live;
        session.Views.EditAnimation("Cuadro", m => m.Range = new(0, Rodaje.Core.Timing.Time.TicksPerSecond / 30));
        string folder = Path.Combine(Path.GetTempPath(), "uca4-png-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            string snapshot = Path.Combine(folder, "montaje.unicomp"), output = Path.Combine(folder, "png");
            using (var stream = File.Create(snapshot)) UnicompFile.Save(stream, session.Views.Assembly, null);
            var request = new AnimationExportRequest { Snapshot = snapshot, Library = library, Output = output,
                Width = 64, Height = 36, FinalRender = new() { Samples = 2 } };
            AnimationExporter.Export(request, null, CancellationToken.None);
            string frame = Path.Combine(output, "cuadro_000001.png");
            byte[] first = File.ReadAllBytes(frame);
            var ancient = new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            File.SetLastWriteTimeUtc(frame, ancient);
            AnimationExporter.Export(request, null, CancellationToken.None);
            Assert.Equal(ancient, File.GetLastWriteTimeUtc(frame));
            var changed = request with { FinalRender = request.FinalRender! with { Exposure = 2 } };
            Assert.Throws<InvalidOperationException>(() => AnimationExporter.Export(changed, null, CancellationToken.None));
            Assert.Equal(first, File.ReadAllBytes(frame));
            Assert.Equal(ancient, File.GetLastWriteTimeUtc(frame));
            string other = Path.Combine(folder, "otra-exposicion");
            AnimationExporter.Export(changed with { Output = other }, null, CancellationToken.None);
            Assert.NotEqual(first, File.ReadAllBytes(Path.Combine(other, "cuadro_000001.png")));
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    [AgxFact]
    public void Final_gpu_empty_scene_has_transparency_hdri_exposure_and_recovers_after_cancellation()
    {
        using var gpu = GpuDevice.Create();
        using var renderer = new SceneRenderer(gpu);
        var camera = new OrbitCamera { Pitch = -.85f, Yaw = -.6f };
        byte[] Render(FinalRenderSettings settings) {
            byte[] result = [];
            renderer.RenderOffline(32, 32, 0, 1, _ => camera, _ => { }, (_, p) => result = p, CancellationToken.None, settings);
            return result;
        }
        var options = new FinalRenderSettings { Samples = 2 };
        Assert.All(Render(options), p => Assert.Equal(0, p));
        byte[] environment = Render(options with { Transparent = false });
        Assert.Equal(255, environment[3]);
        Assert.True(environment[0] > 0);
        Assert.True(Render(options with { Transparent = false, Exposure = 2 })[0] > environment[0]);
        Assert.NotEqual(environment, Render(options with { Transparent = false, EnvironmentRotation = MathF.PI }));
        using var stop = new CancellationTokenSource();
        Assert.Throws<OperationCanceledException>(() => renderer.RenderOffline(32, 32, 0, 1, _ => camera,
            _ => stop.Cancel(), (_, _) => Assert.Fail("No debe publicar un cuadro cancelado."), stop.Token, options));
        Assert.All(Render(options), p => Assert.Equal(0, p));
    }

    [AgxFact]
    public void Final_gpu_accumulates_subpixel_coverage_and_preserves_opaque_surface_alpha()
    {
        using var gpu = GpuDevice.Create();
        using var renderer = new SceneRenderer(gpu);
        using var mesh = renderer.Upload(new TriangleMesh([new(-.05f, -.05f, 0), new(0, .05f, 0), new(.05f, -.05f, 0)],
            [Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ], [Vector4.One, Vector4.One, Vector4.One], [0, 1, 2]));
        var camera = new OrbitCamera { Yaw = 0, Pitch = 0, Distance = .2f };
        byte[] result = [];
        int observed = 0;
        renderer.ObserveDraw = (_, _, _) => observed++;
        renderer.RenderOffline(64, 64, 0, 1, _ => camera, _ => renderer.Draw(mesh, Matrix4x4.Identity, Vector4.One),
            (_, _) => { }, CancellationToken.None);
        Assert.Equal(0, observed);
        renderer.RenderOffline(64, 64, 0, 2, _ => camera, _ => renderer.Draw(mesh, Matrix4x4.Identity, Vector4.One),
            (_, p) => result = p, CancellationToken.None, new() { Samples = 16, ShadowPlane = false });
        Assert.Equal(32, observed);
        Assert.Equal(0, result[3]);
        Assert.Equal(255, result[(32 * 64 + 32) * 4 + 3]);
        Assert.Contains(Enumerable.Range(0, 64 * 64).Select(i => result[i * 4 + 3]), alpha => alpha is > 0 and < 255);
    }

    [AgxFact]
    public void Final_gpu_shadow_catcher_only_adds_shadow_and_screen_occlusion_darkens_contacts()
    {
        using var gpu = GpuDevice.Create();
        using var renderer = new SceneRenderer(gpu);
        var positions = new List<Vector3>(); var normals = new List<Vector3>(); var colors = new List<Vector4>(); var indices = new List<uint>();
        void Face(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 n)
        {
            uint first = (uint)positions.Count;
            positions.AddRange([a, b, c, d]); normals.AddRange([n, n, n, n]); colors.AddRange([Vector4.One, Vector4.One, Vector4.One, Vector4.One]);
            indices.AddRange([first, first + 1, first + 2, first, first + 2, first + 3]);
        }
        Face(new(-.02f, 0, -.02f), new(-.02f, .04f, -.02f), new(.02f, .04f, -.02f), new(.02f, 0, -.02f), -Vector3.UnitZ);
        Face(new(-.02f, 0, .02f), new(.02f, 0, .02f), new(.02f, .04f, .02f), new(-.02f, .04f, .02f), Vector3.UnitZ);
        Face(new(.02f, 0, -.02f), new(.02f, .04f, -.02f), new(.02f, .04f, .02f), new(.02f, 0, .02f), Vector3.UnitX);
        Face(new(-.02f, 0, -.02f), new(-.02f, 0, .02f), new(-.02f, .04f, .02f), new(-.02f, .04f, -.02f), -Vector3.UnitX);
        Face(new(-.02f, .04f, -.02f), new(-.02f, .04f, .02f), new(.02f, .04f, .02f), new(.02f, .04f, -.02f), Vector3.UnitY);
        using var cube = renderer.Upload(new TriangleMesh(positions, normals, colors, indices));
        using var floor = renderer.Upload(new TriangleMesh([new(-.1f, 0, -.1f), new(-.1f, 0, .1f), new(.1f, 0, .1f), new(.1f, 0, -.1f)],
            [Vector3.UnitY, Vector3.UnitY, Vector3.UnitY, Vector3.UnitY], [Vector4.One, Vector4.One, Vector4.One, Vector4.One], [0, 1, 2, 0, 2, 3]));
        var camera = new OrbitCamera { Target = new(0, .015f, 0), Distance = .22f, Pitch = .75f, Yaw = -2.5f };
        byte[] Render(FinalRenderSettings options, bool drawFloor)
        {
            byte[] result = [];
            renderer.RenderOffline(128, 128, 0, 1, _ => camera, _ => {
                renderer.Draw(cube, Matrix4x4.Identity, Vector4.One);
                if (drawFloor) renderer.Draw(floor, Matrix4x4.Identity, Vector4.One);
            }, (_, p) => result = p, CancellationToken.None, options);
            return result;
        }
        var options = new FinalRenderSettings { Samples = 4, GroundY = 0, AmbientOcclusion = false };
        byte[] noShadow = Render(options with { Shadows = false }, false), shadow = Render(options, false);
        int shadowPixels = Enumerable.Range(0, 128 * 128).Count(i => noShadow[i * 4 + 3] == 0 && shadow[i * 4 + 3] > 5);
        Assert.True(shadowPixels > 20, $"Píxeles del plano que solo reciben sombra: {shadowPixels}");
        byte[] noAo = Render(options with { Shadows = false, ShadowPlane = false }, true);
        byte[] ao = Render(options with { Shadows = false, ShadowPlane = false, AmbientOcclusion = true }, true);
        int darker = Enumerable.Range(0, 128 * 128).Count(i => ao[i * 4 + 3] == 255 && ao[i * 4] + 1 < noAo[i * 4]);
        Assert.True(darker > 10, $"Píxeles oscurecidos por oclusión: {darker}");
    }
}
