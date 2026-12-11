// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Numerics;
using Unicomp.Core.Meshes;

namespace Unicomp.Core.Tests;

public class MeshEditingTests
{
    [Fact]
    public void Una_cara_concava_se_triangula_sin_triangulos_invertidos()
    {
        var mesh = new EditMesh([new(0, 0, 0), new(3, 0, 0), new(3, 3, 0), new(2, 1, 0), new(0, 3, 0)], [[0, 1, 2, 3, 4]]);
        var t = mesh.Triangulate(); float area = 0;
        Vector3 P(int i) => new(t.Positions[i * 3], t.Positions[i * 3 + 1], t.Positions[i * 3 + 2]);
        for (int i = 0; i < t.Indices.Length; i += 3)
        {
            var cross = Vector3.Cross(P(t.Indices[i + 1]) - P(t.Indices[i]), P(t.Indices[i + 2]) - P(t.Indices[i]));
            Assert.True(cross.Z > 0); area += cross.Length() / 2;
        }
        Assert.Equal(6, area);
    }
    [Fact]
    public void El_cubo_tiene_medias_aristas_y_seleccion_enlazada()
    {
        var mesh = EditMesh.Cube(10);
        Assert.Equal(8, mesh.Vertices.Count);
        Assert.Equal(24, mesh.Edges.Count);
        Assert.All(mesh.Edges, e => Assert.True(e.Twin >= 0));
        Assert.Equal(8, mesh.Linked(0).Count);
        Assert.Equal(12, mesh.Triangulate().TriangleCount);
    }

    [Fact]
    public void Extruir_e_insertar_conservan_la_malla_cerrada_y_el_original()
    {
        var cube = EditMesh.Cube(10);
        var extruded = cube.Extrude(1, 2);
        Assert.Equal(12, extruded.Vertices.Count);
        Assert.All(extruded.Edges, e => Assert.True(e.Twin >= 0));
        var inset = cube.Inset(1, .25f);
        Assert.Equal(10, inset.Faces.Count);
        Assert.All(inset.Edges, e => Assert.True(e.Twin >= 0));
        Assert.Equal(8, cube.Vertices.Count);
    }

    [Fact]
    public void Transformar_simetrico_separar_unir_y_suavizar()
    {
        var cube = EditMesh.Cube(10);
        var moved = cube.Transform([0], Matrix4x4.CreateTranslation(0, 0, 2), mirrorX: true);
        Assert.Equal(cube.Vertices[0].Z + 2, moved.Vertices[0].Z);
        Assert.Equal(cube.Vertices[1].Z + 2, moved.Vertices[1].Z);
        var (remaining, detached) = cube.Separate([1]);
        Assert.Equal(5, remaining.Faces.Count);
        Assert.Single(detached.Faces);
        Assert.Equal(6, remaining.Join(detached).Faces.Count);
        Assert.True(cube.Smooth().SmoothNormals);
    }

    [Fact]
    public void La_pila_es_no_destructiva_y_Catmull_Clark_conserva_el_cierre()
    {
        var cube = EditMesh.Cube(10);
        var stack = new MeshPipeline(cube);
        stack.Modifiers.Add(new(MeshModifierKind.Subdivide));
        var result = stack.Evaluate();
        Assert.Equal(26, result.Vertices.Count);
        Assert.Equal(24, result.Faces.Count);
        Assert.All(result.Edges, e => Assert.True(e.Twin >= 0));
        Assert.Equal(8, cube.Vertices.Count);
        stack.Modifiers[0] = stack.Modifiers[0] with { Enabled = false };
        Assert.Equal(8, stack.Evaluate().Vertices.Count);
    }

    [Fact]
    public void Rechaza_topologia_invalida_y_transformaciones_no_finitas()
    {
        Assert.Throws<InvalidDataException>(() => new EditMesh([Vector3.Zero, Vector3.UnitX, Vector3.UnitY], [[0, 1, 9]]));
        Assert.Throws<InvalidDataException>(() => new EditMesh([Vector3.Zero, Vector3.UnitX, Vector3.UnitY], [[0, 1, 2], [0, 1, 2]]));
        Assert.Throws<InvalidDataException>(() => EditMesh.Cube(10).Transform([0], Matrix4x4.CreateScale(float.NaN)));
    }
}
