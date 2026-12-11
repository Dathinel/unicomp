// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text.Json;
using Unicomp.Core.Geometry;

namespace Unicomp.Core.Tests;

/// <summary>Contra dos GLB exportados por build/exportar-biblioteca.py (copias en Datos/).</summary>
public class GlbReaderTests
{
    private static GlbModel Load(string name) => GlbReader.Read(Path.Combine(AppContext.BaseDirectory, "Datos", name));

    [Theory]
    [InlineData(8_388_609, 0, 1, "image/png")]
    [InlineData(67_108_865, 0, 1, "image/png")]
    [InlineData(100, 1, 1, "image/png")]
    [InlineData(100, 0, 4097, "image/png")]
    [InlineData(100, 0, 1, "image/jpeg")]
    public void Unsupported_texture_keeps_the_mesh(int bytes, int buffer, int width, string mime)
    {
        byte[] glb = TexturedTriangle(bytes, buffer, width, mime);
        string path = Path.Combine(Path.GetTempPath(), "ucdatos-" + Guid.NewGuid().ToString("N") + ".glb");
        try
        {
            File.WriteAllBytes(path, glb);
            var model = GlbReader.Read(path);
            Assert.Equal(3, Assert.Single(Assert.Single(model.Meshes).Primitives).Positions.Length);
            Assert.Null(Assert.Single(model.Materials).Surface!.ColorTexture);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Unused_material_does_not_read_its_invalid_texture()
    {
        var model = GlbReader.Read(TexturedTriangle(100, 0, 1, "image/png", used: false, texture: 99));
        Assert.Single(model.Meshes);
        Assert.Null(Assert.Single(model.Materials).Surface!.ColorTexture);
    }

    [Fact]
    public void Used_texture_index_out_of_range_is_still_rejected()
    {
        Assert.Throws<InvalidDataException>(() => GlbReader.Read(TexturedTriangle(100, 0, 1, "image/png", texture: 99)));
    }

    [Fact]
    public void Supported_png_is_preserved()
    {
        var model = GlbReader.Read(TexturedTriangle(100, 0, 1, "image/png"));
        Assert.Equal(100, Assert.Single(model.Materials).Surface!.ColorTexture!.Length);
    }

    private static byte[] TexturedTriangle(int bytes, int buffer, int width, string mime, bool used = true, int texture = 0)
    {
        byte[] bin = new byte[36 + bytes];
        byte[] png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVQIHWP4z8DwHwAFgAI/ScLttAAAAABJRU5ErkJggg==");
        png.CopyTo(bin, 36);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(bin.AsSpan(52), (uint)width);
        string material = used ? ",\"material\":0" : "";
        string json = $$"""
            {"nodes":[{"mesh":0}],"scenes":[{"nodes":[0]}],
             "meshes":[{"primitives":[{"attributes":{"POSITION":0}{{material}}}]}],
             "accessors":[{"bufferView":0,"componentType":5126,"count":3,"type":"VEC3"}],
             "buffers":[{"byteLength":{{bin.Length}}},{"uri":"texturas.bin","byteLength":{{bytes}}}],
             "bufferViews":[{"buffer":0,"byteLength":36},{"buffer":{{buffer}},"byteOffset":36,"byteLength":{{bytes}}}],
             "images":[{"bufferView":1,"mimeType":"{{mime}}"}],"textures":[{"source":0}],
             "materials":[{"pbrMetallicRoughness":{"baseColorTexture":{"index":{{texture}} } } } ] }
            """;
        return GlbBytes(System.Text.Encoding.UTF8.GetBytes(json), bin);
    }

    [Fact]
    public void Fc51_pins_arrive_as_nodes_with_extras()
    {
        var model = Load("FC-51.glb");
        Assert.Equal(50, model.Nodes.Count);
        Assert.Equal(45, model.Meshes.Count);
        Assert.Equal(15, model.Materials.Count);

        var pin = Assert.Single(model.Nodes, n => n.Name == "pin_OUT");
        Assert.Equal(-1, pin.Mesh);
        var extras = pin.Extras!.Value;
        Assert.Equal("OUT", extras.GetProperty("pin").GetString());
        Assert.Equal("macho", extras.GetProperty("tipo").GetString());
        Assert.Equal(1f, extras.GetProperty("dir")[0].GetSingle());
        Assert.Equal(0.0232f, pin.Translation.X, 0.0001f);
        Assert.Equal(0.00254f, pin.Translation.Z, 0.0001f);
        Assert.Equal(JsonValueKind.Object, extras.ValueKind);
    }

    [Fact]
    public void Fc51_has_textured_material_and_valid_primitives()
    {
        var model = Load("FC-51.glb");
        Assert.Contains(model.Materials, m => m.BaseColorTexture >= 0);
        Assert.Contains(model.Materials, m => m.BaseColorTexture < 0 && m.BaseColor.Count == 4);
        foreach (var p in model.Meshes.SelectMany(m => m.Primitives))
        {
            Assert.True(p.Positions.Length > 0);
            Assert.Equal(p.Positions.Length, p.Normals.Length);
            Assert.Equal(p.Positions.Length * 2, p.TexCoords.Length);
            Assert.Equal(0, p.Indices.Length % 3);
            Assert.True(p.Indices.ToArray().Max() < p.Positions.Length);
            Assert.InRange(p.Material, 0, model.Materials.Count - 1);
        }
    }

    [Fact]
    public void Resistencia_330_has_two_legs_pointing_down_and_no_uvs()
    {
        var model = Load("Resistencia_330.glb");
        Assert.Equal(10, model.Nodes.Count);
        var legs = model.Nodes.Where(n => n.Extras is { } e && e.TryGetProperty("pin", out _)).ToList();
        Assert.Equal(2, legs.Count);
        Assert.All(legs, n => Assert.Equal("pata", n.Extras!.Value.GetProperty("tipo").GetString()));
        Assert.All(legs, n => Assert.Equal(-0.008f, n.Translation.Y, 0.0001f));
        Assert.All(model.Meshes.SelectMany(m => m.Primitives), p => Assert.Equal(0, p.TexCoords.Length));
        Assert.True(model.Meshes.Count < model.Nodes.Count, "las mallas repetidas se comparten");
        Assert.NotEmpty(model.RootNodes);
    }

    [Fact]
    public void Rejects_non_glb_bytes()
    {
        Assert.Throws<InvalidDataException>(() => GlbReader.Read(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20 }));
    }

    /// <summary>Un GLB mínimo: cabecera + chunk JSON (y BIN si se pasa), longitudes reales.</summary>
    private static byte[] GlbBytes(byte[] json, byte[]? bin = null, int jsonChunkLength = -1)
    {
        using var ms = new MemoryStream();
        void U32(uint v) => ms.Write(BitConverter.GetBytes(v));
        U32(0x46546C67); U32(2); U32(0); // magic, versión, largo total al final
        U32((uint)(jsonChunkLength < 0 ? json.Length : jsonChunkLength)); U32(0x4E4F534A); ms.Write(json);
        if (bin is not null) { U32((uint)bin.Length); U32(0x004E4942); ms.Write(bin); }
        var bytes = ms.ToArray();
        BitConverter.GetBytes((uint)bytes.Length).CopyTo(bytes, 8);
        return bytes;
    }

    [Fact]
    public void Malformed_glb_never_throws_low_level_exceptions()
    {
        byte[] J(string json) => System.Text.Encoding.UTF8.GetBytes(json);
        // Chunk que declara más de lo que trae el archivo.
        Assert.Throws<InvalidDataException>(() => GlbReader.Read(GlbBytes(J("{}"), jsonChunkLength: 100000)));
        // Escena fuera de rango.
        Assert.Throws<InvalidDataException>(() => GlbReader.Read(GlbBytes(J("""{"scene":5,"scenes":[{}]}"""))));
        // Primitiva que pide un accessor que no existe.
        Assert.Throws<InvalidDataException>(() => GlbReader.Read(GlbBytes(J("""{"meshes":[{"primitives":[{"attributes":{"POSITION":0}}]}]}"""))));
        // Accessor que apunta a un bufferView que no existe.
        Assert.Throws<InvalidDataException>(() => GlbReader.Read(GlbBytes(J("""{"meshes":[{"primitives":[{"attributes":{"POSITION":0}}]}],"accessors":[{"bufferView":9,"componentType":5126,"count":1,"type":"VEC3"}],"bufferViews":[]}"""))));
        // Accessor correcto pero sin chunk BIN.
        Assert.Throws<InvalidDataException>(() => GlbReader.Read(GlbBytes(J("""{"meshes":[{"primitives":[{"attributes":{"POSITION":0}}]}],"accessors":[{"bufferView":0,"componentType":5126,"count":1,"type":"VEC3"}],"bufferViews":[{"buffer":0,"byteOffset":0,"byteLength":12}]}"""))));
        // Accessor dentro de un BIN corto.
        Assert.Throws<InvalidDataException>(() => GlbReader.Read(GlbBytes(J("""{"meshes":[{"primitives":[{"attributes":{"POSITION":0}}]}],"accessors":[{"bufferView":0,"componentType":5126,"count":100,"type":"VEC3"}],"bufferViews":[{"buffer":0,"byteOffset":0,"byteLength":1200}]}"""), [1, 2, 3, 4])));
        // Nodo que apunta a una malla que no existe.
        Assert.Throws<InvalidDataException>(() => GlbReader.Read(GlbBytes(J("""{"nodes":[{"mesh":7}]}"""))));
        // JSON que ni siquiera lo es.
        Assert.Throws<InvalidDataException>(() => GlbReader.Read(GlbBytes([1, 2, 3])));
    }

    [Fact]
    public void Node_filter_splits_a_resistor_into_body_and_four_bands()
    {
        var model = Load("Resistencia_330.glb");
        var all = TriangleMesh.FromGlb(model);
        var body = TriangleMesh.FromGlb(model, n => !Unicomp.Core.Editor.ResistorBands.IsBandNode(n));
        var bands = Enumerable.Range(0, 4).Select(i => TriangleMesh.FromGlb(model, n => Unicomp.Core.Editor.ResistorBands.IsBandNode(n, i))).ToList();
        Assert.All(bands, b => Assert.NotEmpty(b.Indices));
        Assert.True(body.Indices.Count < all.Indices.Count);
        Assert.Equal(all.Positions.Count, body.Positions.Count + bands.Sum(b => b.Positions.Count));
    }
}
