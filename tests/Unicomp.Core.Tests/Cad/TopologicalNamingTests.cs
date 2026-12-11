// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Cad;
using Unicomp.Core.Cad.Kernel;

namespace Unicomp.Core.Tests.Cad;

/// <summary>
/// C2.4: los veinte casos de libro de los nombres topológicos (diseno-cad.md §4.3). Cada referencia se guarda como consulta
/// (operación, entidad del boceto y papel) y se resuelve por el historial de OCCT; si no, por parecido (ámbar); si no, en rojo.
/// </summary>
public sealed class TopologicalNamingTests
{
    /// <summary>Bloque de 60 × 40 × 20 con un redondeo de 3 en la arista de arriba del lado S1.L1 (y = 0).</summary>
    private static (PartBuilder B, string Sketch, string Extrude, string Fillet) Block()
    {
        var b = new PartBuilder();
        string s = b.Sketch(d => d.Rect(0, 0, 60, 40));
        string e = b.Extrude(s, 20);
        var r = b.Ok();
        string f = b.Add(FeatureKinds.Fillet, ("radius", "3"), ("tangentChain", "false"));
        b.Refs(f, "edges", Edge(b, r, "S1.L1"));
        return (b, s, e, f);
    }

    private static TopoRef Edge(PartBuilder b, PartResult r, string line, string cap = "cap-end") =>
        b.EdgeRef(r, PartBuilder.EdgeBetween(r, PartBuilder.FacesOf(r, cap)[0], PartBuilder.FacesOf(r, "side", line)[0]));

    /// <summary>Dónde quedó el redondeo: el centro de su cara.</summary>
    private static Point3d FilletAt(PartResult r, string fillet)
    {
        int face = Enumerable.Range(1, r.Body!.Names.Length).Single(i => r.Body.Names[i - 1].Feature == fillet && r.Body.Names[i - 1].Role == "fillet");
        return Kernel.Occt.Face(r.Body.Shape, face).Centroid;
    }

    private static double RemovedByFillet(double r, double length) => (1 - Math.PI / 4) * r * r * length;

    private static string Hole(PartBuilder b, double x, double y, double radius = 4)
    {
        string s = b.Sketch(d => d.Circle(x, y, radius));
        return b.Extrude(s, 20, ("op", "cut"));
    }

    // 1
    [OcctFact]
    public void Adding_a_hole_before_the_fillet_keeps_it_on_its_edge()
    {
        var (b, _, _, f) = Block();
        var before = FilletAt(b.Ok(), f);
        string h = Hole(b, 30, 20);
        Assert.Null(b.Part.Move(b.Part.Features[^2].Id, 2));
        Assert.Null(b.Part.Move(h, 3));
        Assert.True(b.Part.IndexOf(h) < b.Part.IndexOf(f));
        var r = b.Ok();
        Assert.Equal(FeatureStatus.Ok, r.Of(f)!.Status);
        Assert.Equal(before, FilletAt(r, f));
    }

    // 2
    [OcctFact]
    public void Adding_a_hole_after_the_fillet_does_not_touch_it()
    {
        var (b, _, _, f) = Block();
        var before = FilletAt(b.Ok(), f);
        Hole(b, 30, 20);
        var r = b.Ok();
        Assert.Equal(before, FilletAt(r, f));
        Assert.Equal(48000 - RemovedByFillet(3, 60) - Math.PI * 16 * 20, PartBuilder.Volume(r), 2);
    }

    // 3
    [OcctFact]
    public void Rectangle_to_hexagon_keeps_the_fillet_on_the_edge_that_survives()
    {
        var (b, s, _, f) = Block();
        // El hexágono conserva L1 (la base de y = 0, de x 0 a 60) y cambia los otros tramos.
        var sk = b[s].Sketch!;
        sk.Entities.Clear();
        var draw = new SketchDraw(sk);
        draw.Polygon((0, 0), (60, 0), (75, 20), (60, 40), (0, 40), (-15, 20));
        var r = b.Ok();
        Assert.Equal(FeatureStatus.Ok, r.Of(f)!.Status);
        var at = FilletAt(r, f);
        Assert.Equal(30, at.X, 6);
        Assert.True(at.Y < 3 && at.Z > 17);
    }

    // 4
    [OcctFact]
    public void Removing_the_referred_segment_leaves_the_fillet_red()
    {
        var (b, s, _, f) = Block();
        var sk = b[s].Sketch!;
        sk.Entities.Clear();
        new SketchDraw(sk).Circle(30, 20, 15);
        var r = b.Regenerate();
        Assert.Equal(FeatureStatus.Error, r.Of(f)!.Status);
        Assert.True(r.Blocks);
    }

    // 5
    [OcctFact]
    public void Deleting_the_referred_face_leaves_the_sketch_red_and_blocks_the_rest()
    {
        var b = new PartBuilder();
        string s = b.Sketch(d => d.Rect(0, 0, 60, 40));
        string e = b.Extrude(s, 20);
        var r0 = b.Ok();
        string bossSketch = b.Sketch(d => d.Rect(10, 10, 10, 10), b.FaceRef(r0, PartBuilder.FacesOf(r0, "cap-end")[0]));
        b.Extrude(bossSketch, 10);
        var r = b.Ok();
        // Un boceto en el costado x = 20 del saliente, y un pivote sobre él.
        string onSide = b.Sketch(d => d.Circle(15, 25, 2), b.FaceRef(r, PartBuilder.FacesOf(r, "side", "S2.L2")[0]));
        string pin = b.Extrude(onSide, 5);
        Assert.Equal(FeatureStatus.Ok, b.Regenerate().Of(pin)!.Status);
        // Antes del boceto, un corte desde arriba de la placa se lleva todo el saliente (y su costado).
        string top = b.Sketch(d => d.Rect(5, 5, 20, 20), new TopoRef { Feature = e, Role = "cap-end" });
        string cut = b.Extrude(top, 1, ("op", "cut"), ("end", "throughAll"));
        Assert.Null(b.Part.Move(top, b.Part.IndexOf(onSide)));
        Assert.Null(b.Part.Move(cut, b.Part.IndexOf(onSide)));
        var after = b.Regenerate();
        Assert.Equal(FeatureStatus.Ok, after.Of(cut)!.Status);
        Assert.Equal(FeatureStatus.Error, after.Of(onSide)!.Status);
        Assert.Equal(FeatureStatus.Blocked, after.Of(pin)!.Status);
        Assert.True(after.Blocks);
    }

    // 6
    [OcctFact]
    public void Pattern_from_four_to_six_keeps_the_reference_to_copy_two()
    {
        var b = new PartBuilder();
        string s = b.Sketch(d => d.Rect(0, 0, 140, 30));
        b.Extrude(s, 5);
        string bs = b.Sketch(d => d.Rect(5, 10, 10, 10));
        string boss = b.Extrude(bs, 15);
        string p = b.Add(FeatureKinds.LinearPattern, ("features", boss), ("count", "4"), ("spacing", "20"));
        b.Refs(p, "direction", TopoRef.Origin("x"));
        var r = b.Ok();
        // Redondeo en la arista de arriba de la copia 2 (x 45..55).
        int top = PartBuilder.FacesOf(r, "copy").Single(i => r.Body!.Names[i - 1].Instance == 2 && r.Body.Names[i - 1].Entity!.Contains(":cap-end:", StringComparison.Ordinal));
        int side = PartBuilder.FacesOf(r, "copy").Single(i => r.Body!.Names[i - 1].Instance == 2 && r.Body.Names[i - 1].Entity!.Contains(":S2.L1", StringComparison.Ordinal));
        string f = b.Add(FeatureKinds.Fillet, ("radius", "1"), ("tangentChain", "false"));
        b.Refs(f, "edges", b.EdgeRef(r, PartBuilder.EdgeBetween(r, top, side)));
        var at4 = FilletAt(b.Ok(), f);
        b.Set(p, "count", "6");
        var r6 = b.Ok();
        Assert.Equal(FeatureStatus.Ok, r6.Of(f)!.Status);
        Assert.Equal(at4, FilletAt(r6, f));
        Assert.Equal(50, at4.X, 6);
    }

    // 7
    [OcctFact]
    public void Pattern_from_six_to_four_leaves_a_reference_to_copy_five_red()
    {
        var b = new PartBuilder();
        string s = b.Sketch(d => d.Rect(0, 0, 140, 30));
        b.Extrude(s, 5);
        string bs = b.Sketch(d => d.Rect(5, 10, 10, 10));
        string boss = b.Extrude(bs, 15);
        string p = b.Add(FeatureKinds.LinearPattern, ("features", boss), ("count", "6"), ("spacing", "20"));
        b.Refs(p, "direction", TopoRef.Origin("x"));
        var r = b.Ok();
        int top = PartBuilder.FacesOf(r, "copy").Single(i => r.Body!.Names[i - 1].Instance == 5 && r.Body.Names[i - 1].Entity!.Contains(":cap-end:", StringComparison.Ordinal));
        string sk = b.Sketch(d => d.Circle(0, 0, 1), new TopoRef { Feature = p, Role = "copy", Entity = r.Body!.Names[top - 1].Entity, Instance = 5 });
        string pin = b.Extrude(sk, 2);
        Assert.Equal(FeatureStatus.Ok, b.Regenerate().Of(pin)!.Status);
        b.Set(p, "count", "4");
        Assert.Equal(FeatureStatus.Error, b.Regenerate().Of(sk)!.Status);
    }

    // 8
    [OcctFact]
    public void Sketch_on_the_top_face_follows_a_taller_extrusion()
    {
        var (b, _, e, _) = Block();
        var r = b.Ok();
        string s = b.Sketch(d => d.Rect(20, 15, 10, 10), b.FaceRef(r, PartBuilder.FacesOf(r, "cap-end")[0]));
        b.Extrude(s, 5);
        b.Set(e, "distance", "35");
        Assert.Equal(40, Kernel.Occt.Bounds(b.Ok().Body!.Shape).Max.Z, 6);
    }

    // 9
    [OcctFact]
    public void Sketch_on_a_side_face_survives_a_wider_block()
    {
        var (b, s, _, _) = Block();
        var r = b.Ok();
        string side = b.Sketch(d => d.Rect(0, 5, 10, 10), b.FaceRef(r, PartBuilder.FacesOf(r, "side", "S1.L2")[0]));
        b.Extrude(side, 5);
        // El lado L2 está en x = 60; el bloque crece a 80.
        var sk = b[s].Sketch!;
        sk.Entities.Clear();
        new SketchDraw(sk).Rect(0, 0, 80, 40);
        var bb = Kernel.Occt.Bounds(b.Ok().Body!.Shape);
        Assert.Equal(85, bb.Max.X, 6);
    }

    // 10
    [OcctFact]
    public void Shell_keeps_its_open_face_after_a_fillet_is_added_before()
    {
        var b = new PartBuilder();
        string s = b.Sketch(d => d.Rect(0, 0, 60, 40));
        string e = b.Extrude(s, 20);
        var r = b.Ok();
        string sh = b.Add(FeatureKinds.Shell, ("thickness", "2"));
        b.Refs(sh, "faces", b.FaceRef(r, PartBuilder.FacesOf(r, "cap-end")[0]));
        double plain = PartBuilder.Volume(b.Ok());
        string f = b.Add(FeatureKinds.Fillet, ("radius", "5"), ("tangentChain", "false"));
        b.Refs(f, "edges", [.. new[] { "S1.L1", "S1.L2", "S1.L3", "S1.L4" }.Select(l => Edge(b, r, l, "cap-start"))]);
        Assert.Null(b.Part.Move(f, b.Part.IndexOf(sh)));
        var r2 = b.Ok();
        Assert.Equal(FeatureStatus.Ok, r2.Of(sh)!.Status);
        Assert.True(PartBuilder.Volume(r2) < plain);
        // Sigue abierta por arriba: la tapa de arriba es ahora el canto de las paredes (60 × 40 menos el hueco de 56 × 36).
        int rim = Array.IndexOf(r2.Body!.Names, new TopoName(e, "cap-end")) + 1;
        Assert.Equal(60 * 40 - 56 * 36, Kernel.Occt.Face(r2.Body.Shape, rim).Area, 3);
    }

    // 11
    [OcctFact]
    public void Vertical_edge_fillet_survives_a_new_height()
    {
        var b = new PartBuilder();
        string s = b.Sketch(d => d.Rect(0, 0, 60, 40));
        string e = b.Extrude(s, 20);
        var r = b.Ok();
        string f = b.Add(FeatureKinds.Fillet, ("radius", "4"));
        b.Refs(f, "edges", b.EdgeRef(r, PartBuilder.EdgeBetween(r, PartBuilder.FacesOf(r, "side", "S1.L1")[0], PartBuilder.FacesOf(r, "side", "S1.L2")[0])));
        b.Set(e, "distance", "33");
        var r2 = b.Ok();
        Assert.Equal(60 * 40 * 33 - RemovedByFillet(4, 33), PartBuilder.Volume(r2), 2);
    }

    // 12
    [OcctFact]
    public void Chamfer_on_a_pocket_edge_follows_the_moved_pocket()
    {
        var b = new PartBuilder();
        string s = b.Sketch(d => d.Rect(0, 0, 60, 40));
        b.Extrude(s, 20);
        var r0 = b.Ok();
        string ps = b.Sketch(d => d.Rect(10, 10, 15, 15), b.FaceRef(r0, PartBuilder.FacesOf(r0, "cap-end")[0]));
        string pocket = b.Extrude(ps, 5, ("op", "cut"), ("reverse", "true"));
        var r = b.Ok();
        int floor = Enumerable.Range(1, r.Body!.Names.Length).Single(i => r.Body.Names[i - 1] == new TopoName(pocket, "cap-end"));
        int wall = PartBuilder.FacesOf(r, "side", "S2.L1")[0];
        string c = b.Add(FeatureKinds.Chamfer, ("distance", "1"), ("tangentChain", "false"));
        b.Refs(c, "edges", b.EdgeRef(r, PartBuilder.EdgeBetween(r, floor, wall)));
        var sk = b[ps].Sketch!;
        sk.Entities.Clear();
        new SketchDraw(sk).Rect(30, 15, 15, 15);
        var r2 = b.Ok();
        Assert.Equal(FeatureStatus.Ok, r2.Of(c)!.Status);
        int chamfer = PartBuilder.FacesOf(r2, "chamfer")[0];
        Assert.Equal(37.5, Kernel.Occt.Face(r2.Body!.Shape, chamfer).Centroid.X, 6);
    }

    // 13
    [OcctFact]
    public void A_slot_that_splits_the_edge_rounds_both_halves()
    {
        var (b, _, _, f) = Block();
        string slot = b.Sketch(d => d.Rect(25, -5, 10, 50));
        string cut = b.Extrude(slot, 20, ("op", "cut"));
        Assert.Null(b.Part.Move(slot, b.Part.IndexOf(f)));
        Assert.Null(b.Part.Move(cut, b.Part.IndexOf(f)));
        var r = b.Ok();
        Assert.Equal(FeatureStatus.Ok, r.Of(f)!.Status);
        Assert.Equal(2, Enumerable.Range(1, r.Body!.Names.Length).Count(i => r.Body.Names[i - 1].Feature == f && r.Body.Names[i - 1].Role == "fillet"));
        Assert.Equal(48000 - 10 * 40 * 20 - RemovedByFillet(3, 50), PartBuilder.Volume(r), 2);
    }

    // 14
    [OcctFact]
    public void Reordering_a_hole_before_the_fillet_keeps_both()
    {
        var (b, _, _, f) = Block();
        string h = Hole(b, 30, 20);
        string hs = b.Part.Features[b.Part.IndexOf(h) - 1].Id;
        double after = PartBuilder.Volume(b.Ok());
        // El agujero no puede ir delante de su boceto: se mueve primero el boceto.
        Assert.NotNull(b.Part.Move(h, 0));
        Assert.Null(b.Part.Move(hs, b.Part.IndexOf(f)));
        Assert.Null(b.Part.Move(h, b.Part.IndexOf(f)));
        Assert.True(b.Part.IndexOf(h) < b.Part.IndexOf(f));
        var r = b.Ok();
        Assert.Equal(FeatureStatus.Ok, r.Of(f)!.Status);
        Assert.Equal(after, PartBuilder.Volume(r), 3);
    }

    // 15
    [OcctFact]
    public void Suppressing_an_earlier_hole_and_back_leaves_the_fillet_alone()
    {
        var (b, _, _, f) = Block();
        string h = Hole(b, 30, 20);
        Assert.Null(b.Part.Move(b.Part.Features[^2].Id, 2));
        Assert.Null(b.Part.Move(h, 3));
        var with = b.Ok();
        b[h] = b[h] with { Suppressed = true };
        var without = b.Ok();
        Assert.Equal(FeatureStatus.Suppressed, without.Of(h)!.Status);
        Assert.Equal(FilletAt(with, f), FilletAt(without, f));
        b[h] = b[h] with { Suppressed = false };
        var back = b.Ok();
        Assert.Equal(0, back.Rebuilt);
        Assert.Equal(PartBuilder.Volume(with), PartBuilder.Volume(back), 9);
    }

    // 16
    [OcctFact]
    public void Rollback_before_the_fillet_and_back_gives_the_same_names()
    {
        var (b, _, _, f) = Block();
        var all = b.Ok();
        b.Part.Rollback = b.Part.IndexOf(f);
        var rolled = b.Ok();
        Assert.Equal(FeatureStatus.RolledBack, rolled.Of(f)!.Status);
        Assert.Equal(48000, PartBuilder.Volume(rolled), 3);
        b.Part.Rollback = null;
        var back = b.Ok();
        Assert.Equal(0, back.Rebuilt);
        Assert.Equal(all.Body!.Names, back.Body!.Names);
    }

    // 17
    [OcctFact]
    public void Fillet_on_a_cylinder_rim_survives_a_new_radius()
    {
        var b = new PartBuilder();
        string s = b.Sketch(d => d.Circle(0, 0, 10));
        b.Extrude(s, 20);
        var r = b.Ok();
        string f = b.Add(FeatureKinds.Fillet, ("radius", "2"));
        b.Refs(f, "edges", Edge(b, r, "S1.C1"));
        int circle = b[s].Sketch!.Entities.FindIndex(x => x.Kind == SketchEntityKind.Circle);
        b[s].Sketch!.Entities[circle] = b[s].Sketch!.Entities[circle] with { Radius = 15 };
        var r2 = b.Ok();
        Assert.Equal(FeatureStatus.Ok, r2.Of(f)!.Status);
        // Pappus: el anillo que quita el redondeo, con su centroide entre 13 y 15 mm del eje.
        double removed = Math.PI * 225 * 20 - PartBuilder.Volume(r2);
        Assert.InRange(removed, 2 * Math.PI * 13 * RemovedByFillet(2, 1), 2 * Math.PI * 15 * RemovedByFillet(2, 1));
    }

    // 18
    [OcctFact]
    public void Fillet_on_the_mirrored_copy_follows_the_seed()
    {
        var b = new PartBuilder();
        string s = b.Sketch(d => d.Rect(5, 0, 20, 10));
        string e = b.Extrude(s, 10);
        string m = b.Add(FeatureKinds.Mirror, ("body", "true"));
        b.Refs(m, "plane", TopoRef.Origin("yz"));
        var r = b.Ok();
        int top = PartBuilder.FacesOf(r, "copy").Single(i => r.Body!.Names[i - 1].Entity!.Contains(":cap-end:", StringComparison.Ordinal));
        int side = PartBuilder.FacesOf(r, "copy").Single(i => r.Body!.Names[i - 1].Entity!.Contains(":S1.L2", StringComparison.Ordinal));
        string f = b.Add(FeatureKinds.Fillet, ("radius", "2"), ("tangentChain", "false"));
        b.Refs(f, "edges", b.EdgeRef(r, PartBuilder.EdgeBetween(r, top, side)));
        Assert.InRange(FilletAt(b.Ok(), f).X, -25, -23);
        b.Set(e, "distance", "14");
        var r2 = b.Ok();
        Assert.Equal(FeatureStatus.Ok, r2.Of(f)!.Status);
        Assert.True(FilletAt(r2, f).Z > 12);
    }

    // 19
    [OcctFact]
    public void A_redrawn_line_is_found_by_its_shape_and_turns_amber()
    {
        var (b, s, _, f) = Block();
        // Se borra y se vuelve a dibujar la base: mismo sitio, id nuevo: el historial no la encuentra; la firma sí.
        var sk = b[s].Sketch!;
        sk.Remove(["L1"]);
        var draw = new SketchDraw(sk);
        draw.Line(100, 100, 110, 100, construction: true);
        string redrawn = draw.Line(0, 0, 60, 0);
        Assert.NotEqual("L1", redrawn);
        var r = b.Regenerate();
        Assert.Equal(FeatureStatus.Warning, r.Of(f)!.Status);
        Assert.Contains("parecido", r.Of(f)!.Message, StringComparison.Ordinal);
        Assert.Equal(30, FilletAt(r, f).X, 6);
        // Ámbar también bloquea la fabricación hasta que el alumno lo compruebe.
        Assert.True(r.Blocks);
    }

    // 20
    [OcctFact]
    public void Revolved_edge_fillet_survives_a_new_angle()
    {
        var b = new PartBuilder();
        string s = b.Sketch(d => { d.Rect(10, 0, 10, 20); d.Line(0, 0, 0, 20, construction: true); });
        string rev = b.Add(FeatureKinds.Revolve, ("sketch", s), ("angle", "180"));
        b.Refs(rev, "axis", TopoRef.SketchEntity(s, "L5"));
        var r = b.Ok();
        int top = PartBuilder.FacesOf(r, "side", "S1.L3")[0];
        int outer = PartBuilder.FacesOf(r, "side", "S1.L2")[0];
        string f = b.Add(FeatureKinds.Fillet, ("radius", "2"), ("tangentChain", "false"));
        b.Refs(f, "edges", b.EdgeRef(r, PartBuilder.EdgeBetween(r, top, outer)));
        double ring = Math.PI * (400 - 100) * 20;
        double removed180 = ring / 2 - PartBuilder.Volume(b.Ok());
        b.Set(rev, "angle", "90");
        var r2 = b.Ok();
        Assert.Equal(FeatureStatus.Ok, r2.Of(f)!.Status);
        // Lo que quita el redondeo es proporcional al ángulo barrido.
        Assert.Equal(removed180 / 2, ring / 4 - PartBuilder.Volume(r2), 3);
    }

}
