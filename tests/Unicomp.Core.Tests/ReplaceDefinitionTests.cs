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
using Unicomp.Core.Schematic;
using Unicomp.Core.Serialization;
using Unicomp.Core.Sync;

namespace Unicomp.Core.Tests;

/// <summary>B12: SetValue acepta cualquier valor; si el catálogo modela ese valor exacto, la pieza cambia de modelo conservando huecos, giro y cables, en un paso de deshacer.</summary>
public class ReplaceDefinitionTests
{
    private static readonly ComponentCatalog Catalog = Build();

    [Fact]
    public void Changing_footprint_moves_the_schematic_wire_with_the_leg_and_undo_restores_it()
    {
        var views = new CircuitViews(Catalog);
        var r = views.AddComponent("resistencia_330_vertical", anchor3D: new Hole("c", 20));
        var v = views.AddComponent("fuente_dc");
        var wire = views.Connect(new PinRef(r, "2"), new PinRef(v, "+"));
        var physical = Assert.Single(views.Layout.Wires, w => w.CircuitWireId == wire.Id);
        Assert.Equal(new Hole("a", 21), physical.A.Hole);
        var before = AssemblyJson.Write(views.Assembly);

        Assert.True(views.ReplaceDefinition(r, "resistencia_1k"));

        var moved = Assert.Single(views.Layout.Wires, w => w.CircuitWireId == wire.Id);
        Assert.Equal(physical.Id, moved.Id);
        Assert.Equal(new Hole("a", 24), moved.A.Hole);
        Assert.True(AutoPlace3D.Nets(views.Circuit, views.Layout, Catalog).Connected(wire.A, wire.B));
        Assert.Equal(views.Circuit.Wires, new[] { wire });
        views.Undo();
        Assert.Equal(before, AssemblyJson.Write(views.Assembly));
        views.Redo();
        Assert.Equal(new Hole("a", 24), Assert.Single(views.Layout.Wires).A.Hole);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_occupied_new_hole_rejects_the_entire_model_or_value_change(bool byValue)
    {
        var views = new CircuitViews(Catalog);
        var r = views.AddComponent("resistencia_330_vertical", anchor3D: new Hole("c", 20));
        var other = views.AddComponent("resistencia_330_vertical", anchor3D: new Hole("c", 24));
        var v = views.AddComponent("fuente_dc");
        views.Connect(new PinRef(r, "2"), new PinRef(v, "+"));
        views.Connect(new PinRef(other, "1"), new PinRef(v, "-"));
        views.SetNotes(r, "nota");
        views.Undo();
        var before = AssemblyJson.Write(views.Assembly);
        var versions = (views.ElectricalVersion, views.VisualVersion);
        var label = views.History.UndoLabel;
        var redo = views.History.RedoLabel;

        Assert.False(byValue ? views.SetValue(r, 1000) : views.ReplaceDefinition(r, "resistencia_1k"));
        Assert.Equal("El hueco c24 está ocupado.", views.Notice);

        Assert.Equal(before, AssemblyJson.Write(views.Assembly));
        Assert.Equal(versions, (views.ElectricalVersion, views.VisualVersion));
        Assert.Equal(label, views.History.UndoLabel);
        Assert.Equal(redo, views.History.RedoLabel);
        Assert.False(views.Circuit.Connected(new PinRef(v, "+"), new PinRef(v, "-")));
    }

    [Fact]
    public void A_model_outside_the_board_is_rejected_with_its_reason_and_no_history_step()
    {
        var s = new EditorSession(Catalog);
        var r = s.Views.AddComponent("resistencia_330_vertical", anchor3D: new Hole("c", 62));
        var before = AssemblyJson.Write(s.Views.Assembly);
        var label = s.Views.History.UndoLabel;

        Assert.False(s.Views.ReplaceDefinition(r, "resistencia_1k"));
        s.ViewsChanged();

        Assert.Equal("No cabe: alguna pata queda fuera de la protoboard.", s.Notice);
        Assert.Equal(before, AssemblyJson.Write(s.Views.Assembly));
        Assert.Equal(label, s.Views.History.UndoLabel);
    }

    [Fact]
    public void Schematic_and_multiple_value_edits_report_a_blocked_model_without_partial_changes()
    {
        var s = new EditorSession(Catalog);
        var free = s.Views.AddComponent("resistencia_330_vertical", anchor3D: new Hole("c", 10));
        var blocked = s.Views.AddComponent("resistencia_330_vertical", anchor3D: new Hole("c", 20));
        s.Views.AddComponent("resistencia_330_vertical", anchor3D: new Hole("c", 24));
        s.ViewsChanged();
        var before = AssemblyJson.Write(s.Views.Assembly);
        var label = s.Views.History.UndoLabel;
        var version = s.Views.ElectricalVersion;

        s.Schematic.BeginEditValue(s.Views.Schematic.SymbolOf(blocked)!.Position);
        Assert.Equal("El hueco c24 está ocupado.", s.Schematic.CommitValue("1k"));
        Assert.Equal("El hueco c24 está ocupado.", s.Notice);
        Assert.False(s.Views.SetValue(new[] { free, blocked }, 1000));
        Assert.Equal(before, AssemblyJson.Write(s.Views.Assembly));
        Assert.Equal(label, s.Views.History.UndoLabel);
        Assert.Equal(version, s.Views.ElectricalVersion);
    }

    /// <summary>El catálogo de prueba más una 330 vertical (huella de 1 columna, antes de la horizontal como en la biblioteca), una 1k y dos cerámicos.</summary>
    private static ComponentCatalog Build()
    {
        var c = TestCatalog.Create();
        var r330 = c.Get("resistencia_330");
        var vertical = r330 with
        {
            Id = "resistencia_330_vertical", Name = "Resistencia 330 Ω vertical",
            Pins = [r330.Pins[0], r330.Pins[1] with { Position = new Vector3(0.00254f, 0, 0) }],
            Footprint = new(0.00254f, [new("1", 0, 0), new("2", 1, 0)]),
        };
        var r1k = r330 with { Id = "resistencia_1k", Name = "Resistencia 1 kΩ", Electrical = r330.Electrical with { Value = 1000 } };
        var c100n = r330 with { Id = "ceramico_100n", Name = "Cerámico 100 nF", ReferencePrefix = "C", Electrical = new(ElectricalModel.Capacitor, 100e-9), Symbol = new(SymbolKind.Capacitor) };
        var c10n = c100n with { Id = "ceramico_10n", Name = "Cerámico 10 nF", Electrical = new(ElectricalModel.Capacitor, 10e-9) };
        return c with { Components = [vertical, .. c.Components, r1k, c100n, c10n] };
    }

    [Fact]
    public void Typing_1k_on_a_330_from_the_schematic_swaps_to_the_modeled_1k_keeping_holes_rotation_and_wires_and_undo_restores()
    {
        var s = new EditorSession(Catalog);
        var v = s.Views.AddComponent("fuente_dc", new Point2(0, 0));
        var r = s.Views.AddComponent("resistencia_330", anchor3D: new Hole("c", 20), rotation3D: 180);
        s.Views.Connect3D(Terminal.Of(new PinRef(v, "+")), Terminal.Of(new Hole("a", 20)), "rojo");
        s.Views.Connect3D(Terminal.Of(new PinRef(r, "2")), Terminal.Of(new PinRef(v, "-")), "negro");
        s.ViewsChanged();
        var holes = AutoPlace3D.PinHoles(s.Board, s.Views.Layout.PlacementOf(r)!, Catalog.Get("resistencia_330")).ToList();
        Assert.Equal(["c20", "c16"], holes.Select(h => h.Hole.ToString()));
        var wires3D = s.Views.Layout.Wires.ToList();
        var wires = s.Views.Circuit.Wires.ToList();
        var symbol = s.Views.Schematic.SymbolOf(r)!;

        Assert.Equal("330 Ω", s.Schematic.BeginEditValue(symbol.Position));
        Assert.Equal("R1 = 1 kΩ (ahora Resistencia 1 kΩ).", s.Schematic.CommitValue("1k"));
        var c = s.Views.Circuit.Component(r);
        Assert.Equal(("resistencia_1k", (double?)null), (c.DefinitionId, c.Value));
        Assert.Equal("valor de R1", s.Views.History.UndoLabel);
        var p = s.Views.Layout.PlacementOf(r)!;
        Assert.Equal((new Hole("c", 20), 180f), (p.Anchor, p.RotationDegrees));
        Assert.Equal(holes, AutoPlace3D.PinHoles(s.Board, p, Catalog.Get("resistencia_1k")));
        Assert.Equal(wires3D, s.Views.Layout.Wires);
        Assert.Equal(wires, s.Views.Circuit.Wires);
        Assert.Equal(symbol, s.Views.Schematic.SymbolOf(r));
        Assert.Equal("1 kΩ", SymbolShapes.ValueText(Catalog.Get(c.DefinitionId), c.Value));

        s.Undo();
        Assert.Equal("resistencia_330", s.Views.Circuit.Component(r).DefinitionId);
        Assert.Equal(wires3D, s.Views.Layout.Wires);
        s.Redo();
        Assert.Equal("resistencia_1k", s.Views.Circuit.Component(r).DefinitionId);
        // Un valor sin modelo desde el esquema no cambia la pieza.
        s.Schematic.BeginEditValue(symbol.Position);
        Assert.Equal("R1 = 470 Ω.", s.Schematic.CommitValue("470"));
        Assert.Equal(("resistencia_1k", 470.0), (s.Views.Circuit.Component(r).DefinitionId, s.Views.Circuit.Component(r).Value));
    }

    [Fact]
    public void A_value_without_model_keeps_the_piece_and_changes_the_bands()
    {
        var views = new CircuitViews(Catalog);
        var r = views.AddComponent("resistencia_330", anchor3D: new Hole("c", 20));
        views.SetValue(r, 470);
        var c = views.Circuit.Component(r);
        Assert.Equal(("resistencia_330", 470.0), (c.DefinitionId, c.Value));
        Assert.Equal([BandColor.Yellow, BandColor.Violet, BandColor.Brown, BandColor.Gold], ResistorBands.FromValue(c.Value!.Value));
        Assert.NotEqual(ResistorBands.FromValue(330), ResistorBands.FromValue(c.Value!.Value));
        Assert.Equal("470 Ω", SymbolShapes.ValueText(Catalog.Get(c.DefinitionId), c.Value));
        // Volver al valor de fábrica deja la pieza del catálogo sin valor propio; null también.
        views.SetValue(r, 330);
        Assert.Equal(("resistencia_330", (double?)null), (views.Circuit.Component(r).DefinitionId, views.Circuit.Component(r).Value));
        views.SetValue(r, 470);
        views.SetValue(r, null);
        Assert.Null(views.Circuit.Component(r).Value);
    }

    [Fact]
    public void A_capacitance_the_catalog_lacks_stays_on_the_ceramic_and_a_modeled_one_swaps()
    {
        var views = new CircuitViews(Catalog);
        var c = views.AddComponent("ceramico_100n", new Point2(0, 0));
        Assert.True(UnitValue.TryParse("2,2 µF", out var farads));
        views.SetValue(c, farads);
        Assert.Equal(("ceramico_100n", farads), (views.Circuit.Component(c).DefinitionId, views.Circuit.Component(c).Value));
        Assert.Equal("2,2 µF", SymbolShapes.ValueText(Catalog.Get("ceramico_100n"), farads));
        Assert.True(UnitValue.TryParse("10n", out farads));
        views.SetValue(c, farads);
        Assert.Equal(("ceramico_10n", (double?)null), (views.Circuit.Component(c).DefinitionId, views.Circuit.Component(c).Value));
        views.Undo();
        Assert.Equal("ceramico_100n", views.Circuit.Component(c).DefinitionId);
        Assert.Equal(2.2e-6, views.Circuit.Component(c).Value!.Value, 12);
    }

    [Fact]
    public void FindByValue_prefers_the_same_piece_then_the_same_footprint_and_ReplaceDefinition_refuses_missing_pins()
    {
        var r330 = Catalog.Get("resistencia_330");
        Assert.Same(r330, Catalog.FindByValue(r330, 330));
        Assert.Same(r330, Catalog.FindByValue(r330, 330 * (1 + 1e-7)));
        // La vertical va antes en el catálogo, pero la 1k horizontal vuelve a la 330 horizontal.
        Assert.Equal("resistencia_330", Catalog.FindByValue(Catalog.Get("resistencia_1k"), 330)!.Id);
        Assert.Equal("resistencia_330_vertical", Catalog.FindByValue(Catalog.Get("resistencia_330_vertical"), 330)!.Id);
        Assert.Equal("resistencia_1k", Catalog.FindByValue(Catalog.Get("resistencia_330_vertical"), 1000)!.Id);
        Assert.Null(Catalog.FindByValue(r330, 470));
        Assert.Null(Catalog.FindByValue(Catalog.Get("ceramico_100n"), 330));
        Assert.Null(Catalog.FindByValue(Catalog.Get("potenciometro_10k"), 1000));

        var views = new CircuitViews(Catalog);
        var led = views.AddComponent("led_5mm_rojo", anchor3D: new Hole("c", 10));
        var r = views.AddComponent("resistencia_330", anchor3D: new Hole("c", 20));
        views.Connect3D(Terminal.Of(new PinRef(led, "A")), Terminal.Of(new PinRef(r, "1")), "rojo");
        var label = views.History.UndoLabel;
        Assert.Throws<ArgumentException>(() => views.ReplaceDefinition(led, "resistencia_1k"));
        Assert.Equal(("led_5mm_rojo", label), (views.Circuit.Component(led).DefinitionId, views.History.UndoLabel));

        // Cambio explícito de modelo a la huella de 1 columna: mismo ancla, el pin 2 pasa a c21 y el cable del pin 1 sigue en él.
        views.ReplaceDefinition(r, "resistencia_330_vertical");
        Assert.Equal("modelo de R1", views.History.UndoLabel);
        var p = views.Layout.PlacementOf(r)!;
        Assert.Equal(["c20", "c21"], AutoPlace3D.PinHoles(views.Layout.NewBoard(), p, Catalog.Get("resistencia_330_vertical")).Select(h => h.Hole.ToString()));
        Assert.Contains(views.Layout.Wires, w => w.B == Terminal.Of(new PinRef(r, "1")));
        views.Undo();
        Assert.Equal("resistencia_330", views.Circuit.Component(r).DefinitionId);
    }

    [Fact]
    public void Several_pieces_at_once_swap_each_in_one_step()
    {
        var views = new CircuitViews(Catalog);
        string[] refs = [views.AddComponent("resistencia_330", anchor3D: new Hole("c", 20)), views.AddComponent("resistencia_330_vertical", anchor3D: new Hole("c", 30))];
        views.SetValue(refs, 1000);
        Assert.All(refs, r => Assert.Equal(("resistencia_1k", (double?)null), (views.Circuit.Component(r).DefinitionId, views.Circuit.Component(r).Value)));
        Assert.Equal("valor de 2 piezas", views.History.UndoLabel);
        views.Undo();
        Assert.Equal(["resistencia_330", "resistencia_330_vertical"], refs.Select(r => views.Circuit.Component(r).DefinitionId));
    }
}
