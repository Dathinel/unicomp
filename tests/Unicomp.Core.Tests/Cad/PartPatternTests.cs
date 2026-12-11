// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Cad;
using Unicomp.Core.Cad.Kernel;

namespace Unicomp.Core.Tests.Cad;

/// <summary>C2.6: patrones lineal y circular (de operaciones y del cuerpo), simetría y nervios (diseno-cad.md §4.1).</summary>
public sealed class PartPatternTests
{
    private static (PartBuilder B, string Hole) PlateWithHole()
    {
        var b = new PartBuilder();
        string s = b.Sketch(d => d.Rect(0, 0, 100, 60));
        b.Extrude(s, 5);
        string h = b.Sketch(d => d.Circle(10, 10, 3));
        string cut = b.Extrude(h, 5, ("op", "cut"));
        return (b, cut);
    }

    private static double Hole => Math.PI * 9 * 5;

    [OcctFact]
    public void Linear_pattern_in_one_and_two_directions_with_skipped_instances()
    {
        var (b, cut) = PlateWithHole();
        string p = b.Add(FeatureKinds.LinearPattern, ("features", cut), ("count", "4"), ("spacing", "20"));
        b.Refs(p, "direction", TopoRef.Origin("x"));
        var r = b.Ok();
        Assert.Equal(30000 - 4 * Hole, PartBuilder.Volume(r), 2);
        Assert.Equal(3, r.Body!.Names.Where(n => n.Feature == p && n.Role == "copy").Select(n => n.Instance).Distinct().Count());

        b.Refs(p, "direction2", TopoRef.Origin("y"));
        b.Set(p, "count2", "3");
        b.Set(p, "spacing2", "20");
        Assert.Equal(30000 - 12 * Hole, PartBuilder.Volume(b.Ok()), 2);
        b.Set(p, "skip", "5,6");
        Assert.Equal(30000 - 10 * Hole, PartBuilder.Volume(b.Ok()), 2);
    }

    [OcctFact]
    public void Pattern_count_driven_by_a_variable()
    {
        var (b, cut) = PlateWithHole();
        b.Part.Variables.Add(new CadVariable("n", "3", ""));
        string p = b.Add(FeatureKinds.LinearPattern, ("features", cut), ("count", "n"), ("spacing", "100/(n+1)"));
        b.Refs(p, "direction", TopoRef.Origin("x"));
        Assert.Equal(30000 - 3 * Hole, PartBuilder.Volume(b.Ok()), 2);
        b.Part.Variables[0] = new CadVariable("n", "4", "");
        Assert.Equal(30000 - 4 * Hole, PartBuilder.Volume(b.Ok()), 2);
    }

    [OcctFact]
    public void Circular_pattern_full_and_partial()
    {
        var b = new PartBuilder();
        string disc = b.Sketch(d => d.Circle(0, 0, 40));
        b.Extrude(disc, 5);
        string h = b.Sketch(d => d.Circle(30, 0, 3));
        string cut = b.Extrude(h, 5, ("op", "cut"));
        string p = b.Add(FeatureKinds.CircularPattern, ("features", cut), ("count", "6"));
        b.Refs(p, "axis", TopoRef.Origin("z"));
        double plate = Math.PI * 1600 * 5;
        Assert.Equal(plate - 6 * Hole, PartBuilder.Volume(b.Ok()), 1);
        b.Set(p, "angle", "90");
        b.Set(p, "count", "3");
        var r = b.Ok();
        Assert.Equal(plate - 3 * Hole, PartBuilder.Volume(r), 1);
        // La tercera copia queda a 90°: en (0, 30).
        var copy = PartBuilder.FacesOf(r, "copy").First(i => r.Body!.Names[i - 1].Instance == 2 && r.Body.Names[i - 1].Entity!.Contains("S2.C1", StringComparison.Ordinal));
        var axis = Kernel.Occt.Face(r.Body!.Shape, copy).AxisPoint;
        Assert.Equal(0, axis.X, 6);
        Assert.Equal(30, axis.Y, 6);
    }

    [OcctFact]
    public void Mirror_of_features_and_of_the_body()
    {
        var b = new PartBuilder();
        string s = b.Sketch(d => d.Rect(0, 0, 20, 20));
        b.Extrude(s, 10);
        string boss = b.Sketch(d => d.Rect(5, 5, 5, 5));
        string e = b.Extrude(boss, 15);
        string m = b.Add(FeatureKinds.Mirror, ("features", e));
        string mid = b.Add(FeatureKinds.Plane, ("mode", "offset"), ("distance", "10"));
        Assert.Null(b.Part.Move(mid, b.Part.IndexOf(m)));
        b.Refs(m, "plane", TopoRef.OfFeature(mid, "plane"));
        b.Refs(mid, "plane", TopoRef.Origin("yz"));
        // Cada saliente de 5 × 5 asoma 5 mm sobre la base: el original y su copia en x 10..15.
        Assert.Equal(4000 + 2 * 125, PartBuilder.Volume(b.Ok()), 2);

        var whole = new PartBuilder();
        string w = whole.Sketch(d => d.Rect(0, 0, 20, 10));
        whole.Extrude(w, 5);
        string mb = whole.Add(FeatureKinds.Mirror, ("body", "true"));
        whole.Refs(mb, "plane", TopoRef.Origin("yz"));
        var r = whole.Ok();
        Assert.Equal(2000, PartBuilder.Volume(r), 3);
        Assert.Equal(-20, Kernel.Occt.Bounds(r.Body!.Shape).Min.X, 6);
    }

    [OcctFact]
    public void Patterning_a_fillet_is_refused_with_the_reason()
    {
        var b = new PartBuilder();
        string s = b.Sketch(d => d.Rect(0, 0, 20, 20));
        b.Extrude(s, 10);
        var r = b.Ok();
        string f = b.Add(FeatureKinds.Fillet, ("radius", "1"));
        b.Refs(f, "faces", b.FaceRef(r, PartBuilder.FacesOf(r, "cap-end")[0]));
        string p = b.Add(FeatureKinds.LinearPattern, ("features", f), ("count", "2"), ("spacing", "5"));
        b.Refs(p, "direction", TopoRef.Origin("x"));
        var bad = b.Regenerate().Of(p)!;
        Assert.Equal(FeatureStatus.Error, bad.Status);
        Assert.Contains("solo extrusiones", bad.Message, StringComparison.Ordinal);
    }

    /// <summary>Escuadra en L de 40 × 40 × 20 con pared de 5 y un nervio diagonal de 3 en el plano medio.</summary>
    private static (PartBuilder B, string Rib) Bracket()
    {
        var b = new PartBuilder();
        string l = b.Sketch(d => d.Polygon((0, 0), (40, 0), (40, 5), (5, 5), (5, 40), (0, 40)), TopoRef.Origin("xz"));
        b.Extrude(l, 20, ("reverse", "true"));
        string mid = b.Add(FeatureKinds.Plane, ("mode", "offset"), ("distance", "-10"));
        b.Refs(mid, "plane", TopoRef.Origin("xz"));
        string line = b.Sketch(d => d.Line(5, 30, 30, 5), TopoRef.OfFeature(mid, "plane"));
        string rib = b.Add(FeatureKinds.Rib, ("sketch", line), ("thickness", "3"));
        return (b, rib);
    }

    [OcctFact]
    public void Rib_fills_the_corner_of_a_bracket()
    {
        var (b, rib) = Bracket();
        double bracket = (40 * 5 + 35 * 5) * 20.0;
        double PartVolume(PartResult r) => PartBuilder.Volume(r);
        // La línea va de (5, 30) a (30, 5): la esquina queda a su derecha, así que el material se busca girando el lado.
        b.Set(rib, "flip", "true");
        var r1 = b.Regenerate();
        Assert.Equal(FeatureStatus.Ok, r1.Of(rib)!.Status);
        // El triángulo entre la línea y las paredes: catetos de 25 (de 5 a 30), espesor 3.
        Assert.Equal(bracket + 25 * 25 / 2.0 * 3, PartVolume(r1), 1);
        Assert.Equal(1, Kernel.Occt.Count(r1.Body!.Shape, SubshapeKind.Solid));
    }

    [OcctFact]
    public void Rib_on_the_open_side_says_it_does_not_close()
    {
        var (b, rib) = Bracket();
        var bad = b.Regenerate().Of(rib)!;
        Assert.Equal(FeatureStatus.Error, bad.Status);
        Assert.Contains("nervio", bad.Message, StringComparison.Ordinal);
    }

    [OcctFact]
    public void Rib_normal_to_the_sketch_grows_down_to_the_plate()
    {
        var b = new PartBuilder();
        string plate = b.Sketch(d => d.Rect(0, 0, 60, 40));
        b.Extrude(plate, 5);
        string up = b.Add(FeatureKinds.Plane, ("mode", "offset"), ("distance", "20"));
        b.Refs(up, "plane", TopoRef.Origin("xy"));
        string line = b.Sketch(d => d.Line(10, 20, 50, 20), TopoRef.OfFeature(up, "plane"));
        b.Add(FeatureKinds.Rib, ("sketch", line), ("thickness", "4"), ("direction", "normal"), ("flip", "true"));
        Assert.Equal(60 * 40 * 5 + 40 * 4 * 15, PartBuilder.Volume(b.Ok()), 2);
    }
}
