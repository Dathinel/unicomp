// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Cad;
using Unicomp.Core.Cad.Kernel;

namespace Unicomp.Core.Tests.Cad;

/// <summary>Elegir caras, aristas y vértices con un rayo (el clic en el 3D) y usar lo elegido en redondeos, puntos, planos y «hasta vértice».</summary>
public sealed class PartPickTests
{
    private static readonly Point3d Down = new(0, 0, -1);

    /// <summary>Una caja de 40 × 30 × 10.</summary>
    private static (PartBuilder B, string Box, PartResult R) Box()
    {
        var b = new PartBuilder();
        string box = b.Extrude(b.Sketch(d => d.Rect(0, 0, 40, 30)), 10);
        return (b, box, b.Ok());
    }

    [OcctFact]
    public void A_click_on_the_top_picks_the_top_face()
    {
        var (b, box, r) = Box();
        var hit = PartPick.Pick(b.Regenerator, r.Body!, new Point3d(20, 15, 50), Down, PickKind.Face)!.Value;
        Assert.Equal(box, hit.Ref.Feature);
        Assert.Equal("cap-end", hit.Ref.Role);
        Assert.Equal(10, hit.At.Z, 9);
        Assert.Null(PartPick.Pick(b.Regenerator, r.Body!, new Point3d(60, 15, 50), Down, PickKind.Face));
    }

    [OcctFact]
    public void A_click_near_an_edge_picks_that_edge_and_a_fillet_on_it_rounds_only_it()
    {
        var (b, box, r) = Box();
        // Cerca del borde x = 40 de la tapa: la arista entre la tapa y el lado de x = 40 (30 mm de largo).
        var hit = PartPick.Pick(b.Regenerator, r.Body!, new Point3d(39.5, 12, 50), Down, PickKind.Edge)!.Value;
        Assert.Equal(2, hit.Ref.Faces!.Count);
        Assert.Contains(hit.Ref.Faces, f => f.Role == "cap-end");
        Assert.Equal(30, Kernel.Occt.Edge(r.Body!.Shape, hit.Index).Length, 9);
        string fillet = b.Add(FeatureKinds.Fillet, ("radius", "2"));
        b.Refs(fillet, "edges", hit.Ref);
        var rounded = b.Ok();
        Assert.Equal(40 * 30 * 10 - (1 - Math.PI / 4) * 4 * 30, PartBuilder.Volume(rounded), 6);
    }

    [OcctFact]
    public void A_click_near_a_corner_picks_the_vertex_for_a_point_a_plane_and_up_to_vertex()
    {
        var (b, box, r) = Box();
        var corner = PartPick.Pick(b.Regenerator, r.Body!, new Point3d(39, 29, 50), Down, PickKind.Vertex)!.Value;
        Assert.Equal(3, corner.Ref.Faces!.Count);
        string point = b.Add(FeatureKinds.Point, ("mode", "ref"));
        b.Refs(point, "ref", corner.Ref);
        var withPoint = b.Ok();
        Assert.Equal(new Point3d(40, 30, 10), withPoint.Of(point)!.Point);

        // Un plano por tres vértices de la tapa elegidos con el ratón: es la tapa, a z = 10.
        var others = new[] { (1.0, 1.0), (39.0, 1.0) }.Select(p => PartPick.Pick(b.Regenerator, r.Body!, new Point3d(p.Item1, p.Item2, 50), Down, PickKind.Vertex)!.Value.Ref);
        string plane = b.Add(FeatureKinds.Plane, ("mode", "threePoints"));
        b.Refs(plane, "points", [corner.Ref, .. others]);
        var frame = b.Ok().Of(plane)!.Plane!.Value;
        Assert.Equal(10, frame.Origin.Z, 9);
        Assert.Equal(1, Math.Abs(frame.Normal.Z), 9);

        // Una extrusión al lado «hasta vértice»: llega a la altura de la esquina elegida.
        string s = b.Sketch(d => d.Rect(50, 0, 10, 10));
        string tower = b.Extrude(s, 1, ("end", "upToVertex"));
        b.Refs(tower, "upTo", corner.Ref);
        var done = b.Ok();
        Assert.Equal(40 * 30 * 10 + 10 * 10 * 10, PartBuilder.Volume(done), 6);
    }
}
