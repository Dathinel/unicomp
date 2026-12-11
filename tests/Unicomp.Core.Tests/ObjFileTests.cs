// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Numerics;
using Unicomp.Core.Geometry;
using Unicomp.Core.Mechanics;
using Vector3 = System.Numerics.Vector3;

namespace Unicomp.Core.Tests;

public class ObjFileTests
{
    private const string Vertices = "v 0 0 0\nv 10 0 0\nv 10 10 0\nv 0 10 0\nv -5 5 0\n";

    [Theory]
    [InlineData("f 1 2 3", 1)]
    [InlineData("f 1 2 3 4", 2)]
    [InlineData("f 1 2 3 4 5", 3)]
    [InlineData("f -5 -4 -3", 1)]
    [InlineData("vt 0 0\nvn 0 0 1\nf 1/1/1 2/1/1 3/1/1", 1)]
    [InlineData("vn 0 0 1\nf 1//1 2//1 3//1", 1)]
    [InlineData("\n# comentario\n\nf 1 2 3 # cara\n", 1)]
    public void Cara_TriangulaYResuelveIndices(string faces, int count)
    {
        var item = Assert.Single(ObjFile.Read(Vertices + faces, "reserva"));
        Assert.Equal("reserva", item.Name);
        Assert.Equal(count, item.Mesh.TriangleCount);
        Vector3[] points = [new(0, 0, 0), new(10, 0, 0), new(10, 10, 0), new(0, 10, 0), new(-5, 5, 0)];
        for (int i = 0; i < count; i++)
        {
            Assert.Equal(points[0], item.Mesh.Vertex((int)item.Mesh.Triangles[3 * i]));
            Assert.Equal(points[i + 1], item.Mesh.Vertex((int)item.Mesh.Triangles[3 * i + 1]));
            Assert.Equal(points[i + 2], item.Mesh.Vertex((int)item.Mesh.Triangles[3 * i + 2]));
        }
    }

    [Theory]
    [InlineData("o uno\nf 1 2 3\no dos\nf 1 3 4", "uno,dos", "1,1")]
    [InlineData("g uno\nf 1 2 3\ng dos\nf 1 3 4", "uno,dos", "1,1")]
    [InlineData("o uno\ng cara1\nf 1 2 3\ng cara2\nf 1 3 4", "uno", "2")]
    [InlineData("f 1 2 3\no dos\nf 1 3 4", "reserva,dos", "1,1")]
    public void Objetos_RespetaNombresYGrupos(string faces, string names, string counts)
    {
        var items = ObjFile.Read(Vertices + faces, "reserva");
        Assert.Equal(names.Split(','), items.Select(i => i.Name));
        Assert.Equal(counts.Split(',').Select(s => int.Parse(s, System.Globalization.CultureInfo.InvariantCulture)), items.Select(i => i.Mesh.TriangleCount));
    }

    [Theory]
    [InlineData("v 0 0 0\nv 1 0 0\nv 0 1 0\nf 1 2 4", 4)]
    [InlineData("v 0 0 0\nv 1 0 0\nv 0 1 0\nf -4 2 3", 4)]
    [InlineData("# comentario\nv mal 0 0", 2)]
    [InlineData("\nv 0 0", 2)]
    [InlineData("v 0 0 0\nf 1 1", 2)]
    [InlineData("v 0 0 0\nf 0 1 1", 2)]
    public void DatoInvalido_IndicaLinea(string text, int line)
    {
        var error = Assert.Throws<InvalidDataException>(() => ObjFile.Read(text, "reserva"));
        Assert.Contains($"Línea {line}", error.Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("# sin geometria\n\n")]
    [InlineData("v 0 0 0\no vacio")]
    public void SinCaras_LanzaError(string text) =>
        Assert.Throws<InvalidDataException>(() => ObjFile.Read(text, "reserva"));

    [Fact]
    public void Cubo_IdaYVueltaConservaVolumenTraslacionYMaterial()
    {
        Vector3[] positions = [new(0, 0, 0), new(.01f, 0, 0), new(.01f, .01f, 0), new(0, .01f, 0),
            new(0, 0, .01f), new(.01f, 0, .01f), new(.01f, .01f, .01f), new(0, .01f, .01f)];
        uint[] indices = [0, 2, 1, 0, 3, 2, 4, 5, 6, 4, 6, 7, 0, 1, 5, 0, 5, 4,
            3, 7, 6, 3, 6, 2, 0, 4, 7, 0, 7, 3, 1, 2, 6, 1, 6, 5];
        var mesh = new TriangleMesh(positions, positions.Select(p => Vector3.Normalize(p - new Vector3(.005f))).ToArray(),
            Enumerable.Repeat(new Vector4(.2f, .4f, .6f, 1), 8).ToArray(), indices);
        string path = Path.Combine(Path.GetTempPath(), "unicomp-obj-" + Guid.NewGuid().ToString("N") + ".obj");
        string mtlPath = Path.ChangeExtension(path, ".mtl");
        try
        {
            Assert.Equal(12, ObjFile.Write(path, [new("cubo", mesh, Matrix4x4.CreateTranslation(.01f, 0, 0))]));
            string text = File.ReadAllText(path);
            var item = Assert.Single(ObjFile.Read(text, "reserva"));
            Assert.Equal("cubo", item.Name);
            Assert.Equal(12, item.Mesh.TriangleCount);
            Assert.Equal(1000, item.Mesh.Volume, 6);
            Assert.Equal(new Vector3(10, 0, 0), item.Mesh.Min);
            Assert.Equal(new Vector3(20, 10, 10), item.Mesh.Max);
            Assert.Contains("mtllib " + Path.GetFileName(mtlPath), text);
            Assert.Contains("usemtl m0", text);
            Assert.True(File.Exists(mtlPath));
            string material = File.ReadAllText(mtlPath);
            Assert.Contains("newmtl m0", material);
            Assert.Contains("Kd 0.2 0.4 0.6", material);
        }
        finally
        {
            File.Delete(path);
            File.Delete(mtlPath);
        }
    }
}
