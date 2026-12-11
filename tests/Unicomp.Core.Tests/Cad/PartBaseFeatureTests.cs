// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Cad;
using Unicomp.Core.Cad.Kernel;

namespace Unicomp.Core.Tests.Cad;

/// <summary>C2.3: extruir y cortar con cada condición de fin, revolución y geometría de referencia (diseno-cad.md §4.1).</summary>
public sealed class PartBaseFeatureTests
{
    private static (PartBuilder B, string Sketch, string Base) Plate(double w = 40, double h = 30, double t = 10)
    {
        var b = new PartBuilder();
        string s = b.Sketch(d => d.Rect(0, 0, w, h));
        return (b, s, b.Extrude(s, t));
    }

    private static Bounds3d Box(PartResult r) => Kernel.Occt.Bounds(r.Body!.Shape);

    [OcctFact]
    public void Blind_and_reverse()
    {
        var (b, _, e) = Plate();
        Assert.Equal(10, Box(b.Ok()).Max.Z, 6);
        b.Set(e, "reverse", "true");
        var r = b.Ok();
        Assert.Equal(-10, Box(r).Min.Z, 6);
        Assert.Equal(0, Box(r).Max.Z, 6);
    }

    [OcctFact]
    public void Midplane_and_two_directions()
    {
        var (b, _, e) = Plate();
        b.Set(e, "end", "midplane");
        var r = b.Ok();
        Assert.Equal(-5, Box(r).Min.Z, 6);
        Assert.Equal(5, Box(r).Max.Z, 6);
        b.Set(e, "end", "blind");
        b.Set(e, "end2", "blind");
        b.Set(e, "distance2", "4");
        r = b.Ok();
        Assert.Equal(-4, Box(r).Min.Z, 6);
        Assert.Equal(10, Box(r).Max.Z, 6);
        // Dos direcciones dan una sola cara lateral por tramo, no dos pegadas.
        Assert.Equal(4, PartBuilder.FacesOf(r, "side").Length);
        Assert.Equal(40 * 30 * 14, PartBuilder.Volume(r), 3);
    }

    [OcctFact]
    public void Cut_through_all_goes_through_the_whole_part()
    {
        var (b, _, _) = Plate();
        string s = b.Sketch(d => d.Circle(20, 15, 5), TopoRef.Origin("xy") );
        string cut = b.Extrude(s, 1, ("op", "cut"), ("end", "throughAll"));
        // Desde el plano XY (z = 0) hacia +z atraviesa los 10 mm.
        var r = b.Ok();
        Assert.Equal(12000 - Math.PI * 25 * 10, PartBuilder.Volume(r), 2);
        Assert.Single(PartBuilder.FacesOf(r, "side", "S2.C1"));
        Assert.Equal(cut, r.Body!.Names[PartBuilder.FacesOf(r, "side", "S2.C1")[0] - 1].Feature);
    }

    [OcctFact]
    public void Cut_up_to_next_stops_at_the_pocket_floor()
    {
        // Placa de 10 con un bolsillo de 4 por abajo: un corte desde arriba «hasta el siguiente» se para en el techo del bolsillo.
        var (b, _, _) = Plate();
        string pocket = b.Sketch(d => d.Rect(10, 5, 20, 20));
        b.Extrude(pocket, 4, ("op", "cut"));
        string top = b.Sketch(d => d.Rect(15, 10, 10, 10), new TopoRef { Feature = "F2", Role = "cap-end" });
        b.Extrude(top, 1, ("op", "cut"), ("end", "upToNext"), ("reverse", "true"));
        var r = b.Ok();
        double expected = 12000 - 20 * 20 * 4 - 10 * 10 * 6;
        Assert.Equal(expected, PartBuilder.Volume(r), 2);
    }

    [OcctFact]
    public void Boss_up_to_next_stops_at_the_first_wall()
    {
        var b = new PartBuilder();
        string wall = b.Sketch(d => d.Rect(30, 0, 5, 20));
        b.Extrude(wall, 20);
        string boss = b.Sketch(d => d.Rect(0, 5, 10, 10), TopoRef.Origin("yz"));
        b.Extrude(boss, 1, ("end", "upToNext"));
        var r = b.Ok();
        Assert.Equal(5 * 20 * 20 + 30 * 10 * 10, PartBuilder.Volume(r), 2);
    }

    [OcctFact]
    public void Up_to_face_follows_a_sloped_face()
    {
        // Una rampa (cuña) y un saliente desde abajo hasta su cara inclinada: el volumen es el del prisma recortado.
        var b = new PartBuilder();
        string side = b.Sketch(d => d.Polygon((0, 0), (40, 0), (40, 20), (0, 10)), TopoRef.Origin("xz"));
        string wedge = b.Extrude(side, 30, ("reverse", "true"));
        var r = b.Ok();
        int slope = Enumerable.Range(1, r.Body!.Names.Length).Single(i => r.Body.Names[i - 1].Entity == "S1.L3");
        string pin = b.Sketch(d => d.Rect(10, 10, 10, 10));
        string e = b.Extrude(pin, 1, ("op", "cut"), ("end", "upToFace"));
        b.Refs(e, "upTo", b.FaceRef(r, slope));
        r = b.Ok();
        // El techo de la rampa va de z 10 (x 0) a z 20 (x 40): sobre x 10..20 la altura media es 13,75.
        Assert.Equal(40 * 30 * 15 - 10 * 10 * 13.75, PartBuilder.Volume(r), 2);
    }

    [OcctFact]
    public void Up_to_vertex_uses_the_vertex_height()
    {
        var (b, _, _) = Plate();
        var r = b.Ok();
        int v = Enumerable.Range(1, Kernel.Occt.Count(r.Body!.Shape, SubshapeKind.Vertex)).First(i => Kernel.Occt.SubshapeBounds(r.Body.Shape, SubshapeKind.Vertex, i).Min.Z > 9);
        string s = b.Sketch(d => d.Rect(50, 0, 10, 10));
        string e = b.Extrude(s, 1, ("end", "upToVertex"), ("op", "newBody"));
        b.Refs(e, "upTo", b.Regenerator.VertexRef(r.Body!, v));
        r = b.Ok();
        Assert.Equal(12000 + 1000, PartBuilder.Volume(r), 2);
        Assert.Equal(2, Kernel.Occt.Count(r.Body!.Shape, SubshapeKind.Solid));
    }

    [OcctFact]
    public void Draft_angle_tapers_the_sides()
    {
        var b = new PartBuilder();
        string s = b.Sketch(d => d.Rect(-10, -10, 20, 20));
        string e = b.Extrude(s, 10, ("draft", "5"));
        var r = b.Ok();
        // Tronco de pirámide: lado 20 abajo y 20 − 2·10·tan 5° arriba.
        double top = 20 - 2 * 10 * Math.Tan(5 * Math.PI / 180);
        double expected = 10 / 3.0 * (400 + top * top + 20 * top);
        Assert.Equal(expected, PartBuilder.Volume(r), 1);
        b.Set(e, "draftOutward", "true");
        Assert.True(PartBuilder.Volume(b.Ok()) > 4000);
    }

    [OcctFact]
    public void Thin_wall_of_a_closed_and_an_open_profile()
    {
        var (b, s, e) = Plate(40, 30, 10);
        b.Set(e, "thin", "2");
        var r = b.Ok();
        Assert.Equal((40 * 30 - 36 * 26) * 10, PartBuilder.Volume(r), 2);
        b.Set(e, "thinSide", "outside");
        Assert.Equal((44 * 34 - 40 * 30) * 10, PartBuilder.Volume(b.Ok()), 2);

        var open = new PartBuilder();
        string l = open.Sketch(d => { d.Line(0, 0, 30, 0); d.Line(30, 0, 30, 20); });
        open.Extrude(l, 10, ("thin", "2"));
        // Banda en L centrada: 2 × (30 + 20) con el inglete de la esquina.
        Assert.Equal(2 * (30 + 20) * 10, PartBuilder.Volume(open.Ok()), 2);
    }

    [OcctFact]
    public void Chosen_regions_and_islands()
    {
        var b = new PartBuilder();
        string s = b.Sketch(d => { d.Rect(0, 0, 10, 10); d.Rect(20, 0, 10, 10); d.Rect(40, 0, 10, 10); d.Circle(45, 5, 2); });
        string e = b.Extrude(s, 5);
        var all = b.Ok();
        Assert.Equal(3 * 500 - Math.PI * 4 * 5, PartBuilder.Volume(all), 2);
        b.Set(e, "regions", "1");
        Assert.Equal(500, PartBuilder.Volume(b.Ok()), 3);
        b.Set(e, "regions", "7");
        Assert.Equal(FeatureStatus.Error, b.Regenerate().Of(e)!.Status);
    }

    [OcctFact]
    public void Open_profile_without_thin_wall_is_red_with_the_reason()
    {
        var b = new PartBuilder();
        string s = b.Sketch(d => d.Line(0, 0, 10, 0));
        string e = b.Extrude(s, 5);
        var r = b.Regenerate();
        Assert.Equal(FeatureStatus.Error, r.Of(e)!.Status);
        Assert.Contains("abierto", r.Of(e)!.Message, StringComparison.Ordinal);
        Assert.True(r.Blocks);
    }

    [OcctFact]
    public void Intersect_keeps_the_common_volume()
    {
        var (b, _, _) = Plate(40, 30, 10);
        string s = b.Sketch(d => d.Rect(30, 20, 20, 20));
        b.Extrude(s, 10, ("op", "intersect"));
        Assert.Equal(10 * 10 * 10, PartBuilder.Volume(b.Ok()), 3);
    }

    [OcctFact]
    public void Revolve_full_partial_two_directions_and_cut()
    {
        var b = new PartBuilder();
        // Perfil 10 × 20 a 5 mm del eje y (línea de construcción x = 0) en el plano XY.
        string s = b.Sketch(d => { d.Rect(5, 0, 10, 20); d.Line(0, 0, 0, 20, construction: true); });
        string rev = b.Add(FeatureKinds.Revolve, ("sketch", s));
        b.Refs(rev, "axis", TopoRef.SketchEntity(s, "L5"));
        var r = b.Ok();
        double ring = Math.PI * (15 * 15 - 5 * 5) * 20;
        Assert.Equal(ring, PartBuilder.Volume(r), 1);
        Assert.Empty(PartBuilder.FacesOf(r, "cap-start"));
        b.Set(rev, "angle", "90");
        r = b.Ok();
        Assert.Equal(ring / 4, PartBuilder.Volume(r), 1);
        Assert.Single(PartBuilder.FacesOf(r, "cap-start"));
        b.Set(rev, "angle2", "45");
        Assert.Equal(ring * 135 / 360, PartBuilder.Volume(b.Ok()), 1);
        b.Set(rev, "angle", "360");
        b.Set(rev, "angle2", "");
        // Ranura anular cortada por revolución alrededor del eje Y del origen.
        string g = b.Sketch(d => d.Rect(13, 8, 4, 4));
        string cut = b.Add(FeatureKinds.Revolve, ("sketch", g), ("op", "cut"));
        b.Refs(cut, "axis", TopoRef.Origin("y"));
        Assert.Equal(ring - Math.PI * (15 * 15 - 13 * 13) * 4, PartBuilder.Volume(b.Ok()), 1);
    }

    [OcctFact]
    public void Reference_planes_axes_and_points()
    {
        var (b, _, _) = Plate(40, 30, 10);
        var r = b.Ok();
        string offset = b.Add(FeatureKinds.Plane, ("mode", "offset"), ("distance", "25"));
        b.Refs(offset, "plane", TopoRef.Origin("xy"));
        string mid = b.Add(FeatureKinds.Plane, ("mode", "midplane"));
        b.Refs(mid, "planes", b.FaceRef(r, PartBuilder.FacesOf(r, "side", "S1.L2")[0]), b.FaceRef(r, PartBuilder.FacesOf(r, "side", "S1.L4")[0]));
        string angled = b.Add(FeatureKinds.Plane, ("mode", "angle"), ("angle", "90"));
        b.Refs(angled, "plane", TopoRef.Origin("xy"));
        b.Refs(angled, "axis", TopoRef.Origin("x"));
        string three = b.Add(FeatureKinds.Plane, ("mode", "threePoints"));
        string p1 = b.Add(FeatureKinds.Point, ("mode", "coordinates"), ("x", "0"), ("y", "0"), ("z", "10"));
        string p2 = b.Add(FeatureKinds.Point, ("mode", "coordinates"), ("x", "40"), ("y", "0"), ("z", "10"));
        string p3 = b.Add(FeatureKinds.Point, ("mode", "coordinates"), ("x", "0"), ("y", "30"), ("z", "10"));
        // El plano por tres puntos va detrás de ellos.
        Assert.Null(b.Part.Move(three, b.Part.Features.Count - 1));
        b.Refs(three, "points", TopoRef.OfFeature(p1, "point"), TopoRef.OfFeature(p2, "point"), TopoRef.OfFeature(p3, "point"));
        string axis = b.Add(FeatureKinds.Axis, ("mode", "twoPlanes"));
        b.Refs(axis, "planes", TopoRef.OfFeature(mid, "plane"), TopoRef.Origin("xy"));
        string tangentBase = b.Sketch(d => d.Circle(80, 0, 5));
        b.Extrude(tangentBase, 10, ("op", "newBody"));
        r = b.Ok();
        string tangent = b.Add(FeatureKinds.Plane, ("mode", "tangent"));
        b.Refs(tangent, "face", b.FaceRef(r, PartBuilder.FacesOf(r, "side", "S2.C1")[0]));
        b.Refs(tangent, "plane", TopoRef.Origin("yz"));
        r = b.Ok();

        Assert.Equal(25, r.Of(offset)!.Plane!.Value.Origin.Z, 9);
        var m = r.Of(mid)!.Plane!.Value;
        Assert.Equal(20, Vec.Dot(m.Origin, new Point3d(1, 0, 0)), 6);
        Assert.Equal(1, Math.Abs(m.Normal.X), 9);
        Assert.Equal(1, Math.Abs(r.Of(angled)!.Plane!.Value.Normal.Y), 9);
        Assert.Equal(10, r.Of(three)!.Plane!.Value.Origin.Z, 9);
        Assert.Equal(1, Math.Abs(r.Of(three)!.Plane!.Value.Normal.Z), 9);
        var (ap, ad) = r.Of(axis)!.Axis!.Value;
        Assert.Equal(1, Math.Abs(ad.Y), 9);
        Assert.Equal(20, ap.X, 6);
        Assert.Equal(85, Vec.Dot(r.Of(tangent)!.Plane!.Value.Origin, new Point3d(1, 0, 0)), 6);

        // Un boceto en el plano desfasado y una extrusión hacia abajo hasta la pieza.
        string up = b.Sketch(d => d.Rect(5, 5, 5, 5), TopoRef.OfFeature(offset, "plane"));
        b.Extrude(up, 1, ("end", "upToNext"), ("reverse", "true"));
        r = b.Ok();
        Assert.Equal(12000 + Math.PI * 25 * 10 + 25 * 15, PartBuilder.Volume(r), 1);
    }

    [OcctFact]
    public void Sketch_on_a_face_follows_the_face()
    {
        var (b, _, e) = Plate(40, 30, 10);
        var r = b.Ok();
        string s = b.Sketch(d => d.Rect(5, 5, 10, 10), b.FaceRef(r, PartBuilder.FacesOf(r, "cap-end")[0]));
        b.Extrude(s, 5);
        Assert.Equal(15, Box(b.Ok()).Max.Z, 6);
        b.Set(e, "distance", "12");
        r = b.Ok();
        Assert.Equal(17, Box(r).Max.Z, 6);
        Assert.Equal(40 * 30 * 12 + 500, PartBuilder.Volume(r), 3);
    }
}
