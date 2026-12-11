// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Buffers.Binary;
using System.Text;
using System.Text.Json.Nodes;
using Unicomp.Core.Geometry;
using Unicomp.Core.Meshes;

namespace Unicomp.Core.Tests;

public class GlbRoundTripTests
{
    [Fact]
    public void El_regreso_de_Blender_conserva_pines_anclas_y_extras()
    {
        byte[] original = GlbWriter.Write(EditMesh.Cube(10).Triangulate());
        var editedMesh = EditMesh.Cube(12).Triangulate();
        byte[] edited = GlbWriter.Write(editedMesh);
        original = GlbRoundTrip.WithNodeExtras(original, new JsonObject { ["pins"] = new JsonArray("VCC", "GND"), ["anchors"] = new JsonArray("eje"), ["autor"] = "Alumno" });
        var result = GlbReader.Read(GlbRoundTrip.RestoreExtras(original, edited));
        Assert.Equal("Alumno", result.Nodes[0].Extras!.Value.GetProperty("autor").GetString());
        Assert.Equal(2, result.Nodes[0].Extras!.Value.GetProperty("pins").GetArrayLength());
        Assert.Equal("VCC", result.Nodes[0].Extras!.Value.GetProperty("pins")[0].GetString());
        Assert.Equal("GND", result.Nodes[0].Extras!.Value.GetProperty("pins")[1].GetString());
        Assert.Equal("eje", result.Nodes[0].Extras!.Value.GetProperty("anchors")[0].GetString());
        var primitive = result.Meshes[0].Primitives[0];
        // La cara [0, 3, 2, 1] empieza con dos X negativas; el convenio (x, z, −y) conserva X.
        Assert.Equal(-.006f, primitive.Positions.Span[1].X, 6);
        Assert.Equal(editedMesh.VertexCount, primitive.Positions.Length);
        for (int i = 0; i < editedMesh.VertexCount; i++)
        {
            var position = primitive.Positions.Span[i];
            Assert.Equal(editedMesh.Positions[i * 3] * .001f, position.X, 6);
            Assert.Equal(editedMesh.Positions[i * 3 + 2] * .001f, position.Y, 6);
            Assert.Equal(-editedMesh.Positions[i * 3 + 1] * .001f, position.Z, 6);
            var normal = primitive.Normals.Span[i];
            Assert.Equal(editedMesh.Normals[i * 3], normal.X, 6);
            Assert.Equal(editedMesh.Normals[i * 3 + 2], normal.Y, 6);
            Assert.Equal(-editedMesh.Normals[i * 3 + 1], normal.Z, 6);
        }
        Assert.Equal(editedMesh.Indices.Select(i => (uint)i), primitive.Indices.ToArray());
    }
}
