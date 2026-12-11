// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Numerics;
using Unicomp.App.Gpu;
using Unicomp.App.Services.Thumbnails;
using Unicomp.App.Views.Mechanics.Logic;
using Unicomp.Core.Cad.Kernel;
using Unicomp.Core.Geometry;
using Unicomp.Core.Meshes;
using Vec3 = System.Numerics.Vector3;

namespace Unicomp.App.Tests;

public class MaterialRenderRevisionTests
{
    private static TriangleMesh Triangle() => new([new(-.05f, -.05f, 0), new(0, .05f, 0), new(.05f, -.05f, 0)],
        [Vec3.UnitZ, Vec3.UnitZ, Vec3.UnitZ], [Vector4.One, Vector4.One, Vector4.One], [0, 1, 2]);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Catalog_glb_keeps_vertex_colors_and_does_not_validate_a_foreign_surface(bool malformed)
    {
        var model = GlbReader.Read(GlbWriter.Write(EditMesh.Cube(30).Triangulate(), new PbrSurface()));
        var material = model.Materials[0] with { BaseColor = [.2f, .5f, .8f],
            Surface = new() { BaseColor = malformed ? [1, 1, 1] : [1, 1, 1, 1], Emission = malformed ? [0] : [0, 0, 0],
                Metallic = 1, Roughness = 1, ColorTexture = malformed ? [0] : null } };
        var triangle = TriangleMesh.FromGlb(model with { Materials = [material] });
        Assert.Null(triangle.Surface);
        Assert.All(triangle.Colors, c => Assert.Equal(new Vector4(.2f, .5f, .8f, 1), c));
        using var gpu = GpuDevice.Create();
        using var renderer = new SceneRenderer(gpu);
        using var mesh = renderer.Upload(triangle);
        var legacy = new TriangleMesh(triangle.Positions, triangle.Normals, triangle.Colors, triangle.Indices);
        using var plain = renderer.Upload(legacy);
        var camera = new OrbitCamera { Distance = .15f };
        byte[] Render(GpuMesh m) => renderer.RenderToTexture(32, 32, camera, () => renderer.Draw(m, Matrix4x4.Identity, Vector4.One));
        Assert.Equal(Render(plain), Render(mesh));
    }

    [Fact]
    public void Resolving_project_textures_preserves_the_cached_mesh_until_the_bytes_change()
    {
        var cache = new ModeledMeshCache();
        var solid = new SolidMesh([], [], [], []);
        var files = new Dictionary<string, byte[]>();
        var surface = new PbrSurface { ColorTexture = PngWriter.Encode([255, 0, 0, 255], 1, 1) }.Intern(files);
        var first = cache.Get(solid, surface.Resolve(files), _ => Triangle());
        Assert.Same(first, cache.Get(solid, surface.Resolve(files), _ => throw new InvalidOperationException()));
        files.Clear();
        var missing = cache.Get(solid, surface.Resolve(files), _ => Triangle());
        Assert.NotSame(first, missing);
        Assert.Null(missing.Surface!.ColorTexture);
        Assert.NotNull(first.Surface!.ColorTexture);
    }

    [Fact]
    public void Material_changes_and_undo_replace_the_cached_mesh_without_mutating_previous_instances()
    {
        var cache = new ModeledMeshCache();
        var solid = new SolidMesh([], [], [], []);
        var red = new PbrSurface { BaseColor = [1, 0, 0, 1] };
        var green = new PbrSurface { BaseColor = [0, 1, 0, 1] };
        var first = cache.Get(solid, red, _ => Triangle());
        Assert.Same(first, cache.Get(solid, red, _ => throw new InvalidOperationException()));
        using var gpu = GpuDevice.Create();
        using var renderer = new SceneRenderer(gpu);
        using var oldGpu = renderer.Upload(first);
        var second = cache.Get(solid, green, _ => Triangle());
        Assert.NotSame(first, second);
        Assert.Same(red, first.Surface);
        using var newGpu = renderer.Upload(second);
        byte[] Render(GpuMesh m) => renderer.RenderToTexture(32, 32, new() { Yaw = 0, Pitch = 0, Distance = .2f },
            () => renderer.Draw(m, Matrix4x4.Identity, Vector4.One));
        byte[] before = Render(oldGpu), after = Render(newGpu);
        Assert.NotEqual(before, after);
        var undone = cache.Get(solid, red, _ => Triangle());
        Assert.Same(green, second.Surface);
        using var undoneGpu = renderer.Upload(undone);
        Assert.Equal(before, Render(undoneGpu));
        Assert.Null(cache.Get(solid, null, _ => Triangle()).Surface);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public unsafe void Broken_or_oversized_png_is_cached_as_an_untextured_gpu_mesh_with_a_warning(int kind)
    {
        byte[] png = kind switch
        {
            0 => [137, 80, 78, 71, 13, 10, 26, 10, 0],
            1 => PngWriter.Encode(new byte[8192 * 4], 8192, 1),
            _ => [0],
        };
        using var gpu = GpuDevice.Create();
        using var renderer = new SceneRenderer(gpu);
        var triangle = Triangle();
        var warnings = new List<string>();
        renderer.TextureWarning += warnings.Add;
        triangle.Surface = new() { BaseColor = [.8f, .2f, .1f, 1], ColorTexture = png, NormalTexture = png,
            MetallicRoughnessTexture = png, EmissionTexture = png };
        using var uploaded = renderer.Upload(triangle);
        Assert.True(uploaded.ColorTexture == null && uploaded.NormalTexture == null && uploaded.MetallicRoughnessTexture == null && uploaded.EmissionTexture == null);
        Assert.Equal(4, uploaded.TextureWarnings.Count);
        Assert.Equal(warnings, uploaded.TextureWarnings);
        Assert.All(uploaded.TextureWarnings, warning => Assert.Contains("se dibuja sin ella", warning, StringComparison.Ordinal));
        triangle.Surface = triangle.Surface with { ColorTexture = null, NormalTexture = null, MetallicRoughnessTexture = null, EmissionTexture = null };
        using var plain = renderer.Upload(triangle);
        byte[] Render(GpuMesh m) => renderer.RenderToTexture(32, 32, new() { Yaw = 0, Pitch = 0, Distance = .2f },
            () => renderer.Draw(m, Matrix4x4.Identity, Vector4.One));
        byte[] expected = Render(plain);
        for (int i = 0; i < 3; i++) Assert.Equal(expected, Render(uploaded));
        Assert.Equal(4, uploaded.TextureWarnings.Count);
        Assert.Equal(4, warnings.Count);
    }
}
