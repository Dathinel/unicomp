// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Numerics;
using System.Text.Json;
using Unicomp.Core.Cad;
using Unicomp.Core.Geometry;
using Unicomp.Core.Meshes;
using Unicomp.Core.Serialization;

namespace Unicomp.Core.Tests;

public class MeshSceneTests
{
    [Fact]
    public void Las_luces_se_validan_se_guardan_y_se_deshacen_con_el_montaje()
    {
        var session = new Unicomp.Core.Editor.EditorSession(TestCatalog.Create());
        using var live = session.Live;
        var lighting = new SceneLighting { Lights = [new() { Kind = LightKind.Area, Energy = 3, Color = [1, .5f, 0] }],
            Ambient = .4f, Shadows = true, Camera = [0, 0, .2f, 0, 0, 0, .8f] };
        lighting.Validate();
        session.Views.EditCad("luces", () => session.Views.Assembly.Lighting = lighting);
        var saved = AssemblyJson.Read(AssemblyJson.Write(session.Views.Assembly)).Lighting!;
        Assert.Equal(3, Assert.Single(saved.Lights).Energy);
        Assert.Equal(lighting.Camera, saved.Camera);
        session.Views.History.Undo();
        Assert.Null(session.Views.Assembly.Lighting);
        session.Views.History.Redo();
        Assert.Equal(.4f, session.Views.Assembly.Lighting!.Ambient);
        Assert.Throws<InvalidDataException>(() => (lighting with { Lights = Enumerable.Repeat(new SceneLight(), 5).ToList() }).Validate());
        Assert.Throws<InvalidDataException>(() => (lighting with { Lights = [new() { Direction = [0, 0, 0] }] }).Validate());
    }

    [Fact]
    public void El_diezmado_abierto_conserva_el_borde_y_reduce_el_interior()
    {
        const int size = 16;
        var points = new List<System.Numerics.Vector3>();
        var faces = new List<int[]>();
        for (int y = 0; y <= size; y++) for (int x = 0; x <= size; x++) points.Add(new(x, y, 0));
        for (int y = 0; y < size; y++) for (int x = 0; x < size; x++)
        {
            int a = y * (size + 1) + x, b = a + 1, c = a + size + 1, d = c + 1;
            faces.Add([a, b, d]); faces.Add([a, d, c]);
        }
        var mesh = new EditMesh(points, faces);
        var pipeline = new MeshPipeline(mesh);
        pipeline.Modifiers.Add(new(MeshModifierKind.Decimate, .5f));
        var result = pipeline.Evaluate();
        Assert.True(result.Faces.Count <= faces.Count / 2);
        Assert.Equal(mesh.Edges.Count(e => e.Twin < 0), result.Edges.Count(e => e.Twin < 0));
        var boundary = mesh.Edges.Where(e => e.Twin < 0).Select(e => mesh.Vertices[e.Vertex]).ToHashSet();
        Assert.True(boundary.SetEquals(result.Edges.Where(e => e.Twin < 0).Select(e => result.Vertices[e.Vertex])));
    }

    [Fact]
    public void El_diezmado_de_seis_mil_caras_es_estanco_y_tarda_menos_de_dos_segundos()
    {
        var mesh = EditMesh.Cube(10);
        for (int i = 0; i < 4; i++) mesh = MeshPipeline.Subdivide(mesh);
        var triangles = mesh.Triangulate();
        mesh = EditMesh.FromTriangles(triangles.Positions, triangles.Indices.Select(i => (uint)i).ToArray());
        mesh = mesh.Join(mesh.Transform(Enumerable.Range(0, mesh.Vertices.Count), Matrix4x4.CreateTranslation(20, 0, 0)));
        var stack = new MeshPipeline(mesh);
        stack.Modifiers.Add(new(MeshModifierKind.Decimate, .1f));
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var result = stack.Evaluate();
        clock.Stop();
        string measurement = FormattableString.Invariant($"Diezmado: {mesh.Faces.Count} caras -> {result.Faces.Count}, {clock.Elapsed.TotalMilliseconds:F1} ms");
        Console.WriteLine(measurement);
        if (Environment.GetEnvironmentVariable("UNICOMP_F12_METRICS") is { Length: > 0 } path) File.AppendAllText(path, measurement + Environment.NewLine);
        Assert.NotEmpty(result.Faces);
        Assert.True(result.Faces.Count <= mesh.Faces.Count * .1f);
        Assert.All(result.Edges, e => Assert.True(e.Twin >= 0));
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(2), $"Diezmado: {clock.Elapsed}");
    }

    [Fact]
    public void El_detalle_y_la_pila_sobreviven_guardar_clonar_y_deshacer()
    {
        var part = new PartDefinition { Detail = MeshDetail.FromMesh(EditMesh.Cube(2)), Surface = new PbrSurface { BaseColor = [1, 0, 0, 1], Metallic = .2f, Roughness = .7f } };
        part.Detail.Modifiers.Add(new(MeshModifierKind.LinearArray, 4, 3));
        var assembly = new Assembly(); assembly.Mechanics.PartDefinitions.Add(part);
        var read = AssemblyJson.Read(AssemblyJson.Write(assembly)).Mechanics.PartDefinitions[0];
        Assert.Equal(18, read.Detail!.Evaluate().Faces.Count);
        Assert.Equal(.2f, read.Surface!.Metallic);
        var clone = part.Clone(); clone.Detail!.Positions[0] = 99;
        Assert.NotEqual(99, part.Detail.Positions[0]);
    }

    [Fact]
    public void El_GLB_incluye_PBR_emision_transparencia_y_textura_embebida()
    {
        var material = new PbrSurface { BaseColor = [1, .1f, .2f, .5f], Metallic = .25f, Roughness = .6f, Emission = [1, .2f, 0],
            ColorTexture = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVQIHWP4z8DwHwAFgAI/ScLttAAAAABJRU5ErkJggg==") };
        byte[] glb = GlbWriter.Write(EditMesh.Cube(10).Triangulate(), material);
        var model = GlbReader.Read(glb);
        Assert.Equal(.25f, model.Materials[0].Metallic);
        Assert.Equal(material.ColorTexture, model.Materials[0].Surface!.ColorTexture);
        Assert.Equal(material.Emission, model.Materials[0].Surface!.Emission);
        Assert.Equal(.5f, model.Materials[0].Surface!.BaseColor[3]);
        int length = BitConverter.ToInt32(glb, 12);
        using var json = JsonDocument.Parse(glb.AsMemory(20, length));
        var root = json.RootElement;
        Assert.Equal("BLEND", root.GetProperty("materials")[0].GetProperty("alphaMode").GetString());
        Assert.Equal(1, root.GetProperty("textures").GetArrayLength());
        Assert.True(root.GetProperty("meshes")[0].GetProperty("primitives")[0].GetProperty("attributes").TryGetProperty("TEXCOORD_0", out _));
        Assert.Throws<InvalidDataException>(() => GlbWriter.Write(EditMesh.Cube(10).Triangulate(), material with { Roughness = float.NaN }));
    }

    [Theory]
    [InlineData(MeshModifierKind.Mirror)]
    [InlineData(MeshModifierKind.LinearArray)]
    [InlineData(MeshModifierKind.CircularArray)]
    [InlineData(MeshModifierKind.Solidify)]
    [InlineData(MeshModifierKind.Bevel)]
    [InlineData(MeshModifierKind.Decimate)]
    public void Los_modificadores_generan_topologia_cerrada(MeshModifierKind kind)
    {
        var stack = new MeshPipeline(EditMesh.Cube(10));
        stack.Modifiers.Add(new(kind, kind == MeshModifierKind.Bevel ? .2f : kind == MeshModifierKind.Decimate ? .5f : 2));
        var result = stack.Evaluate();
        Assert.NotEmpty(result.Faces);
        Assert.All(result.Edges, e => Assert.True(e.Twin >= 0));
        if (kind == MeshModifierKind.Decimate) Assert.True(result.Faces.Count < 12);
    }

    [Fact]
    public void El_corte_de_bucle_no_abre_el_cubo()
    {
        var result = EditMesh.Cube(10).LoopCut(0);
        Assert.Equal(10, result.Faces.Count);
        Assert.All(result.Edges, e => Assert.True(e.Twin >= 0));
    }
}
