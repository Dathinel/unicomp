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
/// Ronda C3 (diseno-cad.md §10): barrido (por trayectoria y helicoidal), recubrimiento, ángulo de salida a los dos lados, rosca
/// modelada y cosmética, y varios cuerpos (combinar, partir, mover y copiar), cada una contra su volumen analítico; el muelle,
/// la tobera y la caja partida en dos mitades del «Terminado cuando».
/// </summary>
public sealed class PartAdvancedTests
{
    internal static string Plane(PartBuilder b, double z)
    {
        string p = b.Add(FeatureKinds.Plane, ("mode", "offset"), ("distance", z.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        b.Refs(p, "plane", TopoRef.Origin("xy"));
        return p;
    }

    internal static int Solids(PartResult r) => Kernel.Occt.Count(r.Body!.Shape, SubshapeKind.Solid);

    /// <summary>Volumen de cada sólido del cuerpo, de menor a mayor.</summary>
    internal static double[] SolidVolumes(PartResult r)
    {
        var k = Kernel.Occt;
        return [.. Enumerable.Range(1, Solids(r)).Select(i =>
        {
            using var s = k.Subshape(r.Body!.Shape, SubshapeKind.Solid, i);
            return k.MassProperties(s).Volume;
        }).Order()];
    }

    // --- Barrido ---

    [OcctFact]
    public void Spring_by_helical_sweep_regenerates_with_pappus_volume()
    {
        // Alambre de Ø2 a 10 mm del eje Z, paso 4, 5 vueltas: V = π r² · 2π R · n.
        var b = new PartBuilder();
        string s = b.Sketch(d => d.Circle(10, 0, 1), TopoRef.Origin("xz"));
        string sw = b.Add(FeatureKinds.Sweep, ("sketch", s), ("mode", "helix"), ("pitch", "4"), ("turns", "5"));
        b.Refs(sw, "axis", TopoRef.Origin("z"));
        var r = b.Ok();
        double expected = Math.PI * 2 * Math.PI * 10 * 5;
        Assert.Equal(expected, PartBuilder.Volume(r), expected * 1e-4);
        Assert.True(Kernel.Occt.IsValid(r.Body!.Shape));
        Assert.Equal(5, PartBuilder.FacesOf(r, "side", "S1.C1").Length); // una cara por vuelta de la hélice
        Assert.Single(PartBuilder.FacesOf(r, "cap-start"));
        Assert.Single(PartBuilder.FacesOf(r, "cap-end"));
        Assert.InRange(Kernel.Occt.Bounds(r.Body.Shape).Max.Z, 20.9, 21.1);

        // A izquierdas y por alto: el mismo volumen; cónica: más alambre por vuelta, más volumen.
        b.Set(sw, "leftHand", "true");
        b.Set(sw, "helixEnd", "height");
        b.Set(sw, "height", "20");
        Assert.Equal(expected, PartBuilder.Volume(b.Ok()), expected * 1e-4);
        b.Set(sw, "taper", "5");
        Assert.True(PartBuilder.Volume(b.Ok()) > expected);
    }

    [OcctFact]
    public void Sweep_along_a_sketch_path_with_a_bend()
    {
        var b = new PartBuilder();
        string profile = b.Sketch(d => d.Circle(0, 0, 2));
        string path = b.Sketch(d => { d.Line(0, 0, 0, 30); d.Arc(10, 30, 10, 90, 180); d.Line(10, 40, 40, 40); }, TopoRef.Origin("xz"));
        b.Add(FeatureKinds.Sweep, ("sketch", profile), ("path", path));
        var r = b.Ok();
        Assert.Equal(Math.PI * 4 * (60 + Math.PI * 5), PartBuilder.Volume(r), 1);
        // El boceto de la trayectoria cuelga del barrido y no se puede poner detrás de él.
        Assert.Contains(path, b.Part.Features[^1].Dependencies());
    }

    [OcctFact]
    public void Scaled_sweep_is_a_frustum_and_a_sweep_cut_is_a_groove()
    {
        var b = new PartBuilder();
        string profile = b.Sketch(d => d.Rect(-10, -10, 20, 20));
        string path = b.Sketch(d => d.Line(0, 0, 0, 30), TopoRef.Origin("xz"));
        b.Add(FeatureKinds.Sweep, ("sketch", profile), ("path", path), ("endScale", "0.5"));
        Assert.Equal(30 / 3.0 * (400 + 100 + 200), PartBuilder.Volume(b.Ok()), 1);

        // Ranura de media caña: circunferencia de r 2 en la cara de arriba barrida a lo largo de X.
        var c = new PartBuilder();
        string box = c.Sketch(d => d.Rect(0, 0, 50, 20));
        c.Extrude(box, 20);
        string groove = c.Sketch(d => d.Circle(10, 20, 2), TopoRef.Origin("yz"));
        string line = c.Sketch(d => d.Line(0, 10, 50, 10));
        c.Add(FeatureKinds.Sweep, ("sketch", groove), ("path", line), ("op", "cut"));
        Assert.Equal(50 * 20 * 20 - Math.PI * 4 / 2 * 50, PartBuilder.Volume(c.Ok()), 1);
    }

    [OcctFact]
    public void Sweep_along_model_edges()
    {
        // La arista inferior delantera de una placa, como trayectoria: un cordón de r 1 a lo largo de 40 mm.
        var b = new PartBuilder();
        string plate = b.Sketch(d => d.Rect(0, 0, 40, 10));
        b.Extrude(plate, 5);
        var r = b.Ok();
        int bottom = PartBuilder.FacesOf(r, "cap-start")[0];
        int front = PartBuilder.FacesOf(r, "side", "S1.L1")[0];
        string bead = b.Sketch(d => d.Circle(0, 0, 1), TopoRef.Origin("yz"));
        string sw = b.Add(FeatureKinds.Sweep, ("sketch", bead), ("op", "newBody"));
        b.Refs(sw, "pathEdges", b.EdgeRef(r, PartBuilder.EdgeBetween(r, bottom, front)));
        var r2 = b.Ok();
        Assert.Equal(2, Solids(r2));
        Assert.Equal(40 * 10 * 5 + Math.PI * 40, PartBuilder.Volume(r2), 1);
    }

    // --- Recubrimiento ---

    [OcctFact]
    public void Loft_between_two_circles_is_a_cone_frustum()
    {
        var b = new PartBuilder();
        string a = b.Sketch(d => d.Circle(0, 0, 10));
        string top = b.Sketch(d => d.Circle(0, 0, 5), TopoRef.OfFeature(Plane(b, 30), "plane"));
        string loft = b.Add(FeatureKinds.Loft, ("sections", $"{a},{top}"), ("ruled", "true"));
        var r = b.Ok();
        Assert.Equal(Math.PI * 30 / 3 * (100 + 50 + 25), PartBuilder.Volume(r), 1);
        Assert.NotEmpty(PartBuilder.FacesOf(r, "side", "S1.C1"));
        Assert.Single(PartBuilder.FacesOf(r, "cap-end"));
        // Un punto al final: cono entero.
        b[loft] = b[loft].With("sections", a).WithRefs("endPoint", new TopoRef { Feature = top, Entity = b[top].Sketch!.Entities.First(e => e.Owner is not null).Id, Role = "sketch" });
        Assert.Equal(Math.PI * 100 * 30 / 3, PartBuilder.Volume(b.Ok()), 1);
    }

    [OcctFact]
    public void Nozzle_by_loft_regenerates_hollow_with_the_frustum_volumes()
    {
        // Tobera de pared 2: Ø40 en la boca, Ø16 en la garganta a 30 mm y Ø28 en la salida a 50 mm.
        var b = new PartBuilder();
        string inlet = b.Sketch(d => { d.Circle(0, 0, 20); d.Circle(0, 0, 18); });
        string throat = b.Sketch(d => { d.Circle(0, 0, 8); d.Circle(0, 0, 6); }, TopoRef.OfFeature(Plane(b, 30), "plane"));
        string outlet = b.Sketch(d => { d.Circle(0, 0, 14); d.Circle(0, 0, 12); }, TopoRef.OfFeature(Plane(b, 50), "plane"));
        string loft = b.Add(FeatureKinds.Loft, ("sections", $"{inlet},{throat},{outlet}"), ("ruled", "true"));
        static double Frustum(double h, double r1, double r2) => Math.PI * h / 3 * (r1 * r1 + r1 * r2 + r2 * r2);
        double expected = Frustum(30, 20, 8) + Frustum(20, 8, 14) - Frustum(30, 18, 6) - Frustum(20, 6, 12);
        Assert.Equal(expected, PartBuilder.Volume(b.Ok()), 1);
        // Suave: regenera, sigue hueca y abierta por los dos lados.
        b.Set(loft, "ruled", "false");
        var r = b.Ok();
        Assert.True(Kernel.Occt.IsValid(r.Body!.Shape));
        Assert.Equal(PointState.Outside, Kernel.Occt.Classify(r.Body.Shape, new Point3d(0, 0, 25)));
        Assert.InRange(PartBuilder.Volume(r), expected * 0.7, expected * 1.3);
    }

    [OcctFact]
    public void Loft_to_a_point_is_a_pyramid_and_bad_sections_say_why()
    {
        var b = new PartBuilder();
        string a = b.Sketch(d => d.Rect(-10, -10, 20, 20));
        string tip = b.Add(FeatureKinds.Point, ("mode", "coordinates"), ("z", "30"));
        string two = b.Sketch(d => { d.Rect(-10, -10, 5, 5); d.Rect(5, 5, 5, 5); }, TopoRef.OfFeature(Plane(b, 10), "plane"));
        string loft = b.Add(FeatureKinds.Loft, ("sections", a));
        b.Refs(loft, "endPoint", TopoRef.OfFeature(tip, "point"));
        Assert.Equal(400 * 30 / 3.0, PartBuilder.Volume(b.Ok()), 1);

        b.Set(loft, "sections", $"{a},{two}");
        var r = b.Regenerate();
        Assert.Contains("un solo contorno", r.Of(loft)!.Message, StringComparison.Ordinal);
    }

    // --- Ángulo de salida a los dos lados ---

    [OcctFact]
    public void Draft_on_both_sides_of_the_parting_plane()
    {
        // Cubo de 20 centrado en z = 0: dos troncos de pirámide de alto 10.
        var b = new PartBuilder();
        string s = b.Sketch(d => d.Rect(-10, -10, 20, 20));
        b.Extrude(s, 20, ("end", "midplane"));
        var r = b.Ok();
        string d = b.Add(FeatureKinds.Draft, ("angle", "5"), ("sides", "both"));
        b.Refs(d, "faces", [.. PartBuilder.FacesOf(r, "side").Select(i => b.FaceRef(r, i))]);
        b.Refs(d, "neutral", TopoRef.Origin("xy"));
        double top = 20 - 2 * 10 * Math.Tan(5 * Math.PI / 180);
        var r2 = b.Ok();
        Assert.Equal(2 * 10 / 3.0 * (400 + top * top + 20 * top), PartBuilder.Volume(r2), 1);
        Assert.Equal(1, Solids(r2));
        Assert.Equal(8, PartBuilder.FacesOf(r2, "side").Length);
    }

    [OcctFact]
    public void Drafted_faces_keep_their_names()
    {
        // Antes de la API 3 las caras inclinadas salían como «new»: un redondeo sobre ellas acababa en ámbar.
        var b = new PartBuilder();
        string s = b.Sketch(d => d.Rect(0, 0, 20, 20));
        b.Extrude(s, 10);
        var r = b.Ok();
        string d = b.Add(FeatureKinds.Draft, ("angle", "3"), ("reverse", "true"));
        b.Refs(d, "faces", [.. PartBuilder.FacesOf(r, "side").Select(i => b.FaceRef(r, i))]);
        b.Refs(d, "neutral", b.FaceRef(r, PartBuilder.FacesOf(r, "cap-start")[0]));
        var r2 = b.Ok();
        Assert.Equal(4, PartBuilder.FacesOf(r2, "side").Length);
        Assert.DoesNotContain(r2.Body!.Names, n => n.Role == "new");
    }

    // --- Rosca ---

    /// <summary>Lo que quita el surco por vuelta: ∫ 2π r · ancho(r) dr (Simpson, exacto para este polinomio).</summary>
    internal static double GroovePerTurn(double r0, double r1, Func<double, double> width)
    {
        double m = (r0 + r1) / 2;
        double f(double r) => 2 * Math.PI * r * width(r);
        return (r1 - r0) / 6 * (f(r0) + 4 * f(m) + f(r1));
    }

    [OcctFact]
    public void Modeled_external_thread_has_the_iso_volume()
    {
        // Eje de Ø10 × 20 con M10 × 1,5 en todo su largo: V = π r² L − (L/P) · surco por vuelta.
        var b = new PartBuilder();
        string s = b.Sketch(d => d.Circle(0, 0, 5));
        b.Extrude(s, 20);
        var r = b.Ok();
        string t = b.Add(FeatureKinds.Thread, ("mode", "modeled"));
        b.Refs(t, "face", b.FaceRef(r, PartBuilder.FacesOf(r, "side", "S1.C1")[0]));
        var r2 = b.Ok();
        double p = 1.5, rMin = 5 - 5 * Math.Sqrt(3) / 2 * p / 8, tan30 = Math.Tan(Math.PI / 6);
        double groove = GroovePerTurn(rMin, 5, x => p / 4 + 2 * (x - rMin) * tan30);
        double expected = Math.PI * 25 * 20 - 20 / p * groove;
        Assert.Equal(expected, PartBuilder.Volume(r2), expected * 1e-3);
        Assert.True(Kernel.Occt.IsValid(r2.Body!.Shape));
        Assert.Contains(r2.Of(t)!.Notes, n => n.Contains("M10×1,5 exterior modelada", StringComparison.Ordinal));
        Assert.NotEmpty(PartBuilder.FacesOf(r2, "thread", "flank-start"));

        // Cosmética: no toca el sólido y lo anota para el plano; la métrica que no casa con la cara se dice.
        b.Set(t, "mode", "cosmetic");
        var r3 = b.Ok();
        Assert.Equal(Math.PI * 25 * 20, PartBuilder.Volume(r3), 1e-6);
        Assert.Contains(r3.Of(t)!.Notes, n => n.Contains("cosmética", StringComparison.Ordinal));
        b.Set(t, "size", "M3");
        Assert.Contains("Ø10", b.Regenerate().Of(t)!.Message, StringComparison.Ordinal);
    }

    [OcctFact]
    public void Hole_wizard_cuts_a_modeled_internal_thread()
    {
        // Taco de 30 × 30 × 20 con M10 roscada pasante: broca Ø8,5 y surco interior entre Ø8,5 y Ø10.
        var b = new PartBuilder();
        string s = b.Sketch(d => d.Rect(0, 0, 30, 30));
        b.Extrude(s, 20);
        var r = b.Ok();
        string pts = b.Sketch(d => d.Point(15, 15), b.FaceRef(r, PartBuilder.FacesOf(r, "cap-end")[0]));
        string h = b.Add(FeatureKinds.Hole, ("sketch", pts), ("size", "M10"), ("type", "tapped"), ("thread", "modeled"));
        var r2 = b.Ok();
        double p = 1.5, rd = (10 - p) / 2, tan30 = Math.Tan(Math.PI / 6);
        double groove = GroovePerTurn(rd, 5, x => p / 8 + 2 * (5 - x) * tan30);
        double expected = 30 * 30 * 20 - Math.PI * rd * rd * 20 - 20 / p * groove;
        Assert.Equal(expected, PartBuilder.Volume(r2), expected * 1e-3);
        Assert.Contains(r2.Of(h)!.Notes, n => n.Contains("modelada", StringComparison.Ordinal));
        Assert.NotEmpty(PartBuilder.FacesOf(r2, "thread"));

        // La misma rosca con la operación Rosca sobre el agujero cosmético: el mismo volumen.
        b.Set(h, "thread", "cosmetic");
        var r3 = b.Ok();
        string t = b.Add(FeatureKinds.Thread, ("mode", "modeled"));
        b.Refs(t, "face", b.FaceRef(r3, PartBuilder.FacesOf(r3, "hole").First(i => r3.Body!.Names[i - 1].Entity!.EndsWith("/wall", StringComparison.Ordinal))));
        Assert.Equal(expected, PartBuilder.Volume(b.Ok()), expected * 1e-3);
    }

    // --- Varios cuerpos ---

    internal static PartBuilder TwoBodies()
    {
        var b = new PartBuilder();
        string a = b.Sketch(d => d.Rect(0, 0, 20, 20));
        b.Extrude(a, 10);
        string c = b.Sketch(d => d.Rect(10, 0, 20, 20));
        b.Extrude(c, 10, ("op", "newBody"));
        return b;
    }

    [OcctTheory]
    [InlineData("add", 6000, 1)]
    [InlineData("cut", 2000, 1)]
    [InlineData("intersect", 2000, 1)]
    public void Combine_bodies(string op, double volume, int solids)
    {
        var b = TwoBodies();
        var r = b.Ok();
        Assert.Equal(2, Solids(r));
        string cmb = b.Add(FeatureKinds.Combine, ("op", op));
        b.Refs(cmb, "target", TopoRef.OfBody(new TopoRef { Feature = "F2", Role = "cap-end" }));
        var r2 = b.Ok();
        Assert.Equal(volume, PartBuilder.Volume(r2), 3);
        Assert.Equal(solids, Solids(r2));
        b.Set(cmb, "keepTools", "true");
        Assert.Equal(2, Solids(b.Ok()));
    }

    [OcctFact]
    public void Box_split_in_two_halves_by_a_plane()
    {
        // Caja cerrada 80 × 60 × 30 de pared 2, partida a 20 de altura: base y tapa, con el canto de cada una nombrado por su lado.
        var b = new PartBuilder();
        string outer = b.Sketch(d => d.Rect(0, 0, 80, 60));
        b.Extrude(outer, 30);
        string inner = b.Sketch(d => d.Rect(2, 2, 76, 56), TopoRef.OfFeature(Plane(b, 2), "plane"));
        b.Extrude(inner, 26, ("op", "cut"));
        string cut = Plane(b, 20);
        string split = b.Add(FeatureKinds.Split);
        b.Refs(split, "plane", TopoRef.OfFeature(cut, "plane"));
        var r = b.Ok();
        double baseV = 80 * 60 * 20 - 76 * 56 * 18, lidV = 80 * 60 * 10 - 76 * 56 * 8;
        Assert.Equal(2, Solids(r));
        Assert.Equal([lidV, baseV], SolidVolumes(r), (x, y) => Math.Abs(x - y) < 1e-3);
        Assert.Single(PartBuilder.FacesOf(r, "split", "below"));
        Assert.Single(PartBuilder.FacesOf(r, "split", "above"));

        // Separar la tapa 15 mm, nombrándola por su canto: sigue al mover el plano de corte (nombres estables).
        string move = b.Add(FeatureKinds.MoveBody, ("dz", "15"));
        b.Refs(move, "bodies", TopoRef.OfBody(new TopoRef { Feature = split, Role = "split", Entity = "above" }));
        var r2 = b.Ok();
        Assert.Equal(45, Kernel.Occt.Bounds(r2.Body!.Shape).Max.Z, 6);
        b[cut] = b[cut].With("distance", "18");
        var r3 = b.Ok();
        Assert.Equal(45, Kernel.Occt.Bounds(r3.Body!.Shape).Max.Z, 6);
        Assert.Equal(baseV + lidV, PartBuilder.Volume(r3), 1e-3);

        // Conservar solo la base: el movimiento de la tapa se queda sin su cuerpo y lo dice; suprimido, queda la base.
        b.Set(split, "keep", "below");
        Assert.Contains("ya no está", b.Regenerate().Of(move)!.Message, StringComparison.Ordinal);
        b[move] = b[move] with { Suppressed = true };
        Assert.Equal(80 * 60 * 18 - 76 * 56 * 16, PartBuilder.Volume(b.Ok()), 1e-3);
    }

    [OcctFact]
    public void Move_rotate_and_copy_a_body()
    {
        var b = new PartBuilder();
        string s = b.Sketch(d => d.Rect(0, 0, 20, 10));
        b.Extrude(s, 5);
        string mv = b.Add(FeatureKinds.MoveBody, ("dx", "100"));
        var r = b.Ok();
        Assert.Equal(100, Kernel.Occt.Bounds(r.Body!.Shape).Min.X, 6);
        Assert.Equal(1000, PartBuilder.Volume(r), 1e-6);
        // Girar 90° sobre Z y copiar: dos cuerpos, el doble de volumen; la copia se llama «copy» #1.
        b.Set(mv, "dx", "0");
        b.Set(mv, "angle", "90");
        b.Refs(mv, "axis", TopoRef.Origin("z"));
        b.Set(mv, "copy", "true");
        var r2 = b.Ok();
        Assert.Equal(2, Solids(r2));
        Assert.Equal(2000, PartBuilder.Volume(r2), 1e-6);
        Assert.Equal(-10, Kernel.Occt.Bounds(r2.Body!.Shape).Min.X, 6);
        Assert.Contains(r2.Body.Names, n => n.Role == "copy" && n.Instance == 1);
    }

    // --- Nombres estables ---

    [OcctFact]
    public void Fillet_on_a_swept_edge_survives_changing_the_path()
    {
        var b = new PartBuilder();
        string profile = b.Sketch(d => d.Rect(-5, -5, 10, 10));
        string path = b.Sketch(d => d.Line(0, 0, 0, 30), TopoRef.Origin("xz"));
        string sw = b.Add(FeatureKinds.Sweep, ("sketch", profile), ("path", path));
        var r = b.Ok();
        int end = PartBuilder.FacesOf(r, "cap-end")[0];
        int side = PartBuilder.FacesOf(r, "side", "S1.L1")[0];
        string f = b.Add(FeatureKinds.Fillet, ("radius", "1"), ("tangentChain", "false"));
        b.Refs(f, "edges", b.EdgeRef(r, PartBuilder.EdgeBetween(r, end, side)));
        double before = PartBuilder.Volume(b.Ok());
        Assert.Equal(3000 - (1 - Math.PI / 4) * 10, before, 1e-3);
        // Trayectoria de 30 a 45: la misma arista sigue nombrada (sin ámbar).
        b[path] = b[path] with { Sketch = Retarget(b[path].Sketch!, 45) };
        var r2 = b.Ok();
        Assert.Equal(FeatureStatus.Ok, r2.Of(f)!.Status);
        Assert.Equal(4500 - (1 - Math.PI / 4) * 10, PartBuilder.Volume(r2), 1e-3);
        Assert.Equal(FeatureStatus.Ok, r2.Of(sw)!.Status);
    }

    private static Sketch Retarget(Sketch s, double length)
    {
        var copy = s.Clone();
        var line = copy.Entities.First(e => e.Kind == SketchEntityKind.Line);
        int i = copy.Entities.FindIndex(e => e.Id == line.B);
        copy.Entities[i] = copy.Entities[i] with { Y = length };
        return copy;
    }

    [OcctFact]
    public void Sketch_on_a_loft_cap_survives_changing_a_section()
    {
        var b = new PartBuilder();
        string a = b.Sketch(d => d.Rect(-10, -10, 20, 20));
        string c = b.Sketch(d => d.Circle(0, 0, 6), TopoRef.OfFeature(Plane(b, 20), "plane"));
        string loft = b.Add(FeatureKinds.Loft, ("sections", $"{a},{c}"));
        string boss = b.Sketch(d => d.Circle(0, 0, 2), new TopoRef { Feature = loft, Role = "cap-end" });
        b.Extrude(boss, 5);
        double v1 = PartBuilder.Volume(b.Ok());
        var sk = b[c].Sketch!.Clone();
        int ci = sk.Entities.FindIndex(e => e.Kind == SketchEntityKind.Circle);
        sk.Entities[ci] = sk.Entities[ci] with { Radius = 8 };
        b[c] = b[c] with { Sketch = sk };
        var r = b.Ok();
        Assert.True(PartBuilder.Volume(r) > v1);
        Assert.Equal(25, Kernel.Occt.Bounds(r.Body!.Shape).Max.Z, 6);
    }
}
