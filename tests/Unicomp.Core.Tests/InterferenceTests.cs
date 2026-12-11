// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Cad.Kernel;
using Unicomp.Core.Mechanics;
using Unicomp.Core.Tests.Cad;
using Xunit.Abstractions;

namespace Unicomp.Core.Tests;

/// <summary>Interferencias y holguras del ensamblaje (diseno-cad.md §4.6, ronda C4.4).</summary>
public class InterferenceTests(ITestOutputHelper output)
{
    private static readonly CommercialLibrary Library = MechanicsLibraryJson.ReadCommercials(File.ReadAllText(MechanicsLibraryTests.BuildFile("comerciales.json")));

    private static string Names(MechanicsModel m, ContactResult c) => c.Text(id => m.Parts.First(p => p.Id == id.Split('#')[0]).Name + (id.Contains('#') ? id[id.IndexOf('#')..] : ""));

    /// <summary>
    /// La de cartón lleva las pestañas de pegar sin doblar (el 3D de M1 las deja planas, en el plano de su pieza): se meten en la base
    /// y en los techos, y el faldón de cartulina se monta sobre su tira. Son los únicos choques; doblarlas en el 3D va con el plegado (C5).
    /// </summary>
    [Fact]
    public void The_cardboard_station_only_clashes_where_its_glue_flaps_lie_unfolded()
    {
        var m = StationMechanics.Cardboard().Mechanics;
        var clashes = Interference.Check(m, Library).Interferences.Select(c => Names(m, c)).ToList();
        Assert.Equal(12, clashes.Count);
        Assert.All(clashes, c => Assert.Matches("^(Base y (Muro largo|Frontón|Escuadra)|Frontón [AB] y Techo|Faldón del KY-024 \\(mitad\\) y Tira separador)", c));
    }

    [Fact]
    public void The_station_has_no_clashes()
    {
        var m = StationMechanics.Mdf().Mechanics;
        var r = Interference.Check(m, Library);
        Assert.Empty(r.Interferences.Select(c => Names(m, c)));
        // Lo que se toca a propósito: el mástil a presión en la base (Ø21,34 en Ø21,3) y el 608 en el tornillo.
        string mast = m.Parts.First(p => p.Name == "Mástil").Id, bolt = m.Parts.First(p => p.Name == "Tornillo M8 × 60").Id;
        string bearing = m.Parts.First(p => p.Name == "Rodamiento del spinner").Id;
        Assert.Contains(r.Contacts, c => c.Kind == ContactKind.Touch && c.Depth is > 0.015 and < 0.025 && (c.A, c.B) == (m.Parts.First(p => p.Name == "Base").Id, mast));
        Assert.Contains(r.Contacts, c => c.Kind == ContactKind.Touch && new[] { c.A, c.B }.Order().SequenceEqual(new[] { bolt, bearing }.Order()));
        Assert.NotNull(r.MinClearance);
        output.WriteLine($"{r.Contacts.Count} contactos en {r.Candidates} pares, {r.Exact} booleanas, {r.Elapsed.TotalMilliseconds:0} ms; holgura mínima: {Names(m, r.MinClearance!)}");
    }

    /// <summary>Un M8 × 80 en lugar del M8 × 60: la caña sube 20 mm más y atraviesa la cúpula del difusor (la pelota sobre la LDR).</summary>
    [Fact]
    public void A_long_bolt_is_detected()
    {
        var m = StationMechanics.Mdf().Mechanics;
        int i = m.Parts.FindIndex(p => p.Name == "Tornillo M8 × 60");
        m.Parts[i] = m.Parts[i] with { Name = "Tornillo M8 × 80", DefinitionId = "DIN933-M8x80" };
        var clashes = Interference.Check(m, Library).Interferences.ToList();
        var difusor = m.Parts.First(p => p.Name == "Cúpula del difusor").Id;
        var hit = Assert.Single(clashes);
        Assert.Equal((m.Parts[i].Id, difusor), (hit.A, hit.B));
        Assert.InRange(hit.Volume, 10, 40);
        Assert.Contains("Tornillo M8 × 80 y Cúpula del difusor chocan", Names(m, hit), StringComparison.Ordinal);
    }

    private static MechPart Rod(string id, double length, Pose pose) =>
        new(id, id, PartKind.Stock, pose) { DefinitionId = "pincho-3", MaterialId = "bambu-pincho", Section = new StockSection(SectionShape.Rod, 3), Length = length };

    /// <summary>Dos varillas de Ø3 paralelas: a 10 mm entre ejes, 7 de holgura; a 2,5 mm se meten 0,5 y el común sale como el de la malla.</summary>
    [Fact]
    public void Clearance_and_overlap_between_two_rods()
    {
        var m = new MechanicsModel();
        m.Parts.Add(Rod("A", 40, default));
        m.Parts.Add(Rod("B", 40, MechanicsMesh.PoseOf(10, 0, 0)));
        var r = Interference.Check(m, Library, new InterferenceOptions { Margin = 10 });
        var c = Assert.Single(r.Contacts);
        Assert.Equal(ContactKind.Clearance, c.Kind);
        Assert.Equal(7, c.Distance, 2);

        m.Parts[1] = m.Parts[1] with { Pose = MechanicsMesh.PoseOf(2.5, 0, 0) };
        c = Assert.Single(Interference.Check(m, Library).Contacts);
        Assert.Equal(ContactKind.Interference, c.Kind);
        // Lente de dos círculos de r = 1,5 a 2,5 entre centros, por 40 de alto (con el error de los 36 lados).
        double d = 2.5, r0 = 1.5, lens = 2 * r0 * r0 * Math.Acos(d / (2 * r0)) - d / 2 * Math.Sqrt(4 * r0 * r0 - d * d);
        Assert.Equal(lens * 40, c.Volume, lens * 40 * 0.03);
    }

    /// <summary>Un brazo que gira choca con un poste en el paso en que lo alcanza; el estudio marca ese primer paso.</summary>
    [Fact]
    public void A_motion_study_marks_the_first_clash()
    {
        var m = new MechanicsModel();
        m.Parts.Add(new MechPart("G", "Suelo", PartKind.Commercial));
        m.Parts.Add(Rod("A", 60, MechanicsMesh.PoseOf(0, 10, 0, (System.Numerics.Vector3.UnitZ, -90))));
        m.Parts.Add(Rod("B", 40, MechanicsMesh.PoseOf(0, 0, -30)));
        var axisA = new MateRef("A", MateGeometry.Axis, default, new Point3d(-1, 0, 0));
        m.Mates.Add(new Mate("F", MateKind.Fixed, MateRef.AxisY("G")));
        m.Mates.Add(new Mate("F2", MateKind.Fixed, MateRef.AxisY("B")));
        m.Mates.Add(new Mate("C", MateKind.Concentric, MateRef.AxisY("G"), axisA));
        m.Mates.Add(new Mate("P", MateKind.Coincident, MateRef.PlaneY("G", 10), new MateRef("A", MateGeometry.Plane, default, new Point3d(-1, 0, 0))) { Flip = true });
        Assert.Equal(1, AssemblySolver.Solve(m).Degrees);
        var study = new MotionStudy("E", "Brazo") { Motors = [new Motor("M", MotorKind.Rotary, axisA) { Speed = 60 }], Duration = 0.5, Steps = 36 };
        var r = MotionRunner.Run(m, study, collides: (f, moving) => Interference.FirstClash(m, Library, f, moving));
        Assert.True(r.Converged);
        // Ø3 contra Ø3 a r = 30: se tocan a asin(3/30) = 5,74° antes de los 90°; a 60 rpm y 36 pasos en 0,5 s, cada paso son 5°.
        Assert.Equal(17, r.FirstCollision);
        Assert.Equal("A y B chocan", r.Collision![..12]);
    }

    /// <summary>Entre dos piezas con B-rep, lo exacto de OCCT: dos cajas de 10 que se meten 1 mm comparten 100 mm³.</summary>
    [OcctFact]
    public void Two_modeled_boxes_are_compared_exactly()
    {
        var k = Kernel.Occt;
        var a = new MechPart("A", "A", PartKind.Modeled);
        var b = new MechPart("B", "B", PartKind.Modeled);
        var exact = new KernelBodies(k, p => k.Box(default, 10, 10, 10));
        var hit = exact.Compare(a, Rigid.Identity, b, Rigid.Translation(new Point3d(9, 0, 0)))!.Value;
        Assert.Equal(100, hit.Volume, 6);
        Assert.Equal(0, hit.Distance);
        var gap = exact.Compare(a, Rigid.Identity, b, Rigid.Translation(new Point3d(13, 0, 0)))!.Value;
        Assert.Equal((0.0, 3.0), (gap.Volume, Math.Round(gap.Distance, 9)));
        var cube = MechanicsMesh.Extrude(new Fabrication.Drawing2D { Polylines = { new Fabrication.Polyline(Fabrication.Layer.Cut, [new(0, 0), new(10, 0), new(10, 10), new(0, 10)], true) } }, 10, System.Numerics.Vector4.One);
        var m = new MechanicsModel();
        m.Parts.AddRange([a, b with { Pose = MechanicsMesh.PoseOf(9, 0, 0) }]);
        var c = Assert.Single(Interference.Check(m, Library, new InterferenceOptions { Modeled = _ => cube, Exact = exact }).Contacts);
        Assert.True(c.Exact);
        Assert.Equal(100, c.Volume, 6);
    }
}
