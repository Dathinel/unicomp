// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Cad.Kernel;
using Unicomp.Core.Fabrication;
using Unicomp.Core.Mechanics;

namespace Unicomp.Core.Tests;

/// <summary>Caras de las mallas sin B-rep para elegir con el ratón y relacionar (C4): planos y cilindros con su eje y su radio.</summary>
public class MeshFacesTests
{
    [Fact]
    public void An_extruded_plate_with_a_hole_has_six_planes_and_one_cylinder()
    {
        var d = new Drawing2D();
        d.Polylines.Add(new Polyline(Layer.Cut, [new(0, 0), new(40, 0), new(40, 20), new(0, 20)], true));
        d.Circles.Add(new Circle(Layer.Cut, 20, 10, 5));
        var (faceOf, faces) = MeshFaces.Segment(MechanicsMesh.Extrude(d, 3, System.Numerics.Vector4.One));
        Assert.DoesNotContain(-1, faceOf);
        Assert.Equal(6, faces.Count(f => f.Kind == MateGeometry.Plane));
        var hole = Assert.Single(faces, f => f.Kind == MateGeometry.Axis);
        Assert.Equal(5, hole.Radius, 1);
        Assert.Equal(1, Math.Abs(hole.Direction.Z), 6);
        Assert.Equal(20, hole.Origin.X, 1);
        Assert.Equal(10, hole.Origin.Y, 1);
        var top = Assert.Single(faces, f => f.Kind == MateGeometry.Plane && f.Direction.Z > 0.99);
        Assert.Equal(3, top.Origin.Z, 6);
        // El agujero va en 36 lados: 0,4 mm² menos que el círculo.
        Assert.Equal(40 * 20 - 18 * 25 * Math.Sin(Math.PI / 18), top.Area, 1e-3);
    }

    [Fact]
    public void A_bolt_shank_is_an_axis_of_its_radius()
    {
        var mesh = CommercialMesh.Build(MechanicsLibraryTests.Commercials(), "DIN933-M8x60");
        var (_, faces) = MeshFaces.Segment(mesh);
        var shank = faces.Where(f => f.Kind == MateGeometry.Axis).MaxBy(f => f.Area)!;
        Assert.Equal(4, shank.Radius, 1);
        Assert.Equal(1, Math.Abs(shank.Direction.Y), 6);
        Assert.Equal(0, shank.Origin.X, 6);
        Assert.Equal(0, shank.Origin.Z, 6);
        var r = MeshFaces.Ref("P23", shank)!;
        Assert.Equal((MateGeometry.Axis, "P23"), (r.Kind, r.PartId));
    }
}
