// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using TerraFX.Interop.DirectX;
using Unicomp.App.Gpu;
using Unicomp.Core.Catalog;
using Unicomp.Core.Geometry;
using Unicomp.Core.Meshes;
using Unicomp.Core.Sync;

namespace Unicomp.App.Tests
{
    public class ProjectAssetsLightingTests
    {
        [AgxFact]
        public unsafe void Hdri_undo_reuses_the_uploaded_gpu_resource()
        {
            var views = new CircuitViews(new ComponentCatalog(1, []));
            byte[] hdr = [.. System.Text.Encoding.ASCII.GetBytes("#?RADIANCE\nFORMAT=32-bit_rle_rgbe\n\n-Y 1 +X 1\n"), 0, 128, 0, 129];
            views.EditCad("HDRI", () => views.Assembly.Lighting = new SceneLighting { Lights = [], Shadows = false, Hdri = hdr }.Intern(views.Assembly.Mechanics.Files));
            using var gpu = GpuDevice.Create(); using var renderer = new SceneRenderer(gpu);
            var camera = new OrbitCamera { Distance = .2f };
            renderer.Lighting = views.Assembly.Lighting!.Resolve(views.Assembly.Mechanics.Files);
            renderer.PrepareShadows(camera, () => { });
            var uploaded = renderer.ProjectAssetsEnvironment;
            Assert.NotEqual(nint.Zero, (nint)uploaded);
            uploaded->AddRef();
            try
            {
                views.EditCad("ambiente", () => views.Assembly.Lighting = views.Assembly.Lighting! with { Ambient = .5f });
                views.Undo();
                renderer.Lighting = views.Assembly.Lighting!.Resolve(views.Assembly.Mechanics.Files);
                Assert.Same(hdr, renderer.Lighting.Hdri);
                renderer.PrepareShadows(camera, () => { });
                Assert.Equal((nint)uploaded, (nint)renderer.ProjectAssetsEnvironment);
                Assert.Same(hdr, renderer.ProjectAssetsEnvironmentKey);
                Assert.NotEmpty(renderer.RenderToTexture(16, 16, camera, () => { }));
            }
            finally { uploaded->Release(); }
        }
    }
}

namespace Unicomp.App.Gpu
{
    internal sealed unsafe partial class SceneRenderer
    {
        internal ID3D11ShaderResourceView* ProjectAssetsEnvironment => _environment;
        internal object? ProjectAssetsEnvironmentKey => _environmentKey;
    }
}
