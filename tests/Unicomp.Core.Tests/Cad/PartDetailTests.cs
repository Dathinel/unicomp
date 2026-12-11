// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Cad;
using Unicomp.Core.Cad.Kernel;

namespace Unicomp.Core.Tests.Cad;

/// <summary>C2.5: redondeo, chaflán, vaciado, salida y agujero con asistente (diseno-cad.md §4.1), y la caja del «Terminado cuando».</summary>
public sealed class PartDetailTests
{
    private static (PartBuilder B, PartResult R) Box(double w = 60, double h = 40, double t = 20)
    {
        var b = new PartBuilder();
        string s = b.Sketch(d => d.Rect(0, 0, w, h));
        b.Extrude(s, t);
        return (b, b.Ok());
    }

    private static TopoRef TopEdge(PartBuilder b, PartResult r, string line)
    {
        int top = PartBuilder.FacesOf(r, "cap-end")[0];
        int side = PartBuilder.FacesOf(r, "side", line)[0];
        return b.EdgeRef(r, PartBuilder.EdgeBetween(r, top, side));
    }

    [OcctFact]
    public void Fillet_by_face_with_tangent_chain_and_variable_radius()
    {
        var (b, r) = Box();
        string f = b.Add(FeatureKinds.Fillet, ("radius", "3"));
        b.Refs(f, "faces", b.FaceRef(r, PartBuilder.FacesOf(r, "cap-end")[0]));
        var r2 = b.Ok();
        Assert.Equal(4, PartBuilder.FacesOf(r2, "fillet").Length);
        Assert.True(Kernel.Occt.IsValid(r2.Body!.Shape));
        // Lo que quita un redondeo de 3 en las 4 aristas de arriba: (1 − π/4)·r² por el perímetro, menos el solape de las esquinas.
        Assert.InRange(48000 - PartBuilder.Volume(r2), (1 - Math.PI / 4) * 9 * (200 - 8 * 3), (1 - Math.PI / 4) * 9 * 200);

        var v = new PartBuilder();
        string s = v.Sketch(d => d.Rect(0, 0, 60, 40));
        v.Extrude(s, 20);
        var rv = v.Ok();
        string fv = v.Add(FeatureKinds.Fillet, ("radius", "2"), ("radius2", "6"));
        v.Refs(fv, "edges", TopEdge(v, rv, "S1.L1"));
        double variable = 48000 - PartBuilder.Volume(v.Ok());
        // Radio de 2 a 6 lineal: el área quitada (1 − π/4)·r² integrada a lo largo de 60 mm.
        double expected = (1 - Math.PI / 4) * 60 * (2 * 2 + 2 * 6 + 6 * 6) / 3;
        Assert.InRange(variable, expected * 0.97, expected * 1.03);
    }

    [OcctFact]
    public void Fillet_that_does_not_fit_says_the_maximum_radius()
    {
        var (b, r) = Box(60, 40, 4);
        string f = b.Add(FeatureKinds.Fillet, ("radius", "6"));
        b.Refs(f, "edges", TopEdge(b, r, "S1.L1"));
        var bad = b.Regenerate().Of(f)!;
        Assert.Equal(FeatureStatus.Error, bad.Status);
        Assert.Contains("el radio máximo es", bad.Message, StringComparison.Ordinal);
    }

    [OcctTheory]
    [InlineData("distance", "2", "", 2 * 2 / 2.0)]
    [InlineData("twoDistances", "2", "3", 2 * 3 / 2.0)]
    [InlineData("distanceAngle", "2", "45", 2 * 2 / 2.0)]
    public void Chamfer_modes(string mode, string d1, string second, double area)
    {
        var (b, r) = Box();
        string c = b.Add(FeatureKinds.Chamfer, ("mode", mode), ("distance", d1), ("tangentChain", "false"));
        if (mode == "twoDistances") b.Set(c, "distance2", second);
        if (mode == "distanceAngle") b.Set(c, "angle", second);
        b.Refs(c, "edges", TopEdge(b, r, "S1.L1"));
        var r2 = b.Ok();
        Assert.Equal(48000 - area * 60, PartBuilder.Volume(r2), 2);
        Assert.Single(PartBuilder.FacesOf(r2, "chamfer"));
    }

    [OcctFact]
    public void Shell_inward_outward_and_one_thicker_face()
    {
        var (b, r) = Box(60, 40, 20);
        string sh = b.Add(FeatureKinds.Shell, ("thickness", "2"));
        b.Refs(sh, "faces", b.FaceRef(r, PartBuilder.FacesOf(r, "cap-end")[0]));
        var r2 = b.Ok();
        Assert.Equal(48000 - 56 * 36 * 18, PartBuilder.Volume(r2), 1);
        Assert.Equal(5, PartBuilder.FacesOf(r2, "shell-inner").Length);

        b.Set(sh, "outward", "true");
        double outer = 64 * 44 * 22 - 48000;
        Assert.InRange(PartBuilder.Volume(b.Ok()), outer * 0.97, outer);

        b.Set(sh, "outward", "false");
        b.Refs(sh, "faceThickness", b.FaceRef(r, PartBuilder.FacesOf(r, "cap-start")[0]));
        b.Set(sh, "faceThickness", "5");
        Assert.Equal(48000 - 56 * 36 * 15, PartBuilder.Volume(b.Ok()), 1);
    }

    [OcctFact]
    public void Draft_on_side_faces_from_the_bottom()
    {
        var (b, r) = Box(20, 20, 10);
        string d = b.Add(FeatureKinds.Draft, ("angle", "5"));
        b.Refs(d, "faces", [.. PartBuilder.FacesOf(r, "side").Select(i => b.FaceRef(r, i))]);
        b.Refs(d, "neutral", b.FaceRef(r, PartBuilder.FacesOf(r, "cap-start")[0]));
        b.Set(d, "reverse", "true");
        double top = 20 - 2 * 10 * Math.Tan(5 * Math.PI / 180);
        Assert.Equal(10 / 3.0 * (400 + top * top + 20 * top), PartBuilder.Volume(b.Ok()), 1);
    }

    [OcctFact]
    public void Hole_table_has_every_row_with_its_source()
    {
        var table = HoleTable.Default;
        Assert.Equal(["M2", "M2.5", "M3", "M4", "M5", "M6", "M8", "M10", "M12"], table.Rows.Select(r => r.Size));
        var m3 = table.Find("M3")!;
        Assert.Equal((3.2, 3.4, 3.6), (m3.ClearanceFine, m3.ClearanceMedium, m3.ClearanceCoarse));
        Assert.Equal(m3.D - m3.Pitch, m3.TapDrill, 9);
        Assert.All(table.Rows, r => Assert.Contains("ISO 273", r.Source, StringComparison.Ordinal));
        Assert.Throws<System.Text.Json.JsonException>(() => HoleTable.Parse("""{"rows":[{"size":"M3","d":3,"pitch":0.5,"clearanceFine":3.2,"clearanceMedium":3.4,"clearanceCoarse":3.6,"tapDrill":2.5}]}"""));
    }

    [OcctTheory]
    [InlineData("clearance", 3.4)]
    [InlineData("tapped", 2.5)]
    [InlineData("selfTapping", 2.4)]
    public void Through_holes_remove_their_cylinder(string type, double diameter)
    {
        var (b, r) = Box(60, 40, 10);
        string s = b.Sketch(d => { d.Point(10, 10); d.Point(50, 30); }, b.FaceRef(r, PartBuilder.FacesOf(r, "cap-end")[0]));
        string h = b.Add(FeatureKinds.Hole, ("sketch", s), ("size", "M3"), ("type", type));
        var r2 = b.Ok();
        Assert.Equal(24000 - 2 * Math.PI * diameter * diameter / 4 * 10, PartBuilder.Volume(r2), 2);
        Assert.Equal(2, PartBuilder.FacesOf(r2, "hole").Count(i => r2.Body!.Names[i - 1].Entity!.EndsWith("/wall", StringComparison.Ordinal)));
        if (type == "tapped") Assert.Contains(r2.Of(h)!.Notes, n => n.Contains("Rosca M3×0,5 cosmética", StringComparison.Ordinal));
    }

    [OcctFact]
    public void Counterbore_countersink_blind_insert_and_nut_trap()
    {
        var m3 = HoleTable.Default.Find("M3")!;
        double V(string type, params (string, string)[] extra)
        {
            var (b, r) = Box(60, 40, 10);
            string s = b.Sketch(d => d.Point(30, 20), b.FaceRef(r, PartBuilder.FacesOf(r, "cap-end")[0]));
            b.Add(FeatureKinds.Hole, [("sketch", s), ("size", "M3"), ("type", type), .. extra]);
            return 24000 - PartBuilder.Volume(b.Ok());
        }

        double hole = Math.PI * 3.4 * 3.4 / 4;
        Assert.Equal(Math.PI * m3.Counterbore * m3.Counterbore / 4 * m3.CounterboreDepth + hole * (10 - m3.CounterboreDepth), V("counterbore"), 2);
        double rk = m3.Countersink / 2, r0 = 1.7, hk = rk - r0;
        double cone = Math.PI * hk / 3 * (rk * rk + rk * r0 + r0 * r0);
        Assert.Equal(cone + hole * (10 - hk), V("countersink"), 2);
        double tip = Math.PI * r0 * r0 * (r0 / Math.Tan(59 * Math.PI / 180)) / 3;
        Assert.Equal(hole * 6 + tip, V("clearance", ("end", "blind"), ("depth", "6")), 2);
        double ri = m3.Insert / 2;
        Assert.Equal(Math.PI * ri * ri * (m3.InsertDepth + 1) + Math.PI * ri * ri * (ri / Math.Tan(59 * Math.PI / 180)) / 3, V("heatInsert"), 2);
        double s = m3.NutWidth + HoleTable.NutClearance, nutDepth = m3.NutHeight + 0.2;
        double hexArea = Math.Sqrt(3) / 2 * s * s;
        Assert.Equal(hexArea * nutDepth + hole * (10 - nutDepth), V("nutTrap"), 2);
    }

    /// <summary>El «Terminado cuando» de C2.5: caja vaciada con la tapa redondeada y 4 agujeros M3 avellanados.</summary>
    [OcctFact]
    public void Box_with_rounded_lid_and_four_countersunk_M3()
    {
        var b = new PartBuilder();
        string s = b.Sketch(d => d.Rect(0, 0, 80, 60));
        b.Extrude(s, 30);
        var r = b.Ok();
        string round = b.Add(FeatureKinds.Fillet, ("radius", "4"));
        b.Refs(round, "faces", b.FaceRef(r, PartBuilder.FacesOf(r, "cap-end")[0]));
        string shell = b.Add(FeatureKinds.Shell, ("thickness", "2"));
        b.Refs(shell, "faces", b.FaceRef(r, PartBuilder.FacesOf(r, "cap-start")[0]));
        string holes = b.Sketch(d => { d.Point(8, 8); d.Point(72, 8); d.Point(72, 52); d.Point(8, 52); }, new TopoRef { Feature = "F2", Role = "cap-end" });
        string h = b.Add(FeatureKinds.Hole, ("sketch", holes), ("size", "M3"), ("type", "countersink"), ("end", "blind"), ("depth", "2"));
        var done = b.Ok();
        Assert.True(Kernel.Occt.IsValid(done.Body!.Shape));
        var holeFaces = PartBuilder.FacesOf(done, "hole");
        Assert.Equal(4, holeFaces.Count(i => done.Body!.Names[i - 1].Entity!.EndsWith("/csk", StringComparison.Ordinal)));
        Assert.Equal(4, holeFaces.Select(i => done.Body!.Names[i - 1].Entity!.Split('/')[0]).Distinct().Count());
        Assert.Contains(done.Of(h)!.Notes, n => n.Contains("Avellanado 90° para M3", StringComparison.Ordinal));
        Assert.Equal(4, PartBuilder.FacesOf(done, "fillet").Length);
        // Con la barra de retroceso antes de los agujeros la caja pesa más: cada avellanado se lleva su cono de la tapa de 2 mm.
        var rolled = b.Part.Clone();
        rolled.Rollback = b.Part.IndexOf(h);
        double lid = PartBuilder.Volume(b.Regenerator.Regenerate(rolled, b.Context));
        // Volumen exacto de cada uno por la tapa de 2 mm: holgura media de ISO 273 (3,4) y cono de 90° hasta dk = 6,72 de ISO 10642,
        // es decir, un tronco de cono de alto 3,36 − 1,7 = 1,66 y el resto de la tapa en cilindro de 3,4.
        const double R = 6.72 / 2, Rh = 3.4 / 2, Lid = 2, Cone = R - Rh;
        double each = Math.PI * Cone / 3 * (R * R + R * Rh + Rh * Rh) + Math.PI * Rh * Rh * (Lid - Cone);
        Assert.Equal(4 * each, lid - PartBuilder.Volume(done), 3);
    }
}
