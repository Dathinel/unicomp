using System.Text.Json;
using Unicomp.Core.Geometry;

namespace Unicomp.Core.Tests;

/// <summary>Contra dos GLB exportados por build/exportar-biblioteca.py (copias en Datos/).</summary>
public class GlbReaderTests
{
    private static GlbModel Load(string name) => GlbReader.Read(Path.Combine(AppContext.BaseDirectory, "Datos", name));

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
