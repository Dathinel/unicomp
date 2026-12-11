// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Editor;
using Unicomp.Core.Geometry;
using Unicomp.Core.Layout3D;
using Unicomp.Core.Nets;
using Unicomp.Core.Serialization;
using Unicomp.Core.Sync;
using Unicomp.Core.Warnings;

namespace Unicomp.Core.Tests;

public class MouseReviewRegressionTests
{
    private static readonly ComponentCatalog Exported = StudentTestSupport.ExportedCatalog();

    [Theory]
    [InlineData(BreadboardKind.Points400, false)]
    [InlineData(BreadboardKind.Points830, false)]
    [InlineData(BreadboardKind.Points400, true)]
    [InlineData(BreadboardKind.Points830, true)]
    public void Sources_placed_by_mouse_or_automatically_stay_outside_the_board_and_other_bodies(BreadboardKind kind, bool mouse)
    {
        var session = new EditorSession(Exported, new Assembly { Layout3D = { Board = kind } });
        using var live = session.Live;
        var views = session.Views;
        views.AddComponent("Resistencia_330", anchor3D: new Hole("c", 10));
        float halfWidth = kind == BreadboardKind.Points830 ? 0.0825f : 0.0415f;
        var board = new Aabb(new Vector3(-halfWidth, 0, -0.0275f), new Vector3(halfWidth, 0.0086f, 0.0275f));
        var placed = new List<Aabb>();
        for (int i = 0; i < 3; i++)
        {
            if (mouse)
            {
                session.BeginPlace("Fuente_12V_5A");
                var ray = StudentTestSupport.Over(session.Board, new Hole("c", 15));
                session.MoveCursor(ray);
                for (int turn = 0; turn < i; turn++) session.Rotate();
                Assert.NotNull(session.Ghost);
                Assert.False(OverlapsFloor(board, AutoPlace3D.BoxOf(Exported.Get("Fuente_12V_5A"), session.Ghost!)!.Value));
                session.Click(ray);
            }
            else views.AddComponent("Fuente_12V_5A", rotation3D: i * 90);
            var source = views.Circuit.Components.Last();
            var placement = views.Layout.PlacementOf(source.Reference)!;
            var box = AutoPlace3D.BoxOf(Exported.Get(source.DefinitionId), placement)!.Value;
            Assert.Null(placement.Anchor);
            Assert.Equal(i * 90, placement.RotationDegrees);
            Assert.Equal(-Breadboard.SurfaceHeight, box.Min.Y, 6);
            Assert.False(OverlapsFloor(board, box));
            Assert.All(placed, other => Assert.False(OverlapsFloor(other, box)));
            placed.Add(box);
        }
        var before = AssemblyJson.Write(views.Assembly);
        AutoPlace3D.Fill(views.Circuit, views.Layout, Exported);
        Assert.Equal(before, AssemblyJson.Write(views.Assembly));
        views.Undo();
        views.Redo();
        Assert.Equal(before, AssemblyJson.Write(views.Assembly));
    }

    private static bool OverlapsFloor(Aabb a, Aabb b) =>
        a.Min.X < b.Max.X && b.Min.X < a.Max.X && a.Min.Z < b.Max.Z && b.Min.Z < a.Max.Z;

    [Fact]
    public void A_loose_module_with_an_offset_origin_rests_by_its_base_outside_the_board()
    {
        var module = Exported.Get("FC-51") with { Footprint = null };
        var catalog = Exported with { Components = [module, .. Exported.Components.Where(d => d.Id != module.Id)] };
        var views = new CircuitViews(catalog);
        views.AddComponent("Fuente_12V_5A");
        string reference = views.AddComponent(module.Id, anchor3D: new Hole("c", 10));
        var placement = views.Layout.PlacementOf(reference)!;
        var box = AutoPlace3D.BoxOf(module, placement)!.Value;
        Assert.Null(placement.Anchor);
        Assert.Equal(-Breadboard.SurfaceHeight, box.Min.Y, 6);
        Assert.False(OverlapsFloor(Exported.Get("Protoboard_830").Bounds!.Value, box));
        Assert.False(OverlapsFloor(AutoPlace3D.BoxOf(catalog.Get("Fuente_12V_5A"), views.Layout.Placements[0])!.Value, box));
    }

    private static ComponentCatalog ResistorCatalog(bool vertical10k = false)
    {
        var original = TestCatalog.Create();
        var resistor = original.Get("resistencia_330");
        var vertical = resistor with { Id = "resistencia_330_vertical", Footprint = new(Breadboard.Pitch, [new("1", 0, 0), new("2", 1, 0)]) };
        var ldr = vertical with { Id = "LDR_GL5516", Electrical = resistor.Electrical with { Value = 10_000 } };
        var ntc = ldr with { Id = "Termistor_NTC_MF52" };
        var fixed10k = (vertical10k ? vertical : resistor) with { Id = vertical10k ? "resistencia_10k_vertical" : "resistencia_10k", Electrical = ldr.Electrical };
        return original with { Components = [ldr, ntc, vertical, .. original.Components, fixed10k] };
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Ten_k_on_a_vertical_resistor_uses_a_fixed_resistor_and_preserves_connections_and_undo(bool vertical10k)
    {
        var catalog = ResistorCatalog(vertical10k);
        var views = new CircuitViews(catalog);
        var source = views.AddComponent("fuente_dc");
        var r = views.AddComponent("resistencia_330_vertical", anchor3D: new Hole("c", 20), rotation3D: 180);
        views.SetLegSpan(r, 3);
        var wire = views.Connect(new(r, "2"), new(source, "+"));
        var before = AssemblyJson.Write(views.Assembly);
        var holes = AutoPlace3D.PinHoles(views.Layout.NewBoard(), views.Layout.PlacementOf(r)!, views.Circuit, catalog).ToArray();
        Assert.True(views.SetValue(r, 10_000));
        Assert.Equal(vertical10k ? "resistencia_10k_vertical" : "resistencia_10k", views.Circuit.Component(r).DefinitionId);
        Assert.Equal(holes, AutoPlace3D.PinHoles(views.Layout.NewBoard(), views.Layout.PlacementOf(r)!, views.Circuit, catalog));
        Assert.True(AutoPlace3D.Nets(views.Circuit, views.Layout, catalog).Connected(wire.A, wire.B));
        views.Undo();
        Assert.Equal(before, AssemblyJson.Write(views.Assembly));
        Assert.DoesNotContain(catalog.Compatible(catalog.Get("resistencia_330_vertical")), d => d.Id is "LDR_GL5516" or "Termistor_NTC_MF52");
        Assert.False(views.ReplaceDefinition(r, "LDR_GL5516"));
        Assert.Equal(before, AssemblyJson.Write(views.Assembly));
        Assert.Null(ResistorBands.Of(catalog.Get("LDR_GL5516"), null));
        Assert.Null(ResistorBands.Of(catalog.Get("Termistor_NTC_MF52"), null));
    }

    [Fact]
    public void Warning_fix_uses_a_fixed_resistor_even_when_sensors_have_the_most_common_footprint()
    {
        var views = new CircuitViews(ResistorCatalog());
        string led = views.AddComponent("led_5mm_rojo");
        string source = views.AddComponent("fuente_dc", value: 12);
        views.Connect(new(source, "+"), new(led, "A"));
        views.Connect(new(source, "-"), new(led, "K"));
        Assert.Null(WarningFixes.Apply(views, new("LED_SIN_RESISTENCIA", led, "", Severity.Error)));
        var resistor = Assert.Single(views.Circuit.Components, c => c.Reference != led && c.Reference != source);
        Assert.True(views.Catalog.Get(resistor.DefinitionId).IsFixedResistor);
        Assert.Equal(560, resistor.Value);
    }

    [Theory]
    [InlineData(0.045, "45,00 mA")]
    [InlineData(1, "1,00 A")]
    [InlineData(1.001, "más de 1 A")]
    [InlineData(180564540, "más de 1 A")]
    public void Burn_message_bounds_the_ideal_current_but_keeps_limits_and_the_recommendation(double amps, string text)
    {
        var burn = new LedBurn(amps, 0.02, 12, 560);
        Assert.Equal($"D1 se quemó: {text} con un máximo de 20,00 mA; le falta la resistencia en serie (pon al menos 560 Ω)", burn.Message("D1"));
        Assert.Equal(amps, burn.Amps);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public void An_unconnected_fc51_does_not_prevent_the_powered_led_from_converging(bool moduleFirst, bool withResistor)
    {
        var circuit = new Circuit.Circuit();
        var module = new ComponentInstance("U1", "FC-51");
        if (moduleFirst) circuit.Components.Add(module);
        circuit.Components.Add(new("V1", "Fuente_12V_5A"));
        circuit.Components.Add(new("D1", "LED_5mm_Rojo"));
        if (!moduleFirst) circuit.Components.Add(module);
        PinRef feed = new("V1", "+V1");
        if (withResistor)
        {
            circuit.Components.Add(new("R1", "Resistencia_330", 560));
            circuit.Connect(feed, new("R1", "1"));
            feed = new("R1", "2");
        }
        circuit.Connect(feed, new("D1", "A"));
        circuit.Connect(new("D1", "K"), new("V1", "-V1"));
        Assert.Null(Exported.Get("FC-51").Electrical.Behavior);
        var simulation = CircuitAnalysis.Simulation(circuit, Exported);
        Assert.DoesNotContain("U1", simulation.Elements.Keys);
        for (int i = 0; i < 20; i++)
        {
            simulation.Simulator.Step(1e-4);
            Assert.True(simulation.Simulator.Converged, $"Paso {i}, FC-51 primero: {moduleFirst}");
        }
        Assert.Equal(0, simulation.Simulator.Voltage(simulation.Nodes.Node(new("U1", "OUT"))));
        Assert.Equal(!withResistor, Assert.IsType<Unicomp.Core.Simulation.Diode>(simulation.Elements["D1"]).Burnt);
    }
}
