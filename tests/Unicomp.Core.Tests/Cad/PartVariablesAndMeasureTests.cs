// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Cad;
using Unicomp.Core.Cad.Kernel;
using Unicomp.Core.Mechanics;

namespace Unicomp.Core.Tests.Cad;

/// <summary>C2.7 (variables globales y de pieza, tabla y variantes) y C2.8 (medir, sección exacta y propiedades físicas).</summary>
public sealed class PartVariablesAndMeasureTests
{
    [OcctFact]
    public void Part_variables_configurations_and_sketch_dimensions()
    {
        var b = new PartBuilder();
        b.Part.Variables.Add(new CadVariable("ancho", "40"));
        b.Part.Variables.Add(new CadVariable("alto", "ancho/2"));
        b.Part.Configurations.Add(new PartConfiguration("grande") { Values = new Dictionary<string, string> { ["ancho"] = "60" } });
        string s = b.Sketch(d => d.Rect(0, 0, 10, 10));
        var sk = b[s].Sketch!;
        // Cotas con expresión sobre las variables de la pieza: la base vale «ancho» y el lado «alto».
        sk.Constraints.Add(new SketchConstraint("K1", ConstraintKind.Fixed, ["P1"]) { X = 0, Y = 0 });
        sk.Constraints.Add(new SketchConstraint("K2", ConstraintKind.Horizontal, ["L1"]));
        sk.Constraints.Add(new SketchConstraint("K3", ConstraintKind.Vertical, ["L2"]));
        sk.Constraints.Add(new SketchConstraint("K4", ConstraintKind.Horizontal, ["L3"]));
        sk.Constraints.Add(new SketchConstraint("K5", ConstraintKind.Vertical, ["L4"]));
        foreach (var (a, c) in new[] { ("P2", "P3"), ("P4", "P5"), ("P6", "P7"), ("P8", "P1") })
            sk.Constraints.Add(new SketchConstraint("K" + a + c, ConstraintKind.Coincident, [a, c]));
        sk.Constraints.Add(new SketchConstraint("D1", ConstraintKind.Distance, ["L1"]) { Expr = "ancho", Name = "D1" });
        sk.Constraints.Add(new SketchConstraint("D2", ConstraintKind.Distance, ["L2"]) { Expr = "alto", Name = "D2" });
        // La profundidad usa la cota del boceto por su nombre: D2@Boceto1.
        b.Extrude(s, 1);
        b.Set(b.Part.Features[^1].Id, "distance", "D2@Boceto1 / 4");
        Assert.Equal(40 * 20 * 5, PartBuilder.Volume(b.Ok()), 3);
        b.Context = b.Context with { Configuration = "grande" };
        Assert.Equal(60 * 30 * 7.5, PartBuilder.Volume(b.Ok()), 3);

        // Un ciclo se dice con nombres y deja la operación en rojo.
        b.Part.Variables[0] = new CadVariable("ancho", "alto*2");
        b.Context = b.Context with { Configuration = null };
        var r = b.Regenerate();
        Assert.Equal(FeatureStatus.Error, r.Features[0].Status);
        Assert.Contains("ancho", r.Features[0].Message, StringComparison.Ordinal);
    }

    [OcctFact]
    public void Global_T_of_the_MDF_changes_in_chain_down_to_modeled_parts()
    {
        // Una pared modelada de MDF cuyo espesor es T: cambiar el MDF de 3 a cartón de 3,3 en cadena la regenera.
        var model = new MechanicsModel();
        string id = model.AddModeledPart("Pared", "mdf", 3);
        var part = model.FindDefinition(id)!;
        var sketch = new Sketch { Id = "S1", Name = "Boceto 1" };
        new SketchDraw(sketch).Rect(0, 0, 150, 90);
        part.Features.Add(new Feature("F1", FeatureKinds.Sketch) { Sketch = sketch }.WithRefs("plane", TopoRef.Origin("xy")));
        part.Features.Add(new Feature("F2", FeatureKinds.Extrude).With("sketch", "F1").With("distance", "T"));
        // Una ranura de ancho T + kerf: la variable global holgura se suma.
        model.Variables.Add(new CadVariable("holgura", "0.1"));
        var slot = new Sketch { Id = "S2", Name = "Boceto 2" };
        new SketchDraw(slot).Rect(20, 0, 3, 30);
        part.Features.Add(new Feature("F3", FeatureKinds.Sketch) { Sketch = slot }.WithRefs("plane", TopoRef.Origin("xy")));
        part.Features.Add(new Feature("F4", FeatureKinds.Extrude).With("sketch", "F3").With("distance", "T + holgura").With("op", "cut"));
        var cache = new PartCache();
        double Volume() => Kernel.Occt.MassProperties(new PartRegenerator(Kernel.Occt, cache).Regenerate(part, PartContext.For(model, model.Parts[0])).Body!.Shape).Volume;
        Assert.Equal(150 * 90 * 3 - 3 * 30 * 3, Volume(), 3);
        int changed = MechanicsEdits.ReplaceSheetMaterial(model, "mdf", 3, "carton-corrugado-c", 3.3);
        Assert.Equal(1, changed);
        Assert.Equal(150 * 90 * 3.3 - 3 * 30 * 3.3, Volume(), 3);
        // Y la variable global también llega.
        model.Variables[0] = new CadVariable("holgura", "-0.3");
        Assert.Equal(150 * 90 * 3.3 - 3 * 30 * 3.0, Volume(), 3);
    }

    /// <summary>
    /// El «Terminado cuando» de C2.8: el tubo de 16 × 16 de pared 1,6 con el hueco octogonal (chaflanes de 3 en las cuatro
    /// esquinas), modelado y cortado por la sección exacta, da el A y el I de esfuerzos.py: A = 110,2 mm², I = 3758 mm⁴.
    /// La geometría y las dos fórmulas son las de <c>maqueta_impresa/esfuerzos.py</c> (líneas 47 a 52: LADO 16, PARED 1,6,
    /// CHAFLAN 3, «hueco octogonal: chaflanes de 3 en las CUATRO esquinas (comun.scad, chaflan_hueco)»; allí se contrastan con el
    /// corte de la malla impresa de t_P1-P2_2 al 1 %). Aquí se copian tal cual para no depender de esa carpeta.
    /// </summary>
    [OcctFact]
    public void Tube_16x16_gives_A_and_I_of_esfuerzos_py_from_the_exact_section()
    {
        const double Side = 16, Wall = 1.6, Chamfer = 3;
        double h = Side / 2 - Wall;
        double a = Side * Side - (Math.Pow(2 * h, 2) - 4 * Chamfer * Chamfer / 2);
        double i = (Math.Pow(Side, 4) - Math.Pow(2 * h, 4)) / 12 + 4 * (Math.Pow(Chamfer, 4) / 36 + Chamfer * Chamfer / 2 * Math.Pow(h - Chamfer / 3, 2));
        Assert.Equal(110.2, a, 1);
        Assert.Equal(3758, i, 0);

        var b = new PartBuilder();
        string s = b.Sketch(d =>
        {
            d.Rect(-8, -8, 16, 16);
            d.Polygon((-h + Chamfer, -h), (h - Chamfer, -h), (h, -h + Chamfer), (h, h - Chamfer), (h - Chamfer, h), (-h + Chamfer, h), (-h, h - Chamfer), (-h, -h + Chamfer));
        });
        b.Extrude(s, 200);
        var r = b.Ok();
        // Sección por la mitad (z = 100), con los ejes del plano en x e y.
        var section = PartMeasure.Section(Kernel.Occt, r.Body!.Shape, new Frame3d(new Point3d(0, 0, 100), new Point3d(1, 0, 0), new Point3d(0, 0, 1)));
        Assert.Equal(a, section.Area, 6);
        Assert.Equal(i, section.Iu, 4);
        Assert.Equal(i, section.Iv, 4);
        Assert.Equal(0, section.Iuv, 6);
        Assert.Equal(100, section.Centroid.Z, 9);
        // Girado 45° el tubo no es menos rígido a flexión: la sección es cuadrada (Iu = Iv, sin producto).
        var tilted = PartMeasure.Section(Kernel.Occt, r.Body.Shape, new Frame3d(new Point3d(0, 0, 50), Vec.Normalize(new Point3d(1, 1, 0)), new Point3d(0, 0, 1)));
        Assert.Equal(i, tilted.Iu, 4);
        Assert.Equal(i, tilted.Principal.Min, 4);
    }

    /// <summary>
    /// Sin los chaflanes del hueco, el tubo cuadrado de 16 × 16 × 1,6 es el perfil RectTube de Unicomp: la sección exacta del
    /// sólido da el A y el I de <see cref="Unicomp.Core.Mechanics.SectionProperties"/>, las fórmulas que usan las comprobaciones de esfuerzos.
    /// </summary>
    [OcctFact]
    public void Plain_square_tube_gives_the_A_and_I_of_SectionProperties()
    {
        var expected = Unicomp.Core.Mechanics.SectionProperties.Of(new StockSection(SectionShape.RectTube, B: 16, H: 16, Wall: 1.6));
        var b = new PartBuilder();
        b.Extrude(b.Sketch(d => { d.Rect(-8, -8, 16, 16); d.Rect(-6.4, -6.4, 12.8, 12.8); }), 200);
        var section = PartMeasure.Section(Kernel.Occt, b.Ok().Body!.Shape, new Frame3d(new Point3d(0, 0, 100), new Point3d(1, 0, 0), new Point3d(0, 0, 1)));
        Assert.Equal(expected.A, section.Area, 6);
        Assert.Equal(expected.I, section.Iu, 4);
        Assert.Equal(expected.I, section.Iv, 4);
    }

    [OcctFact]
    public void Measure_and_physical_properties()
    {
        var b = new PartBuilder();
        string s = b.Sketch(d => { d.Rect(0, 0, 40, 30); d.Circle(10, 10, 3); });
        string e = b.Extrude(s, 10);
        // El segundo agujero se corta desde la tapa: el kernel pone el punto de su eje a otra altura que el del primero.
        string upper = b.Sketch(d => d.Circle(30, 20, 3), new TopoRef { Feature = e, Role = "cap-end" });
        b.Extrude(upper, 1, ("op", "cut"), ("end", "throughAll"), ("reverse", "true"));
        var r = b.Ok();
        var k = Kernel.Occt;
        int top = PartBuilder.FacesOf(r, "cap-end")[0], bottom = PartBuilder.FacesOf(r, "cap-start")[0];
        var gap = PartMeasure.Measure(k, r.Body!.Shape, SubshapeKind.Face, top, SubshapeKind.Face, bottom);
        Assert.Equal(10, gap.Distance, 9);
        Assert.Equal(0, gap.AngleDegrees!.Value, 9);
        int left = PartBuilder.FacesOf(r, "side", "S1.L4")[0];
        Assert.Equal(90, PartMeasure.Measure(k, r.Body.Shape, SubshapeKind.Face, top, SubshapeKind.Face, left).AngleDegrees!.Value, 9);
        int c1 = PartBuilder.FacesOf(r, "side", "S1.C1")[0], c2 = PartBuilder.FacesOf(r, "side", "S2.C1")[0];
        Assert.Equal(3, PartMeasure.Radius(k, r.Body.Shape, SubshapeKind.Face, c1)!.Value, 9);
        var holes = PartMeasure.Measure(k, r.Body.Shape, SubshapeKind.Face, c1, SubshapeKind.Face, c2);
        Assert.Equal(Math.Sqrt(500) - 6, holes.Distance, 6);
        // Entre centros: la distancia entre los dos ejes, sea cual sea el punto del eje que da el kernel.
        Assert.Equal(Math.Sqrt(500), holes.CenterDistance!.Value, 6);
        Assert.Equal(140 + 2 * 2 * Math.PI * 3, PartMeasure.Perimeter(k, r.Body.Shape, top), 6);

        // PLA a 1,24 g/cm³ (esfuerzos.py): masa, centro e inercia de la placa.
        var p = PartMeasure.Physical(k, r.Body.Shape, 1.24);
        double volume = 40 * 30 * 10 - 2 * Math.PI * 9 * 10;
        Assert.Equal(volume, p.Volume, 4);
        Assert.Equal(volume / 1000 * 1.24, p.Mass, 6);
        Assert.Equal(5, p.Center.Z, 9);
        Assert.Equal(20, p.Center.X, 6);
        Assert.True(p.Izz > p.Ixx && p.Ixx > 0);
    }
}
