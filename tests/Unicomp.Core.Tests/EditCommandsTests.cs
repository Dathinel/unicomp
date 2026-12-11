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
using Unicomp.Core.Nets;
using Unicomp.Core.Serialization;
using Unicomp.Core.Sync;

namespace Unicomp.Core.Tests;

/// <summary>Core de edición (B5): etiqueta y agrupación en EditHistory, comandos Set* con deshacer, bandas, convención de colores y montaje.json v2.</summary>
public class EditCommandsTests
{
    [Fact]
    public void Measurements_follow_a_renamed_part_and_leave_with_a_deleted_one()
    {
        var views = new CircuitViews(TestCatalog.Create());
        var r = views.AddComponent("resistencia_330", anchor3D: new Hole("c", 10));
        var when = new DateTime(2026, 11, 1, 10, 30, 0);
        views.AddMeasurement(new NotedMeasurement(Terminal.Of(new PinRef(r, "1")), Terminal.Of(new Hole("a", 24)), new Measurement(4.9, null, null), "caída en R1", when));
        views.AddMeasurement(new NotedMeasurement(Terminal.Of(new Hole("a", 20)), Terminal.Of(new Hole("a", 24)), new Measurement(null, 0.01, null)));

        Assert.True(views.SetReference(r, "R7"));
        Assert.Equal(new PinRef("R7", "1"), views.Assembly.Measurements[0].A.Pin);
        Assert.Equal((when, "caída en R1"), (views.Assembly.Measurements[0].Time, views.Assembly.Measurements[0].Note));

        views.RemoveComponent("R7");
        Assert.Null(Assert.Single(views.Assembly.Measurements).A.Pin);
        views.Undo();
        Assert.Equal(2, views.Assembly.Measurements.Count);
        Assert.Equal("R7", views.Assembly.Measurements[0].A.Pin!.Value.Component);
    }

    [Fact]
    public void History_labels_each_step_and_a_group_undoes_as_one()
    {
        var h = new EditHistory();
        var log = new List<string>();
        h.Execute("colocar R1", () => log.Add("+R1"), () => log.Add("-R1"));
        Assert.Equal("colocar R1", h.UndoLabel);
        Assert.Null(h.RedoLabel);
        h.Group("valor de 2 piezas", () =>
        {
            h.Execute("valor de R1", () => log.Add("v1"), () => log.Add("~v1"));
            h.Execute("valor de R2", () => log.Add("v2"), () => log.Add("~v2"));
        });
        Assert.Equal("valor de 2 piezas", h.UndoLabel);
        h.Undo();
        Assert.Equal(["+R1", "v1", "v2", "~v2", "~v1"], log);
        Assert.Equal("colocar R1", h.UndoLabel);
        Assert.Equal("valor de 2 piezas", h.RedoLabel);
        h.Redo();
        Assert.Equal(["+R1", "v1", "v2", "~v2", "~v1", "v1", "v2"], log);
        // Un grupo que falla a medias revierte lo aplicado y no deja paso.
        Assert.Throws<InvalidOperationException>(() => h.Group("roto", () =>
        {
            h.Execute("a", () => log.Add("a"), () => log.Add("~a"));
            throw new InvalidOperationException();
        }));
        Assert.Equal("~a", log[^1]);
        Assert.Equal("valor de 2 piezas", h.UndoLabel);
        // Un grupo vacío no deja paso.
        h.Group("nada", () => { });
        Assert.Equal("valor de 2 piezas", h.UndoLabel);
    }

    [Fact]
    public void Each_set_command_is_one_labeled_undo_step()
    {
        var views = new CircuitViews(TestCatalog.Create());
        var v = views.AddComponent("fuente_dc", new Point2(0, 0));
        var r = views.AddComponent("resistencia_330", anchor3D: new Hole("c", 20));
        Assert.Equal("colocar R1", views.History.UndoLabel);
        views.Connect3D(Terminal.Of(new PinRef(v, "+")), Terminal.Of(new Hole("a", 20)), "rojo");
        var wire = views.Layout.Wires.Single(w => w.Color == "rojo").Id;

        views.SetValue(r, 4700);
        Assert.Equal("valor de R1", views.History.UndoLabel);
        views.SetNotes(r, "  limita la corriente ");
        Assert.Equal("limita la corriente", views.Circuit.Component(r).Notes);
        Assert.Equal("notas de R1", views.History.UndoLabel);
        views.SetWireColor(wire, "amarillo");
        Assert.Equal("amarillo", views.Layout.Wires.Single(w => w.Id == wire).Color);
        views.SetName("Lab 1");
        views.SetInfo(student: "Ana", subject: "Electrónica");
        views.SetInfo(notes: "primer montaje");
        Assert.Equal(("Ana", "Electrónica", "primer montaje"), (views.Assembly.Student, views.Assembly.Subject, views.Assembly.Notes));
        views.AddMeasurement(new NotedMeasurement(Terminal.Of(new Hole("a", 20)), Terminal.Of(new Hole("a", 24)), new Measurement(4.9, null, null), "caída en R1"));
        Assert.Equal("anotar medida", views.History.UndoLabel);

        Assert.False(views.SetReference(r, " "));
        Assert.False(views.SetReference(r, v));
        Assert.False(views.SetReference(r, r));
        Assert.True(views.SetReference(r, "R7"));
        Assert.Equal("renombrar R1 a R7", views.History.UndoLabel);
        Assert.Equal("R7", views.Circuit.Components[1].Reference);
        Assert.Contains(views.Circuit.Wires, w => w.B.Component == "R7" || w.A.Component == "R7");
        Assert.NotNull(views.Layout.PlacementOf("R7"));
        Assert.NotNull(views.Schematic.SymbolOf("R7"));
        Assert.DoesNotContain("R1", views.Circuit.Wires.SelectMany(w => new[] { w.A.Component, w.B.Component }));

        // Cada comando se deshace solo, en orden inverso, y vuelve con rehacer.
        views.Undo();
        Assert.NotNull(views.Circuit.Component(r));
        views.Undo();
        Assert.Empty(views.Assembly.Measurements);
        views.Undo();
        Assert.Equal("", views.Assembly.Notes);
        Assert.Equal("Ana", views.Assembly.Student);
        views.Undo();
        views.Undo();
        Assert.Equal("", views.Circuit.Name);
        views.Undo();
        Assert.Equal("rojo", views.Layout.Wires.Single(w => w.Id == wire).Color);
        views.Undo();
        Assert.Null(views.Circuit.Component(r).Notes);
        views.Undo();
        Assert.Null(views.Circuit.Component(r).Value);
        views.Redo();
        Assert.Equal(4700, views.Circuit.Component(r).Value);
        Assert.Equal("valor de R1", views.History.UndoLabel);
    }

    [Fact]
    public void Changing_three_resistors_at_once_is_one_step()
    {
        var views = new CircuitViews(TestCatalog.Create());
        string[] refs = [views.AddComponent("resistencia_330"), views.AddComponent("resistencia_330"), views.AddComponent("resistencia_330")];
        views.SetValue(refs, 4700);
        Assert.All(refs, r => Assert.Equal(4700, views.Circuit.Component(r).Value));
        Assert.Equal("valor de 3 piezas", views.History.UndoLabel);
        views.Undo();
        Assert.All(refs, r => Assert.Null(views.Circuit.Component(r).Value));
        Assert.Equal("colocar R3", views.History.UndoLabel);
        views.RemoveComponents(refs);
        Assert.Empty(views.Circuit.Components);
        Assert.Equal("quitar 3 piezas", views.History.UndoLabel);
        views.Undo();
        Assert.Equal(3, views.Circuit.Components.Count);
    }

    [Fact]
    public void Resistor_bands_follow_the_four_band_code()
    {
        Assert.Equal([BandColor.Yellow, BandColor.Violet, BandColor.Red, BandColor.Gold], ResistorBands.FromValue(4700));
        Assert.Equal([BandColor.Orange, BandColor.Orange, BandColor.Brown, BandColor.Gold], ResistorBands.FromValue(330));
        Assert.Equal([BandColor.Brown, BandColor.Black, BandColor.Black, BandColor.Gold], ResistorBands.FromValue(10));
        Assert.Equal([BandColor.Brown, BandColor.Black, BandColor.Red, BandColor.Gold], ResistorBands.FromValue(1000));
        Assert.Equal([BandColor.Brown, BandColor.Black, BandColor.Gold, BandColor.Gold], ResistorBands.FromValue(1));
        Assert.Equal([BandColor.Yellow, BandColor.Violet, BandColor.Silver, BandColor.Gold], ResistorBands.FromValue(0.47));
        Assert.Equal([BandColor.Brown, BandColor.Black, BandColor.Green, BandColor.Gold], ResistorBands.FromValue(1e6));
        Assert.Null(ResistorBands.FromValue(0));
        Assert.Null(ResistorBands.FromValue(0.01));
        Assert.Equal("violeta", ResistorBands.Name(BandColor.Violet));
    }

    [Fact]
    public void Resistor_bands_follow_the_five_band_code_of_metal_film()
    {
        // Película metálica al 1 %: tres cifras, multiplicador y tolerancia marrón (los de la estación meteorológica).
        Assert.Equal([BandColor.Green, BandColor.Blue, BandColor.Black, BandColor.Brown, BandColor.Brown], ResistorBands.FromValue(5600, fiveBand: true));
        Assert.Equal([BandColor.White, BandColor.Brown, BandColor.Black, BandColor.Black, BandColor.Brown], ResistorBands.FromValue(910, true));
        Assert.Equal([BandColor.Brown, BandColor.Black, BandColor.Black, BandColor.Yellow, BandColor.Brown], ResistorBands.FromValue(1e6, true));
        Assert.Equal([BandColor.Brown, BandColor.Black, BandColor.Black, BandColor.Gold, BandColor.Brown], ResistorBands.FromValue(10, true));
        Assert.Equal([BandColor.Brown, BandColor.Black, BandColor.Black, BandColor.Black, BandColor.Brown], ResistorBands.FromValue(100, true));
        Assert.Equal([BandColor.Yellow, BandColor.Violet, BandColor.Black, BandColor.Brown, BandColor.Brown], ResistorBands.FromValue(4700, true));
        Assert.Equal([BandColor.Red, BandColor.Black, BandColor.Black, BandColor.Red, BandColor.Brown], ResistorBands.FromValue(20000, true));
        Assert.Null(ResistorBands.FromValue(0.47, true));
        var catalog = TestCatalog.Create();
        Assert.Equal([BandColor.Orange, BandColor.Orange, BandColor.Black, BandColor.Black, BandColor.Brown], ResistorBands.Of(catalog.Get("resistencia_330"), null, fiveBand: true));
    }

    [Fact]
    public void Wire_color_policy_suggests_by_net_and_warns_on_red_to_ground()
    {
        Assert.Equal("rojo", WireColorPolicy.Suggest([PinRole.PowerOut, PinRole.Passive]));
        Assert.Equal("negro", WireColorPolicy.Suggest([PinRole.Ground, PinRole.Cathode]));
        Assert.Null(WireColorPolicy.Suggest([PinRole.Passive, PinRole.Anode]));
        Assert.Null(WireColorPolicy.Suggest([PinRole.Ground, PinRole.PowerOut]));
        Assert.NotNull(WireColorPolicy.Mismatch("rojo", [PinRole.Ground]));
        Assert.Null(WireColorPolicy.Mismatch("negro", [PinRole.Ground]));
        Assert.Null(WireColorPolicy.Mismatch("rojo", [PinRole.PowerOut]));
        Assert.Null(WireColorPolicy.Mismatch(null, [PinRole.Ground]));

        // En la sesión: la fuente clavada por cable, el rojo a tierra avisa y el terminal «-» sugiere negro.
        var s = new EditorSession(TestCatalog.Create());
        var v = s.Views.AddComponent("fuente_dc");
        Assert.Equal("negro", s.SuggestedWireColor(Terminal.Of(new PinRef(v, "-"))));
        Assert.Equal("rojo", s.SuggestedWireColor(Terminal.Of(new PinRef(v, "+"))));
        Assert.Null(s.SuggestedWireColor(Terminal.Of(new Hole("a", 5))));
        s.Views.Connect3D(Terminal.Of(new PinRef(v, "-")), Terminal.Of(new Hole("top-", 3)), "negro");
        Assert.Equal("negro", s.SuggestedWireColor(Terminal.Of(new Hole("top-", 8))));
        s.Views.Connect3D(Terminal.Of(new Hole("top-", 8)), Terminal.Of(new Hole("a", 10)), "rojo");
        s.ViewsChanged();
        s.Settle();
        var warning = Assert.Single(s.Warnings, w => w.Code == WireColorPolicy.Code);
        Assert.Equal("c2", warning.ComponentId);
    }

    [Fact]
    public void Recoloring_a_ground_wire_refreshes_the_warning_on_edit_undo_and_redo()
    {
        var s = new EditorSession(TestCatalog.Create());
        var v = s.Views.AddComponent("fuente_dc");
        s.Views.Connect3D(Terminal.Of(new PinRef(v, "-")), Terminal.Of(new Hole("top-", 3)), "negro");
        s.ViewsChanged();
        s.Settle();
        Assert.DoesNotContain(s.Warnings, w => w.Code == WireColorPolicy.Code);
        var wire = Assert.Single(s.Views.Layout.Wires).Id;
        var version = s.Views.ElectricalVersion;
        s.Live.Advance(0.01);
        var snapshot = s.Live.Snapshot;

        s.Views.SetWireColor(wire, "rojo");
        s.ViewsChanged();
        s.Settle();
        Assert.Equal(wire, Assert.Single(s.Warnings, w => w.Code == WireColorPolicy.Code).ComponentId);
        Assert.Equal(version, s.Views.ElectricalVersion);
        Assert.Same(snapshot, s.Live.Snapshot);
        s.Undo();
        s.Settle();
        Assert.DoesNotContain(s.Warnings, w => w.Code == WireColorPolicy.Code);
        Assert.Same(snapshot, s.Live.Snapshot);
        s.Redo();
        s.Settle();
        Assert.Equal(wire, Assert.Single(s.Warnings, w => w.Code == WireColorPolicy.Code).ComponentId);
        Assert.Same(snapshot, s.Live.Snapshot);
    }

    [Fact]
    public void A_v1_file_loads_with_the_new_fields_at_their_defaults()
    {
        var json = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Datos", "montaje-v1.json"));
        Assert.Contains("\"version\": 1", json, StringComparison.Ordinal);
        var a = AssemblyJson.Read(json);
        Assert.Equal(FormatVersion.Current, a.Version);
        Assert.Equal(("", "", ""), (a.Student, a.Subject, a.Notes));
        Assert.Null(a.GuidePath);
        Assert.Equal(0, a.GuideStep);
        Assert.Empty(a.Measurements);
        Assert.False(a.Layout3D.SplitRails);
        Assert.Equal(3, a.Circuit.Components.Count);
        Assert.Equal(470, a.Circuit.Component("R1").Value);
        Assert.Null(a.Circuit.Component("R1").Notes);
        Assert.Null(a.Circuit.Component("R1").LegSpan);
        Assert.Equal(new Hole("c", 20), a.Layout3D.PlacementOf("R1")!.Anchor);
        Assert.All(a.Layout3D.Wires, w => Assert.Equal(Layout3D.WireShape.Arc, w.Shape));
        var s = new EditorSession(TestCatalog.Create(), a);
        Assert.Equal("3 componentes · 2 cables", s.Status);
    }

    [Fact]
    public void Split_rails_and_student_data_survive_save_and_load_and_the_board_follows_undo()
    {
        var s = new EditorSession(TestCatalog.Create());
        s.Views.SetInfo("Ana", "Electrónica", "notas");
        s.Views.SetBoard(BreadboardKind.Points830, splitRails: true);
        s.ViewsChanged();
        Assert.True(s.Board.Boards[0].SplitRails);
        Assert.NotEqual(s.Board.NetOf(new Hole("top+", 3)), s.Board.NetOf(new Hole("top+", 40)));
        s.Undo();
        Assert.False(s.Board.Boards[0].SplitRails);
        s.Redo();
        using var file = new MemoryStream();
        s.Save(file, null);
        file.Position = 0;
        var back = new EditorSession(TestCatalog.Create());
        back.Load(file);
        Assert.True(back.Board.Boards[0].SplitRails);
        Assert.True(back.Views.Layout.SplitRails);
        Assert.Equal("Ana", back.Views.Assembly.Student);
        Assert.Equal(FormatVersion.Current, back.Views.Assembly.Version);
    }

    [Fact]
    public void Bands_of_a_piece_and_notes_for_several_pieces()
    {
        var catalog = TestCatalog.Create();
        Assert.Equal([BandColor.Orange, BandColor.Orange, BandColor.Brown, BandColor.Gold], ResistorBands.Of(catalog.Get("resistencia_330"), null));
        Assert.Equal([BandColor.Yellow, BandColor.Violet, BandColor.Red, BandColor.Gold], ResistorBands.Of(catalog.Get("resistencia_330"), 4700));
        Assert.Null(ResistorBands.Of(catalog.Get("led_5mm_rojo"), 2));
        Assert.True(ResistorBands.IsBandNode("Resistencia_1k_Banda2", 2));
        Assert.False(ResistorBands.IsBandNode("Resistencia_1k_Banda2", 0));
        Assert.False(ResistorBands.IsBandNode("Resistencia_1k_Cuerpo"));

        var views = new CircuitViews(catalog);
        var a = views.AddComponent("resistencia_330", anchor3D: new Hole("c", 10));
        var b = views.AddComponent("led_5mm_rojo", anchor3D: new Hole("c", 20));
        views.SetNotes([a, b], "lab 1");
        Assert.Equal("notas de 2 piezas", views.History.UndoLabel);
        Assert.All(views.Circuit.Components, c => Assert.Equal("lab 1", c.Notes));
        views.Undo();
        Assert.All(views.Circuit.Components, c => Assert.Null(c.Notes));
    }
}
