// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Numerics;
using Unicomp.App.Views.Canvas.Logic;
using Unicomp.App.Views.Mechanics.Logic;
using Unicomp.Core.Fabrication;
using Unicomp.Core.Mechanics;

namespace Unicomp.App.Tests.Views;

/// <summary>El búfer de identificadores de cara (diseno-cad.md §8.5): codificar la cara en la malla, leer un píxel y una caja.</summary>
public class IdBufferTests
{
    private static Core.Geometry.TriangleMesh Plate()
    {
        var d = new Drawing2D();
        d.Polylines.Add(new Polyline(Layer.Cut, [new(0, 0), new(40, 0), new(40, 20), new(0, 20)], true));
        return MechanicsMesh.Extrude(d, 3, Vector4.One);
    }

    [Fact]
    public void The_id_mesh_carries_each_triangles_face_in_its_colour()
    {
        var mesh = Plate();
        var faces = IdBuffer.FacesOf(mesh);
        Assert.Equal(6, faces.Distinct().Count());
        var ids = IdBuffer.IdMesh(mesh);
        Assert.Equal(mesh.Indices.Count, ids.Positions.Count);
        for (int t = 0; t < faces.Length; t++)
        {
            var c = ids.Colors[t * 3];
            int face = (int)MathF.Round(c.X * 255) | (int)MathF.Round(c.Y * 255) << 8;
            Assert.Equal(faces[t] + 1, face);
        }
        Assert.Equal(6, IdBuffer.FittedFaces(mesh)!.Count);
        Assert.Equal(faces.Count(f => f == 2) * 3, IdBuffer.FaceMesh(mesh, 2, Vector4.One).Positions.Count);
    }

    [Fact]
    public void A_kernel_mesh_keeps_its_registered_faces()
    {
        var solid = new Core.Cad.Kernel.SolidMesh([0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 1], [0, 0, 1, 0, 0, 1, 0, 0, 1, 0, 0, 1], [0, 1, 2, 0, 2, 3], [7, 9]);
        var mesh = PartPanel.ToMesh(solid);
        Assert.Equal([6, 8], IdBuffer.FacesOf(mesh));
        Assert.Null(IdBuffer.FittedFaces(mesh));
    }

    /// <summary>Un búfer de 4 × 3 BGRA: la pieza en B y A, la cara en R y G; el rectángulo da cada id una vez con un píxel suyo.</summary>
    [Fact]
    public void Pixels_decode_to_part_and_face()
    {
        var bgra = new byte[4 * 3 * 4];
        void Put(int x, int y, int item, int face)
        {
            int o = (y * 4 + x) * 4;
            (bgra[o], bgra[o + 1], bgra[o + 2], bgra[o + 3]) = ((byte)(item & 0xFF), (byte)(face >> 8), (byte)(face & 0xFF), (byte)(item >> 8));
        }
        Put(1, 1, 3, 2);
        Put(2, 1, 3, 2);
        Put(3, 2, 300, 700);
        Assert.Equal(new IdHit(3, 2), IdBuffer.At(bgra, 4, 3, 2, 1));
        Assert.Equal(new IdHit(300, 700), IdBuffer.At(bgra, 4, 3, 3, 2));
        Assert.True(IdBuffer.At(bgra, 4, 3, 0, 0).IsEmpty);
        Assert.True(IdBuffer.At(bgra, 4, 3, 9, 9).IsEmpty);
        var region = IdBuffer.Region(bgra, 4, 3, 3, 2, 0, 0);
        Assert.Equal(2, region.Count);
        Assert.Equal((1, 1), region[new IdHit(3, 2)]);
        Assert.True(IdBuffer.Window(10, 40));
        Assert.False(IdBuffer.Window(40, 10));
    }
}
