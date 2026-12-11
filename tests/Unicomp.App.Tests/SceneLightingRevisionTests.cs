// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Numerics;
using Unicomp.App.Gpu;
using Unicomp.App.Services.Thumbnails;
using Unicomp.Core.Animation;
using Unicomp.Core.Geometry;
using Unicomp.Core.Meshes;
using Vec3 = System.Numerics.Vector3;

namespace Unicomp.App.Tests
{
    public class SceneLightingRevisionTests
    {
        private static readonly OrbitCamera Camera = new() { Yaw = 0, Pitch = 0, Distance = .2f };
        private const int Center = (32 * 64 + 32) * 4;

        private static TriangleMesh Triangle(float alpha = 1, Vector2 uv = default, PbrSurface? surface = null) => new(
            [new(-.1f, -.1f, 0), new(0, .15f, 0), new(.1f, -.1f, 0)],
            [Vec3.UnitZ, Vec3.UnitZ, Vec3.UnitZ],
            [new(.8f, .3f, .2f, alpha), new(.8f, .3f, .2f, alpha), new(.8f, .3f, .2f, alpha)], [0, 1, 2])
            { Surface = surface, TextureCoordinates = [uv, uv, uv] };

        [AgxTheory]
        [InlineData(.5f, 1f)]
        [InlineData(1f, .5f)]
        [InlineData(.5f, .5f)]
        public void Lit_mesh_without_surface_keeps_opaque_alpha_and_color(float vertexAlpha, float tintAlpha)
        {
            using var gpu = GpuDevice.Create();
            using var renderer = new SceneRenderer(gpu) { Lighting = new() { Lights = [], Ambient = 1, Shadows = false } };
            using var opaque = renderer.Upload(Triangle());
            using var translucent = renderer.Upload(Triangle(vertexAlpha));
            byte[] expected = renderer.RenderToTexture(64, 64, Camera, () => renderer.Draw(opaque, Matrix4x4.Identity, Vector4.One));
            byte[] actual = renderer.RenderToTexture(64, 64, Camera, () => renderer.Draw(translucent, Matrix4x4.Identity, new(1, 1, 1, tintAlpha)));
            Assert.Equal(255, actual[Center + 3]);
            Assert.Equal(expected, actual);
        }

        [Theory]
        [InlineData(1, 0)]
        [InlineData(0, 1)]
        [InlineData(-1, -1)]
        public void Lambert_material_texture_repeats_in_both_axes(int u, int v) => CheckRepeat(new(u, v), lit: false);

        [AgxTheory]
        [InlineData(1, 0)]
        [InlineData(0, 1)]
        [InlineData(-1, -1)]
        public void Lit_and_final_material_texture_repeat_in_both_axes(int u, int v) => CheckRepeat(new(u, v), lit: true);

        private static void CheckRepeat(Vector2 offset, bool lit)
        {
            using var gpu = GpuDevice.Create();
            using var renderer = new SceneRenderer(gpu);
            if (lit) renderer.Lighting = new() { Lights = [], Ambient = 1, Shadows = false };
            var surface = new PbrSurface { BaseColor = [1, 1, 1, 1], Roughness = .5f,
                ColorTexture = PngWriter.Encode([0, 0, 255, 255, 0, 255, 0, 255, 255, 0, 0, 255, 255, 255, 255, 255], 2, 2) };
            Vector2 uv = offset.X < 0 || offset.Y < 0 ? new(.75f) : new(.25f);
            using var inside = renderer.Upload(Triangle(uv: uv, surface: surface));
            using var outside = renderer.Upload(Triangle(uv: uv + offset, surface: surface));
            using var other = renderer.Upload(Triangle(uv: Vector2.One - uv, surface: surface));
            byte[] Render(GpuMesh mesh, bool final)
            {
                void Draw() => renderer.Draw(mesh, Matrix4x4.Identity, Vector4.One);
                if (!final) return renderer.RenderToTexture(64, 64, Camera, Draw);
                byte[] result = [];
                renderer.RenderOffline(64, 64, 0, 1, _ => Camera, _ => Draw(), (_, pixels) => result = pixels, CancellationToken.None,
                    new() { Samples = 1, AmbientOcclusion = false, ShadowPlane = false, Transparent = true, Shadows = false });
                return result;
            }
            byte[] preview = Render(inside, false);
            Assert.Equal(255, preview[Center + 3]);
            Assert.NotEqual(preview[Center], Render(other, false)[Center]);
            Assert.Equal(preview, Render(outside, false));
            if (!lit) return;
            byte[] final = Render(inside, true);
            Assert.Equal(final, Render(outside, true));
            for (int channel = 0; channel < 4; channel++)
                Assert.InRange(Math.Abs(preview[Center + channel] - final[Center + channel]), 0, 4);
        }

        [Fact]
        public void Shadow_pass_only_draws_when_canvas_lighting_is_effective()
        {
            using var gpu = GpuDevice.Create();
            using var renderer = new SceneRenderer(gpu) { Lighting = SceneLighting.Studio };
            int draws = 0;
            renderer.PrepareShadows(Camera, () => draws++);
            Assert.Equal(Agx.IsAvailable ? 1 : 0, draws);
            Assert.Equal(Agx.IsAvailable, renderer.SceneLightingShadowReady);
            renderer.Lighting = null;
            renderer.PrepareShadows(Camera, () => draws++);
            Assert.Equal(Agx.IsAvailable ? 1 : 0, draws);
            Assert.False(renderer.SceneLightingShadowReady);
        }

        [AgxFact]
        public void Two_renderers_share_one_hdri_prefilter_but_own_their_gpu_uploads()
        {
            byte[] hdr = [.. System.Text.Encoding.ASCII.GetBytes("#?RADIANCE\nFORMAT=32-bit_rle_rgbe\n\n-Y 1 +X 1\n"), 0, 128, 0, 129];
            using var gpu = GpuDevice.Create();
            using var first = new SceneRenderer(gpu) { Lighting = new() { Lights = [], Shadows = false, Hdri = hdr } };
            using var second = new SceneRenderer(gpu) { Lighting = first.Lighting };
            first.PrepareShadows(Camera, () => { });
            second.PrepareShadows(Camera, () => { });
            Assert.NotNull(first.SceneLightingEnvironmentData);
            Assert.Same(first.SceneLightingEnvironmentData, second.SceneLightingEnvironmentData);
            Assert.NotEqual(first.SceneLightingEnvironmentResource, second.SceneLightingEnvironmentResource);
            Assert.Same(hdr, second.ProjectAssetsEnvironmentKey);
            byte[] otherHdr = [.. hdr];
            otherHdr[^4] = 128;
            second.Lighting = second.Lighting! with { Hdri = otherHdr };
            second.PrepareShadows(Camera, () => { });
            Assert.NotSame(first.SceneLightingEnvironmentData, second.SceneLightingEnvironmentData);
            second.Lighting = first.Lighting;
            second.PrepareShadows(Camera, () => { });
            Assert.Same(first.SceneLightingEnvironmentData, second.SceneLightingEnvironmentData);
        }
    }
}

namespace Unicomp.App.Gpu
{
    internal sealed unsafe partial class SceneRenderer
    {
        internal HdriEnvironment? SceneLightingEnvironmentData => _environmentData;
        internal nint SceneLightingEnvironmentResource => (nint)_environment;
        internal bool SceneLightingShadowReady => _shadowReady;
    }
}
