// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Meshes;

namespace Unicomp.Core.Tests;

public class BlenderBridgeTests
{
    [Fact]
    public void Cycles_escribe_luces_y_las_pasa_al_guion_sin_necesitar_Blender()
    {
        string folder = Path.Combine(Path.GetTempPath(), "ucf12-luces-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var lighting = new SceneLighting { Lights = [new() { Kind = LightKind.Spot, Energy = 7 }],
                Shadows = false, Ambient = .4f, Camera = [0, 0, .2f, 0, 0, 0, .8f] };
            var start = BlenderBridge.PrepareRender("ausente.exe", folder, "escena.glb", "render.png", 64, 64, lighting);
            string file = Path.Combine(folder, "luces.json");
            using var json = System.Text.Json.JsonDocument.Parse(File.ReadAllText(file));
            Assert.Equal(7, json.RootElement.GetProperty("lights")[0].GetProperty("energy").GetSingle());
            Assert.False(json.RootElement.GetProperty("shadows").GetBoolean());
            Assert.Equal(7, json.RootElement.GetProperty("camera").GetArrayLength());
            Assert.Equal(file, start.ArgumentList.Last());
            Assert.True(start.ArgumentList.IndexOf(file) > start.ArgumentList.IndexOf("--"));
            Assert.Contains("--background", start.ArgumentList);
            string script = File.ReadAllText(Path.Combine(folder, "render.py"));
            Assert.Contains("open(args[4]", script, StringComparison.Ordinal);
            Assert.Contains("json.load(source)", script, StringComparison.Ordinal);
            Assert.Contains("lighting['lights']", script, StringComparison.Ordinal);
            Assert.Contains("lighting['camera']", script, StringComparison.Ordinal);
            Assert.Contains("bpy.data.images.load(lighting['hdriFile'])", script, StringComparison.Ordinal);
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public async Task Sin_Blender_da_un_motivo_sin_lanzar_procesos()
    {
        var result = await BlenderBridge.RenderAsync("ausente.exe", "escena.glb", "render.png", 64, 64, null, CancellationToken.None);
        Assert.False(result.Rendered);
        Assert.Contains("Blender", result.Message, StringComparison.Ordinal);
    }

    [BlenderFact]
    public async Task Cycles_renderiza_un_GLB_con_material_y_cierra_el_proceso()
    {
        string folder = Path.Combine(Path.GetTempPath(), "ucf12-cycles-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            string glb = Path.Combine(folder, "pieza.glb"), png = Path.Combine(folder, "portada.png");
            File.WriteAllBytes(glb, Geometry.GlbWriter.Write(EditMesh.Cube(10).Triangulate(), new PbrSurface { BaseColor = [1, .02f, .01f, 1] }));
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            var result = await BlenderBridge.RenderAsync(BlenderBridge.Find(), glb, png, 64, 64, null, timeout.Token);
            Assert.True(result.Rendered, result.Message);
            Assert.Equal(new byte[] { 137, 80, 78, 71 }, File.ReadAllBytes(png)[..4]);
            Assert.Empty(Directory.GetDirectories(folder));
        }
        finally { Directory.Delete(folder, true); }
    }
}

public sealed class BlenderFactAttribute : FactAttribute
{
    public BlenderFactAttribute()
    {
        if (BlenderBridge.Find() is null) Skip = "Blender no está instalado: Cycles es opcional.";
    }
}
