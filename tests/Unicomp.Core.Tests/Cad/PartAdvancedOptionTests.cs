// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Cad;
using Unicomp.Core.Cad.Kernel;
using static Unicomp.Core.Tests.Cad.PartAdvancedTests;

namespace Unicomp.Core.Tests.Cad;

/// <summary>
/// Ronda C3, cada opción de las operaciones avanzadas contra su valor analítico (la revisión pidió una prueba por opción, no solo
/// por operación): trayectoria cerrada, perfil fuera del principio, torsión y curva guía, Frenet y binormal fija, esquinas, perfil
/// con agujeros, partir por cara, con desfase, al revés y conservando un lado, recubrimiento desde un punto y con varios agujeros,
/// rosca con largo, desfase, a izquierdas, holgura y a mano, patrón de un agujero roscado modelado y hélice cónica.
/// </summary>
public sealed class PartAdvancedOptionTests
{
    // --- Barrido ---

    [OcctFact]
    public void Closed_path_sweep_with_the_profile_away_from_the_vertex_is_a_pappus_torus()
    {
        // La circunferencia de la trayectoria tiene su único vértice en +X; el perfil está a 90°, en (0, 10, 0).
        var b = new PartBuilder();
        string path = b.Sketch(d => d.Circle(0, 0, 10));
        string profile = b.Sketch(d => d.Circle(10, 0, 2), TopoRef.Origin("yz"));
        b.Add(FeatureKinds.Sweep, ("sketch", profile), ("path", path));
        var r = b.Ok();
        double expected = 2 * Math.PI * Math.PI * 10 * 4;
        Assert.Equal(expected, PartBuilder.Volume(r), expected * 1e-4);
        Assert.True(Kernel.Occt.IsValid(r.Body!.Shape));
        Assert.Empty(PartBuilder.FacesOf(r, "cap-start"));
        var box = Kernel.Occt.Bounds(r.Body.Shape);
        Assert.Equal(-12, box.Min.X, 1e-3);
        Assert.Equal(12, box.Max.Y, 1e-3);
        Assert.Equal(2, box.Max.Z, 1e-3);
    }

    [OcctFact]
    public void Closed_polygon_path_starts_at_the_profile_in_the_middle_of_an_edge()
    {
        // Cuadrado de 40 con esquinas en ángulo recto y el perfil de 4 × 4 a media arista: A · perímetro.
        var b = new PartBuilder();
        string path = b.Sketch(d => d.Rect(0, 0, 40, 40));
        string mid = b.Add(FeatureKinds.Plane, ("mode", "offset"), ("distance", "20"));
        b.Refs(mid, "plane", TopoRef.Origin("yz"));
        string profile = b.Sketch(d => d.Rect(-2, -2, 4, 4), TopoRef.OfFeature(mid, "plane"));
        b.Add(FeatureKinds.Sweep, ("sketch", profile), ("path", path), ("transition", "right"));
        var r = b.Ok();
        Assert.Equal(16 * 160, PartBuilder.Volume(r), 1e-3);
        Assert.True(Kernel.Occt.IsValid(r.Body!.Shape));
    }

    [OcctFact]
    public void A_profile_that_is_not_at_the_start_of_an_open_path_says_so()
    {
        var b = new PartBuilder();
        string profile = b.Sketch(d => d.Circle(0, 0, 2));
        string path = b.Sketch(d => d.Line(0, 10, 0, 40), TopoRef.Origin("xz"));
        string sw = b.Add(FeatureKinds.Sweep, ("sketch", profile), ("path", path));
        var r = b.Regenerate();
        Assert.Equal(FeatureStatus.Error, r.Of(sw)!.Status);
        Assert.Contains("principio de la trayectoria", r.Of(sw)!.Message, StringComparison.Ordinal);
    }

    [OcctFact]
    public void Twisted_sweep_keeps_the_prism_volume_and_turns_the_profile()
    {
        // Cuadrado de 10 por una recta de 30 torsionado 90°: Cavalieri, A · L.
        var b = new PartBuilder();
        string profile = b.Sketch(d => d.Rect(-5, -5, 10, 10));
        string path = b.Sketch(d => d.Line(0, 0, 0, 30), TopoRef.Origin("xz"));
        string sw = b.Add(FeatureKinds.Sweep, ("sketch", profile), ("path", path), ("twist", "90"));
        var r = b.Ok();
        Assert.Equal(3000, PartBuilder.Volume(r), 0.5);
        Assert.True(Kernel.Occt.IsValid(r.Body!.Shape));
        Assert.Single(PartBuilder.FacesOf(r, "cap-end"));
        // A 45° la tapa de arriba es un rombo: llega a x = 5√2, donde el prisma sin torsión no llega.
        b.Set(sw, "twist", "45");
        Assert.Equal(PointState.Inside, Kernel.Occt.Classify(b.Ok().Body!.Shape, new Point3d(6.5, 0, 29.9)));
        b.Set(sw, "twist", "");
        Assert.Equal(PointState.Outside, Kernel.Occt.Classify(b.Ok().Body!.Shape, new Point3d(6.5, 0, 29.9)));
    }

    [OcctFact]
    public void Guide_curve_on_the_border_scales_the_profile_into_a_frustum()
    {
        // Circunferencia de r 5 por el eje Z con una guía que se abre de 5 a 10: tronco de cono.
        var b = new PartBuilder();
        string profile = b.Sketch(d => d.Circle(0, 0, 5));
        string path = b.Sketch(d => d.Line(0, 0, 0, 30), TopoRef.Origin("xz"));
        string guide = b.Sketch(d => d.Line(5, 0, 10, 30), TopoRef.Origin("xz"));
        string sw = b.Add(FeatureKinds.Sweep, ("sketch", profile), ("path", path), ("guide", guide), ("guideMode", "border"));
        double expected = Math.PI * 30 / 3 * (25 + 50 + 100);
        var r = b.Ok();
        Assert.Equal(expected, PartBuilder.Volume(r), expected * 2e-3);
        Assert.Equal(PointState.Inside, Kernel.Occt.Classify(r.Body!.Shape, new Point3d(0, 9.8, 29.9)));
        Assert.Equal(PointState.Outside, Kernel.Occt.Classify(r.Body.Shape, new Point3d(0, 5.5, 1)));
        // Solo orientando, una guía en un plano con el eje no gira el perfil: el cilindro.
        b.Set(sw, "guideMode", "orient");
        Assert.Equal(Math.PI * 25 * 30, PartBuilder.Volume(b.Ok()), 0.5);
        Assert.Contains(guide, b[sw].Dependencies());
        b.Set(sw, "twist", "30");
        Assert.Contains("no las dos", b.Regenerate().Of(sw)!.Message, StringComparison.Ordinal);
    }

    [OcctTheory]
    [InlineData("frenet")]
    [InlineData("binormal")]
    public void Frenet_and_fixed_binormal_along_a_planar_bend(string orientation)
    {
        // La trayectoria del codo está en el plano XZ: su binormal es Y, y con Frenet o binormal fija el volumen es el de Pappus.
        var b = new PartBuilder();
        string profile = b.Sketch(d => d.Circle(0, 0, 2));
        string path = b.Sketch(d => { d.Line(0, 0, 0, 30); d.Arc(10, 30, 10, 90, 180); d.Line(10, 40, 40, 40); }, TopoRef.Origin("xz"));
        string sw = b.Add(FeatureKinds.Sweep, ("sketch", profile), ("path", path), ("orientation", orientation));
        b.Refs(sw, "binormal", TopoRef.Origin("y"));
        Assert.Equal(Math.PI * 4 * (60 + Math.PI * 5), PartBuilder.Volume(b.Ok()), 1);
    }

    [OcctFact]
    public void Sharp_corners_right_and_round_and_their_caps()
    {
        // L de 30 + 30 con perfil cuadrado de 10 centrado: en ángulo recto (inglete) A · L; redonda, A · L menos el solape de
        // dentro y más el cuarto de cilindro de fuera.
        var b = new PartBuilder();
        string profile = b.Sketch(d => d.Rect(-5, -5, 10, 10));
        string path = b.Sketch(d => { d.Line(0, 0, 0, 30); d.Line(0, 30, 30, 30); }, TopoRef.Origin("xz"));
        string sw = b.Add(FeatureKinds.Sweep, ("sketch", profile), ("path", path), ("transition", "right"));
        var r = b.Ok();
        Assert.Equal(6000, PartBuilder.Volume(r), 1e-3);
        Assert.Single(PartBuilder.FacesOf(r, "cap-start"));
        Assert.Single(PartBuilder.FacesOf(r, "cap-end"));

        b.Set(sw, "transition", "round");
        var r2 = b.Ok();
        Assert.True(Kernel.Occt.IsValid(r2.Body!.Shape));
        Assert.Equal(6000 - 250 + Math.PI * 25 / 4 * 10, PartBuilder.Volume(r2), 1);
        // Las caras de la esquina redonda no pasan por tapas: un boceto en la tapa no queda ambiguo.
        Assert.Single(PartBuilder.FacesOf(r2, "cap-start"));
        Assert.Single(PartBuilder.FacesOf(r2, "cap-end"));
        Assert.Equal(0, Kernel.Occt.Face(r2.Body.Shape, PartBuilder.FacesOf(r2, "cap-start")[0]).Centroid.Z, 1e-6);
    }

    [OcctFact]
    public void Swept_profile_with_a_hole_is_a_tube()
    {
        var b = new PartBuilder();
        string profile = b.Sketch(d => { d.Circle(0, 0, 5); d.Circle(0, 0, 3); });
        string path = b.Sketch(d => d.Line(0, 0, 0, 30), TopoRef.Origin("xz"));
        b.Add(FeatureKinds.Sweep, ("sketch", profile), ("path", path));
        var r = b.Ok();
        Assert.Equal(Math.PI * (25 - 9) * 30, PartBuilder.Volume(r), 1e-3);
        Assert.Equal(PointState.Outside, Kernel.Occt.Classify(r.Body!.Shape, new Point3d(0, 0, 15)));
    }

    [OcctFact]
    public void Conical_helix_has_its_volume_and_one_that_reaches_the_axis_is_refused()
    {
        // Muelle de Ø2 a R 10, paso 4, 5 vueltas, cónico a 5°: el centro del perfil recorre ∫ r(θ) dθ = 2π n R + π n² P tan α.
        var b = new PartBuilder();
        string s = b.Sketch(d => d.Circle(10, 0, 1), TopoRef.Origin("xz"));
        string sw = b.Add(FeatureKinds.Sweep, ("sketch", s), ("mode", "helix"), ("pitch", "4"), ("turns", "5"), ("taper", "5"));
        b.Refs(sw, "axis", TopoRef.Origin("z"));
        double expected = Math.PI * (2 * Math.PI * 5 * 10 + Math.PI * 25 * 4 * Math.Tan(5 * Math.PI / 180));
        Assert.Equal(expected, PartBuilder.Volume(b.Ok()), expected * 2e-3);
        // Hacia dentro a 30° el radio llegaría a 10 − 20 · tan 30° < 0.
        b.Set(sw, "taper", "-30");
        Assert.Contains("llega al eje", b.Regenerate().Of(sw)!.Message, StringComparison.Ordinal);
    }

    // --- Recubrimiento ---

    [OcctFact]
    public void Loft_from_a_start_point_is_a_pyramid()
    {
        var b = new PartBuilder();
        string a = b.Sketch(d => d.Rect(-10, -10, 20, 20));
        string tip = b.Add(FeatureKinds.Point, ("mode", "coordinates"), ("z", "-30"));
        string loft = b.Add(FeatureKinds.Loft, ("sections", a));
        b.Refs(loft, "startPoint", TopoRef.OfFeature(tip, "point"));
        var r = b.Ok();
        Assert.Equal(400 * 30 / 3.0, PartBuilder.Volume(r), 1);
        Assert.Equal(-30, Kernel.Occt.Bounds(r.Body!.Shape).Min.Z, 1e-6);
    }

    [OcctFact]
    public void Loft_pairs_holes_by_position_not_by_drawing_order()
    {
        // Dos agujeros por sección, dibujados en orden contrario arriba: emparejados por índice se cruzarían.
        var b = new PartBuilder();
        string bottom = b.Sketch(d => { d.Circle(0, 0, 20); d.Circle(-10, 0, 3); d.Circle(10, 0, 3); });
        string top = b.Sketch(d => { d.Circle(0, 0, 20); d.Circle(10, 0, 2); d.Circle(-10, 0, 2); }, TopoRef.OfFeature(Plane(b, 30), "plane"));
        b.Add(FeatureKinds.Loft, ("sections", $"{bottom},{top}"), ("ruled", "true"));
        static double Frustum(double h, double r1, double r2) => Math.PI * h / 3 * (r1 * r1 + r1 * r2 + r2 * r2);
        var r = b.Ok();
        Assert.Equal(Math.PI * 400 * 30 - 2 * Frustum(30, 3, 2), PartBuilder.Volume(r), 1e-2);
        Assert.Equal(PointState.Outside, Kernel.Occt.Classify(r.Body!.Shape, new Point3d(-10, 0, 15)));
        Assert.Equal(PointState.Outside, Kernel.Occt.Classify(r.Body.Shape, new Point3d(10, 0, 15)));
    }

    [OcctFact]
    public void Smooth_nozzle_volume_is_the_integral_of_its_exact_sections()
    {
        // La tobera suave no tiene fórmula cerrada: su volumen tiene que ser ∫ A(z) dz con las secciones exactas (C2.8).
        var b = new PartBuilder();
        string inlet = b.Sketch(d => { d.Circle(0, 0, 20); d.Circle(0, 0, 18); });
        string throat = b.Sketch(d => { d.Circle(0, 0, 8); d.Circle(0, 0, 6); }, TopoRef.OfFeature(Plane(b, 30), "plane"));
        string outlet = b.Sketch(d => { d.Circle(0, 0, 14); d.Circle(0, 0, 12); }, TopoRef.OfFeature(Plane(b, 50), "plane"));
        b.Add(FeatureKinds.Loft, ("sections", $"{inlet},{throat},{outlet}"));
        var r = b.Ok();
        const int n = 100; // Simpson, h = 0,5 mm
        double h = 50.0 / n, sum = 0;
        for (int i = 0; i <= n; i++)
        {
            double z = Math.Clamp(i * h, 1e-4, 50 - 1e-4);
            double area = PartMeasure.Section(Kernel.Occt, r.Body!.Shape, new Frame3d(new Point3d(0, 0, z), new Point3d(1, 0, 0), new Point3d(0, 0, 1))).Area;
            sum += area * (i == 0 || i == n ? 1 : i % 2 == 1 ? 4 : 2);
        }
        double integral = sum * h / 3;
        Assert.Equal(integral, PartBuilder.Volume(r), integral * 1e-3);
    }

    // --- Partir ---

    private static (PartBuilder B, string Split, double Base, double Lid) ClosedBox()
    {
        var b = new PartBuilder();
        b.Extrude(b.Sketch(d => d.Rect(0, 0, 80, 60)), 30);
        string inner = b.Sketch(d => d.Rect(2, 2, 76, 56), TopoRef.OfFeature(Plane(b, 2), "plane"));
        b.Extrude(inner, 26, ("op", "cut"));
        string split = b.Add(FeatureKinds.Split, ("offset", "20"));
        b.Refs(split, "plane", TopoRef.Origin("xy"));
        return (b, split, 80 * 60 * 20 - 76 * 56 * 18, 80 * 60 * 10 - 76 * 56 * 8);
    }

    [OcctFact]
    public void Split_with_offset_flip_and_keeping_one_side()
    {
        var (b, split, baseV, lidV) = ClosedBox();
        var r = b.Ok();
        Assert.Equal([lidV, baseV], SolidVolumes(r), (x, y) => Math.Abs(x - y) < 1e-3);
        b.Set(split, "keep", "above");
        Assert.Equal(lidV, PartBuilder.Volume(b.Ok()), 1e-3);
        // Al revés, «abajo» es lo de encima del plano.
        b.Set(split, "flip", "true");
        b.Set(split, "offset", "-20");
        Assert.Equal(baseV, PartBuilder.Volume(b.Ok()), 1e-3);
        b.Set(split, "keep", "below");
        var r2 = b.Ok();
        Assert.Equal(lidV, PartBuilder.Volume(r2), 1e-3);
        Assert.Equal(30, Kernel.Occt.Bounds(r2.Body!.Shape).Max.Z, 1e-6);
    }

    [OcctFact]
    public void Split_by_the_extended_surface_of_a_cylindrical_face_wins_over_the_plane()
    {
        // Un cilindro de r 10 y, aparte, una placa 40 × 40 × 5 encima: la superficie del cilindro le saca un disco.
        var b = new PartBuilder();
        b.Extrude(b.Sketch(d => d.Circle(0, 0, 10)), 10);
        string plate = b.Extrude(b.Sketch(d => d.Rect(-20, -20, 40, 40), TopoRef.OfFeature(Plane(b, 20), "plane")), 5, ("op", "newBody"));
        var r = b.Ok();
        string split = b.Add(FeatureKinds.Split);
        b.Refs(split, "plane", TopoRef.Origin("xy")); // la de serie de la acción: el plano z = 0 no corta la placa
        b.Refs(split, "face", b.FaceRef(r, PartBuilder.FacesOf(r, "side", "S1.C1")[0]));
        b.Refs(split, "bodies", TopoRef.OfBody(new TopoRef { Feature = plate, Role = "cap-end" }));
        var r2 = b.Ok();
        double disk = Math.PI * 100 * 5;
        Assert.Equal([disk, Math.PI * 100 * 10, 8000 - disk], SolidVolumes(r2), (x, y) => Math.Abs(x - y) < 1e-2);
    }

    [OcctFact]
    public void Splitting_two_bodies_names_each_half_by_its_body()
    {
        var b = TwoBodies();
        string half = Plane(b, 5);
        string split = b.Add(FeatureKinds.Split);
        b.Refs(split, "plane", TopoRef.OfFeature(half, "plane"));
        var r = b.Ok();
        Assert.Equal(4, Solids(r));
        var instances = PartBuilder.FacesOf(r, "split", "above").Select(i => r.Body!.Names[i - 1].Instance).Distinct().Order().ToArray();
        Assert.Equal([0, 1], instances);
        // Mover solo la mitad de arriba del segundo cuerpo: una sola pieza sube.
        string move = b.Add(FeatureKinds.MoveBody, ("dz", "20"));
        b.Refs(move, "bodies", TopoRef.OfBody(new TopoRef { Feature = split, Role = "split", Entity = "above", Instance = 1 }));
        var r2 = b.Ok();
        var k = Kernel.Occt;
        int raised = Enumerable.Range(1, Solids(r2)).Count(i => k.SubshapeBounds(r2.Body!.Shape, SubshapeKind.Solid, i).Min.Z > 20);
        Assert.Equal(1, raised);
    }

    // --- Rosca ---

    private static (PartBuilder B, string Thread) Shaft(params (string, string)[] ps)
    {
        var b = new PartBuilder();
        b.Extrude(b.Sketch(d => d.Circle(0, 0, 5)), 20);
        var r = b.Ok();
        string t = b.Add(FeatureKinds.Thread, [("mode", "modeled"), .. ps]);
        b.Refs(t, "face", b.FaceRef(r, PartBuilder.FacesOf(r, "side", "S1.C1")[0]));
        return (b, t);
    }

    private static double ExternalGroove(double p, double clearance = 0)
    {
        double rMin = 5 - 5 * Math.Sqrt(3) / 2 * p / 8 - clearance, tan30 = Math.Tan(Math.PI / 6);
        return GroovePerTurn(rMin, 5 - clearance, x => p / 4 + 2 * (x - rMin) * tan30);
    }

    [OcctTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void Thread_with_length_and_offset_cuts_in_proportion(bool reverse)
    {
        // 10 mm de M10 a 5 del extremo: los dos extremos están dentro, así que el surco recorre 10 − P (medio paso en cada uno).
        var (b, t) = Shaft(("length", "10"), ("offset", "5"), ("reverse", reverse ? "true" : "false"));
        double expected = Math.PI * 25 * 20 - (10 - 1.5) / 1.5 * ExternalGroove(1.5);
        var r = b.Ok();
        Assert.Equal(expected, PartBuilder.Volume(r), expected * 1e-3);
        Assert.Equal(PointState.Inside, Kernel.Occt.Classify(r.Body!.Shape, new Point3d(4.9, 0, 2)));
        Assert.Equal(PointState.Inside, Kernel.Occt.Classify(r.Body.Shape, new Point3d(0, 4.9, 18)));
        Assert.Contains(r.Of(t)!.Notes, n => n.Contains("M10×1,5 exterior modelada, 10 mm", StringComparison.Ordinal));
    }

    [OcctFact]
    public void Left_hand_clearance_and_custom_threads()
    {
        double full = Math.PI * 25 * 20 - 20 / 1.5 * ExternalGroove(1.5);
        var (b, t) = Shaft(("leftHand", "true"));
        var r = b.Ok();
        Assert.Equal(full, PartBuilder.Volume(r), full * 1e-3);
        Assert.Contains(r.Of(t)!.Notes, n => n.Contains("a izquierdas", StringComparison.Ordinal));

        // Holgura FDM de 0,2: todo baja 0,2 (el surco y la cresta).
        b.Set(t, "leftHand", "false");
        b.Set(t, "clearance", "0.2");
        double c = 0.2, loose = Math.PI * (5 - c) * (5 - c) * 20 - 20 / 1.5 * ExternalGroove(1.5, c);
        var r2 = b.Ok();
        Assert.Equal(loose, PartBuilder.Volume(r2), loose * 1e-3);
        Assert.Contains(r2.Of(t)!.Notes, n => n.Contains("holgura radial 0,2 mm", StringComparison.Ordinal));

        // A mano: M10 × 1,25 (fina).
        b.Set(t, "clearance", "");
        b.Set(t, "size", "custom");
        b.Set(t, "diameter", "10");
        b.Set(t, "pitch", "1.25");
        double fine = Math.PI * 25 * 20 - 20 / 1.25 * ExternalGroove(1.25);
        var r3 = b.Ok();
        Assert.Equal(fine, PartBuilder.Volume(r3), fine * 1e-3);
        Assert.Contains(r3.Of(t)!.Notes, n => n.Contains("M10×1,25", StringComparison.Ordinal));
    }

    [OcctFact]
    public void A_pattern_of_a_modeled_tapped_hole_repeats_the_thread()
    {
        // Taco de 60 × 30 × 20 con un M10 roscado modelado y un patrón ×2 a 30 mm: dos taladros y dos surcos.
        var b = new PartBuilder();
        b.Extrude(b.Sketch(d => d.Rect(0, 0, 60, 30)), 20);
        var r = b.Ok();
        string pts = b.Sketch(d => d.Point(15, 15), b.FaceRef(r, PartBuilder.FacesOf(r, "cap-end")[0]));
        string h = b.Add(FeatureKinds.Hole, ("sketch", pts), ("size", "M10"), ("type", "tapped"), ("thread", "modeled"));
        string pattern = b.Add(FeatureKinds.LinearPattern, ("features", h), ("count", "2"), ("spacing", "30"));
        b.Refs(pattern, "direction", TopoRef.Origin("x"));
        double p = 1.5, rd = (10 - p) / 2, tan30 = Math.Tan(Math.PI / 6);
        double groove = GroovePerTurn(rd, 5, x => p / 8 + 2 * (5 - x) * tan30);
        double expected = 60 * 30 * 20 - 2 * (Math.PI * rd * rd * 20 + 20 / p * groove);
        var r2 = b.Ok();
        Assert.Equal(expected, PartBuilder.Volume(r2), expected * 1e-3);
        // En la copia, a radio 4,6 (dentro del surco y fuera de la broca) hay huecos y material según el ángulo: es rosca.
        var k = Kernel.Occt;
        var states = Enumerable.Range(0, 36).Select(i => k.Classify(r2.Body!.Shape, new Point3d(45 + 4.6 * Math.Cos(i * Math.PI / 18), 15 + 4.6 * Math.Sin(i * Math.PI / 18), 10))).ToHashSet();
        Assert.Contains(PointState.Inside, states);
        Assert.Contains(PointState.Outside, states);
    }
}
