// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Numerics;
using System.Runtime.InteropServices;
using TerraFX.Interop.DirectX;
using Unicomp.App.Gpu;
using Unicomp.App.Services.Animation;
using Unicomp.Core.Animation;
using Unicomp.Core.Editor;
using Unicomp.Core.Geometry;
using Unicomp.Core.Meshes;
using Vec3 = System.Numerics.Vector3;
using static TerraFX.Interop.Windows.Windows;

namespace Unicomp.App.Tests;

public class FinalRenderRevisionTests
{
    [AgxFact]
    public void Project_lighting_changes_final_pixels_without_duplicating_observed_draws()
    {
        var session = new EditorSession(AnimationRenderLibrary.Load());
        using var live = session.Live;
        session.Views.AddComponent("Resistencia_4k7", free3D: new Core.Geometry.Vector3(0, 0, 0));
        using var gpu = GpuDevice.Create();
        using var renderer = new SceneRenderer(gpu);
        using var scene = new AnimationRenderScene(session, renderer, new() { Library = AnimationRenderLibrary.Directory });
        var counts = new Dictionary<GpuMesh, int>();
        renderer.ObserveDraw = (mesh, _, _) => counts[mesh] = counts.GetValueOrDefault(mesh) + 1;
        byte[] Render()
        {
            byte[] result = [];
            renderer.RenderOffline(64, 64, 0, 1, _ => scene.Prepare(0), _ => scene.Draw(), (_, p) => result = p,
                CancellationToken.None, new() { Samples = 2, ShadowPlane = false });
            return result;
        }
        byte[] before = Render();
        Assert.NotEmpty(counts);
        var expected = new Dictionary<GpuMesh, int>(counts);
        counts.Clear();
        session.Views.Assembly.Lighting = new() { Shadows = true, Lights = [new() { Kind = LightKind.Sun, Energy = 4 }],
            Hdri = [.. System.Text.Encoding.ASCII.GetBytes("#?RADIANCE\nFORMAT=32-bit_rle_rgbe\n\n-Y 1 +X 1\n"), 0, 128, 0, 129] };
        scene.Prepare(0); // Deja recursos de F12 enlazados antes de entrar en A4.
        Assert.NotEqual(before, Render());
        Assert.Equal(expected.Count, counts.Count);
        foreach (var (mesh, count) in expected) Assert.Equal(count, counts[mesh]);
    }

    [AgxFact]
    public unsafe void Final_draw_keeps_surface_shadow_environment_brdf_and_sampler_slots()
    {
        using var gpu = GpuDevice.Create();
        using var renderer = new SceneRenderer(gpu);
        var triangle = new TriangleMesh([new(-.05f, -.05f, 0), new(0, .05f, 0), new(.05f, -.05f, 0)],
            [Vec3.UnitZ, Vec3.UnitZ, Vec3.UnitZ], [Vector4.One, Vector4.One, Vector4.One], [0, 1, 2])
            { Surface = new() { BaseColor = [0, 1, 0, .2f] } };
        using var mesh = renderer.Upload(triangle);
        var camera = new OrbitCamera { Yaw = 0, Pitch = 0, Distance = .2f };
        void Draw() => renderer.Draw(mesh, Matrix4x4.Identity, Vector4.One);
        renderer.Lighting = new();
        renderer.PrepareShadows(camera, Draw);
        int draws = 0;
        byte[] result = [];
        renderer.RenderOffline(64, 64, 0, 1, _ => camera, _ =>
        {
            Draw();
            draws++;
            if (draws % 2 != 0) return;
            ID3D11ShaderResourceView** views = stackalloc ID3D11ShaderResourceView*[7];
            gpu.Context->PSGetShaderResources(0, 7, views);
            try
            {
                for (int i = 0; i < 4; i++) Assert.True(views[i] == null);
                for (int i = 4; i < 7; i++) Assert.True(views[i] != null);
            }
            finally { for (int i = 0; i < 7; i++) GpuDevice.Release(ref views[i]); }
            ID3D11SamplerState** samplers = stackalloc ID3D11SamplerState*[4];
            gpu.Context->PSGetSamplers(0, 4, samplers);
            try
            {
                for (int i = 0; i < 4; i++)
                {
                    Assert.True(samplers[i] != null);
                    D3D11_SAMPLER_DESC desc;
                    samplers[i]->GetDesc(&desc);
                    Assert.Equal(i == 1 ? D3D11_FILTER.D3D11_FILTER_COMPARISON_MIN_MAG_LINEAR_MIP_POINT
                        : D3D11_FILTER.D3D11_FILTER_MIN_MAG_MIP_LINEAR, desc.Filter);
                    Assert.Equal(i == 1 ? D3D11_TEXTURE_ADDRESS_MODE.D3D11_TEXTURE_ADDRESS_BORDER
                        : i == 2 ? D3D11_TEXTURE_ADDRESS_MODE.D3D11_TEXTURE_ADDRESS_CLAMP
                        : D3D11_TEXTURE_ADDRESS_MODE.D3D11_TEXTURE_ADDRESS_WRAP, desc.AddressU);
                    Assert.Equal(i == 1 ? D3D11_TEXTURE_ADDRESS_MODE.D3D11_TEXTURE_ADDRESS_BORDER
                        : i == 3 ? D3D11_TEXTURE_ADDRESS_MODE.D3D11_TEXTURE_ADDRESS_WRAP
                        : D3D11_TEXTURE_ADDRESS_MODE.D3D11_TEXTURE_ADDRESS_CLAMP, desc.AddressV);
                }
            }
            finally { for (int i = 0; i < 4; i++) GpuDevice.Release(ref samplers[i]); }
            ID3D11BlendState* blend = null;
            gpu.Context->OMGetBlendState(&blend, null, null);
            try { Assert.True(blend == null); }
            finally { GpuDevice.Release(ref blend); }
        }, (_, pixels) => result = pixels, CancellationToken.None, new() { Samples = 2, ShadowPlane = false, AmbientOcclusion = false });
        int center = (32 * 64 + 32) * 4;
        Assert.Equal(255, result[center + 3]);
        Assert.True(result[center + 1] > result[center] + 30);
        Assert.True(result[center + 1] > result[center + 2] + 30);
    }

    [FinalRenderDebugFact]
    public unsafe void Depth_only_pass_does_not_report_Direct3D_errors()
    {
        using var gpu = GpuDevice.Create(debug: true);
        using var renderer = new SceneRenderer(gpu);
        ID3D11InfoQueue* messages = null;
        GpuDevice.Check(gpu.Device->QueryInterface(__uuidof<ID3D11InfoQueue>(), (void**)&messages), "Leer errores de Direct3D");
        try
        {
            messages->ClearStoredMessages();
            renderer.RenderOffline(8, 8, 0, 1, _ => new(), _ => { }, (_, _) => { }, CancellationToken.None,
                new() { Samples = 1, Shadows = true, ShadowPlane = false });
            var errors = new List<string>();
            for (ulong i = 0; i < messages->GetNumStoredMessages(); i++)
            {
                nuint size = 0;
                GpuDevice.Check(messages->GetMessage(i, null, &size), "Tamaño del mensaje de Direct3D");
                var message = (D3D11_MESSAGE*)NativeMemory.Alloc(size);
                try
                {
                    GpuDevice.Check(messages->GetMessage(i, message, &size), "Mensaje de Direct3D");
                    if (message->Severity is D3D11_MESSAGE_SEVERITY.D3D11_MESSAGE_SEVERITY_ERROR or D3D11_MESSAGE_SEVERITY.D3D11_MESSAGE_SEVERITY_CORRUPTION)
                        errors.Add(new string(message->pDescription));
                }
                finally { NativeMemory.Free(message); }
            }
            Assert.Empty(errors);
        }
        finally { GpuDevice.Release(ref messages); }
    }

    [AgxTheory]
    [InlineData((int)AnimationExportFormat.Png, true, true)]
    [InlineData((int)AnimationExportFormat.Png, false, false)]
    [InlineData((int)AnimationExportFormat.Mp4, true, false)]
    [InlineData((int)AnimationExportFormat.Hevc, true, false)]
    [InlineData((int)AnimationExportFormat.Gif, true, false)]
    [InlineData((int)AnimationExportFormat.Rodaje, true, false)]
    [InlineData((int)AnimationExportFormat.Av1, true, false)]
    [InlineData((int)AnimationExportFormat.ProRes, true, false)]
    public void Only_png_can_have_a_transparent_final_background(int format, bool transparent, bool expected)
    {
        var request = new AnimationExportRequest { Format = (AnimationExportFormat)format, Transparent = transparent, FinalRender = new() { Samples = 1 } };
        var settings = AnimationExporter.FinalOptions(request);
        Assert.Equal(expected, settings.Transparent);
        using var gpu = GpuDevice.Create();
        using var renderer = new SceneRenderer(gpu);
        renderer.RenderOffline(8, 8, 0, 1, _ => new(), _ => { }, (_, pixels) =>
            Assert.All(Enumerable.Range(0, 64), i => Assert.Equal(expected ? 0 : 255, pixels[i * 4 + 3])), CancellationToken.None, settings);
        Assert.Equal(transparent, request.Transparent);
    }
}

public sealed class FinalRenderDebugFactAttribute : AgxFactAttribute
{
    public FinalRenderDebugFactAttribute()
    {
        try { using var gpu = GpuDevice.Create(debug: true); }
        catch (InvalidOperationException ex) { Skip = "Capa de depuración Direct3D no disponible: " + ex.Message; }
    }
}
