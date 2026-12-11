// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Vec3 = System.Numerics.Vector3;
using Unicomp.Core.Circuit;
using Unicomp.Core.Catalog;
using Unicomp.Core.Editor;
using Unicomp.Core.Geometry;
using Unicomp.Core.Nets;

namespace Unicomp.Core.Tests;

public class EditorSessionTests
{
    private static readonly Breadboard Board = new(BreadboardKind.Points830);

    /// <summary>Rayo vertical hacia abajo sobre un hueco (con un desvío opcional en metros).</summary>
    private static Ray Over(Hole hole, float dx = 0, float dz = 0)
    {
        var p = Board.Position(hole);
        return new Ray(new Vec3(p.X + dx, 0.2f, p.Z + dz), -Vec3.UnitY);
    }

    [Fact]
    public void Place_snaps_to_the_nearest_hole_rotates_and_commits_with_undo()
    {
        var s = new EditorSession(TestCatalog.Create());
        s.BeginPlace("resistencia_330");
        Assert.True(s.MoveCursor(Over(new Hole("c", 10), dx: 0.0008f)));
        Assert.Equal(new Hole("c", 10), s.Ghost!.Anchor);
        Assert.Empty(s.Views.Circuit.Components);
        s.Rotate();
        Assert.Equal(90, s.Ghost!.RotationDegrees);
        // Girada 90° desde c10, la segunda pata (10,16 mm hacia -z) cae en el canal: no se clava.
        s.Click(Over(new Hole("c", 10)));
        Assert.Equal(EditorMode.Place, s.Mode);
        Assert.Equal("No cabe: alguna pata queda fuera de la protoboard.", s.Notice);
        s.MoveCursor(Over(new Hole("a", 10)));
        s.Click(Over(new Hole("a", 10)));
        Assert.Equal(EditorMode.Select, s.Mode);
        Assert.Equal("R1", s.Selected);
        var placement = s.Views.Layout.PlacementOf("R1")!;
        Assert.Equal(new Hole("a", 10), placement.Anchor);
        Assert.Equal(90, placement.RotationDegrees);
        // Desde a10 la segunda pata baja cuatro filas en la misma columna: e10.
        var holes = Layout3D.AutoPlace3D.PinHoles(Board, placement, s.Views.Catalog.Get("resistencia_330")).ToDictionary(x => x.Pin, x => x.Hole);
        Assert.Equal(new Hole("a", 10), holes["1"]);
        Assert.Equal(new Hole("e", 10), holes["2"]);
        Assert.Equal("1 componente · 0 cables", s.Status);
        s.Undo();
        Assert.Empty(s.Views.Circuit.Components);
        Assert.Null(s.Selected);
        s.Redo();
        Assert.Single(s.Views.Circuit.Components);
    }

    [Fact]
    public void Tira_ocupada_por_la_misma_red_se_marca_al_cablear_y_una_libre_no()
    {
        var s = new EditorSession(TestCatalog.Create());
        s.BeginPlace("resistencia_330");
        s.MoveCursor(Over(new Hole("c", 10)));
        s.Click(Over(new Hole("c", 10)));                   // patas en c10 y c14
        s.Views.Connect3D(Terminal.Of(new Hole("e", 14)), Terminal.Of(new Hole("e", 20)));
        s.ViewsChanged();
        s.BeginWire();
        s.Click(Over(new Hole("a", 10)));                   // origen: la tira de la columna 10
        Assert.Equal(new Hole("a", 10), s.WireStart!.Value.Hole);
        s.MoveCursor(Over(new Hole("d", 10)));              // la misma tira: no vale
        Assert.True(s.HoverBlocked);
        Assert.Equal(5, s.HoverNet.Count);
        s.MoveCursor(Over(new Hole("b", 30)));              // una tira libre
        Assert.False(s.HoverBlocked);
        s.MoveCursor(Over(new Hole("b", 20)));              // otra red (la de la pata 2 por el cable e14-e20): vale
        Assert.False(s.HoverBlocked);

        // Desde la pata 2 clavada en c14, la columna 20 ya es su red por ese cable.
        s.Cancel();
        s.BeginWire();
        s.Click(Over(new Hole("c", 14)));
        Assert.Equal(new PinRef("R1", "2"), s.WireStart!.Value.Pin);
        s.MoveCursor(Over(new Hole("a", 20)));
        Assert.True(s.HoverBlocked);
        s.MoveCursor(Over(new Hole("a", 10)));
        Assert.False(s.HoverBlocked);
    }

    [Fact]
    public void Fantasma_que_no_cabe_marca_la_tira_en_rojo()
    {
        var s = new EditorSession(TestCatalog.Create());
        s.BeginPlace("led_5mm_rojo");
        s.MoveCursor(Over(new Hole("c", 20)));
        s.Click(Over(new Hole("c", 20)));                   // K en c20, A en c21
        s.BeginPlace("resistencia_330");
        s.MoveCursor(Over(new Hole("c", 21)));              // la pata 1 caería en el hueco del ánodo
        Assert.True(s.HoverBlocked);
        Assert.Null(s.Notice);
        s.MoveCursor(Over(new Hole("a", 30)));
        Assert.False(s.HoverBlocked);
        s.MoveCursor(Over(new Hole("a", 62)));              // la pata 2 quedaría fuera (columna 66)
        Assert.True(s.HoverBlocked);
    }

    [Fact]
    public void Clic_en_el_icono_de_aviso_selecciona_la_pieza()
    {
        var s = new EditorSession(TestCatalog.Create());
        s.BeginPlace("led_5mm_rojo");
        s.MoveCursor(Over(new Hole("c", 20)));
        s.Click(Over(new Hole("c", 20)));
        var supply = s.Views.AddComponent("fuente_dc");
        s.Views.Connect3D(Terminal.Of(new PinRef(supply, "+")), Terminal.Of(new Hole("a", 21)));
        s.Views.Connect3D(Terminal.Of(new PinRef(supply, "-")), Terminal.Of(new Hole("a", 20)));
        s.ViewsChanged();
        s.Settle();
        var icon = Assert.Single(s.WarningIcons());
        Assert.Equal(Warnings.Severity.Error, icon.Severity);
        s.Click(Over(new Hole("b", 50)));
        Assert.Null(s.Selected);
        // El icono flota 6 mm sobre la caja del LED: el rayo que lo toca no toca la pieza.
        var ray = new Ray(icon.Position + Vec3.UnitZ * 0.1f, -Vec3.UnitZ);
        Assert.Null(s.Pick(ray));
        s.Click(ray);
        Assert.Equal("LED1", s.Selected);
        Assert.Equal(["LED1"], s.Selection);
    }

    [Fact]
    public void Right_click_selects_a_switch_without_toggling_it()
    {
        var s = new EditorSession(TestCatalog.Create());
        s.BeginPlace("pulsador");
        s.MoveCursor(Over(new Hole("e", 20)));
        s.Click(Over(new Hole("e", 20)));
        var button = s.Views.Circuit.Components.Single().Reference;
        s.SelectAt(Over(new Hole("b", 50)));
        Assert.Null(s.Selected);
        s.SelectAt(Over(new Hole("e", 20)));
        Assert.Equal(button, s.Selected);
        Assert.False(s.Views.Circuit.Component(button).Closed);
        Assert.Equal(EditorMode.Select, s.Mode);
    }

    [Fact]
    public void Select_by_ray_then_delete()
    {
        var s = new EditorSession(TestCatalog.Create());
        s.BeginPlace("led_5mm_rojo");
        s.MoveCursor(Over(new Hole("b", 20)));
        s.Click(Over(new Hole("b", 20)));
        s.Click(Over(new Hole("b", 50)));
        Assert.Null(s.Selected);
        s.Click(Over(new Hole("b", 20)));
        Assert.Equal("LED1", s.Selected);
        Assert.Contains(s.Instances(), i => i.Reference == "LED1" && i.Selected);
        s.DeleteSelected();
        Assert.Empty(s.Views.Circuit.Components);
        Assert.Empty(s.Instances());
    }

    [Fact]
    public void Clear_empties_the_assembly_and_the_guide_and_counts_from_zero()
    {
        var s = new EditorSession(TestCatalog.Create());
        Assert.Equal("0 componentes · 0 cables", s.Status);
        s.BeginPlace("led_5mm_rojo");
        s.MoveCursor(Over(new Hole("b", 20)));
        s.Click(Over(new Hole("b", 20)));
        s.OpenGuide(new Guides.Guide { Title = "g", Steps = [new Guides.GuideStep(Guides.GuideStepKind.Place, "led", DefinitionId: "led_5mm_rojo")] });
        s.Clear();
        Assert.Empty(s.Views.Circuit.Components);
        Assert.Null(s.Guide);
        Assert.Null(s.Selected);
        Assert.False(s.Views.History.CanUndo);
        Assert.Equal("0 componentes · 0 cables", s.Status);
    }

    [Fact]
    public void Wire_mode_joins_two_holes_and_highlights_the_net()
    {
        var s = new EditorSession(TestCatalog.Create());
        s.BeginPlace("resistencia_330");
        s.MoveCursor(Over(new Hole("c", 10)));
        s.Click(Over(new Hole("c", 10)));
        s.BeginPlace("led_5mm_rojo");
        s.MoveCursor(Over(new Hole("c", 30)));
        s.Click(Over(new Hole("c", 30)));
        s.BeginWire();
        s.WireColor = "amarillo";
        s.Click(Over(new Hole("a", 14)));
        Assert.NotNull(s.WireStart);
        s.Click(Over(new Hole("a", 31)));
        Assert.Null(s.WireStart);
        var wire = Assert.Single(s.Views.Layout.Wires);
        Assert.Equal("amarillo", wire.Color);
        var route = Assert.Single(s.Wires());
        Assert.InRange(route.Route.Length, 0.04f, 0.2f);
        // R1.2 (columna 14) y LED1.A (columna 31) quedan en la misma red lógica.
        Assert.True(s.Views.Circuit.Connected(new("R1", "2"), new("LED1", "A")));
        s.MoveCursor(Over(new Hole("e", 14)));
        Assert.Equal(new Hole("e", 14), s.HoverHole);
        Assert.Equal(10, s.HoverNet.Count);
        Assert.Contains(new Hole("b", 31), s.HoverNet);
        Assert.Equal("2 componentes · 1 cable", s.Status);
        Assert.Equal(4, s.PinLabels().Count());
    }

    [Fact]
    public void Save_and_load_round_trip_keeps_the_assembly_and_thumbnail()
    {
        var s = new EditorSession(TestCatalog.Create());
        s.BeginPlace("resistencia_330");
        s.MoveCursor(Over(new Hole("c", 10)));
        s.Click(Over(new Hole("c", 10)));
        using var file = new MemoryStream();
        s.Save(file, [1, 2, 3]);
        file.Position = 0;
        using (var zip = new System.IO.Compression.ZipArchive(file, System.IO.Compression.ZipArchiveMode.Read, true))
        {
            Assert.NotNull(zip.GetEntry("montaje.json"));
            Assert.Equal(3, zip.GetEntry("miniatura.png")!.Length);
        }
        file.Position = 0;
        var other = new EditorSession(TestCatalog.Create());
        other.Load(file);
        Assert.Equal(new Hole("c", 10), other.Views.Layout.PlacementOf("R1")!.Anchor);
        Assert.Equal(EditorMode.Select, other.Mode);
    }

    [Fact]
    public void Loading_an_assembly_with_another_breadboard_replaces_the_board()
    {
        var small = new Serialization.Assembly();
        small.Layout3D.Board = BreadboardKind.Points400;
        using var file = new MemoryStream();
        new EditorSession(TestCatalog.Create(), small).Save(file, null);
        file.Position = 0;
        var s = new EditorSession(TestCatalog.Create());
        Assert.Equal(BreadboardKind.Points830, s.Board.Boards[0].Kind);
        s.Load(file);
        Assert.Equal(BreadboardKind.Points400, s.Board.Boards[0].Kind);
        Assert.False(s.Board.IsValid(new Hole("a", 40)));
    }

    [Fact]
    public void Bounds_come_from_blender_box_and_anchor_pin_plugs_into_hole()
    {
        var def = new ComponentDefinition("Resistencia_330", "Resistencia 330", "basicos", "R",
            [new("1", PinKind.Leg, new(-0.00508f, -0.008f, 0), new(0, -1, 0)), new("2", PinKind.Leg, new(0.00508f, -0.008f, 0), new(0, -1, 0))],
            new ElectricalSpec(ElectricalModel.Resistor, 330), new SymbolDefinition(SymbolKind.Resistor),
            new Footprint(Breadboard.Pitch, [new("1", 0, 0), new("2", 4, 0)]))
        { SizeMm = [11.2f, 2.5f, 12.3f], MinMm = [-5.6f, -1.3f, -8.0f] };
        Assert.Equal(-0.0056f, def.Bounds!.Value.Min.X, 1e-6f);
        Assert.Equal(-0.008f, def.Bounds!.Value.Min.Y, 1e-6f);
        Assert.Equal(-0.0012f, def.Bounds!.Value.Min.Z, 1e-6f);
        Assert.Equal(0.0043f, def.Bounds!.Value.Max.Y, 1e-6f);
        Assert.Equal(0.0013f, def.Bounds!.Value.Max.Z, 1e-6f);
        // Al clavar, la pata 1 queda en el hueco y entra hasta dejar el asiento (el origen, sin asiento_mm) a 2 mm de la protoboard.
        var placed = Layout3D.AutoPlace3D.PlacementAt(Board, def, "R1", new Hole("c", 10), 0);
        var pin1 = Layout3D.AutoPlace3D.PinPosition(placed, def.Pin("1")).Position;
        Assert.Equal(Board.Position(new Hole("c", 10)).X, pin1.X, 1e-5f);
        Assert.Equal(-(0.008f - Layout3D.AutoPlace3D.BodyClearance), pin1.Y, 1e-5f);
        // Pata más corta que el margen: no entra más de su largo y la punta queda en la superficie.
        var stub = def with { Pins = [new("1", PinKind.Leg, new(-0.00508f, -0.001f, 0), new(0, -1, 0)), new("2", PinKind.Leg, new(0.00508f, -0.001f, 0), new(0, -1, 0))] };
        Assert.Equal(0.001f, Layout3D.AutoPlace3D.PlacementAt(Board, stub, "R1", new Hole("c", 10), 0).Position.Y, 1e-6f);

        // Sin huella se apoya sobre el hueco por la base de su caja.
        var module = new ComponentDefinition("FC-51", "FC-51", "sensores", "S",
            [new("OUT", PinKind.Male, new(0.0232f, 0.00287f, 0.00254f), new(1, 0, 0))],
            new ElectricalSpec(ElectricalModel.None), new SymbolDefinition(SymbolKind.Module))
        { SizeMm = [39.2f, 14.0f, 10.4f], MinMm = [-16.0f, -7.0f, -2.5f] };
        Assert.Equal(0.0025f, Layout3D.AutoPlace3D.PlacementAt(Board, module, "S1", new Hole("c", 10), 0).Position.Y, 1e-5f);
    }

    [Fact]
    public void Ctrl_click_and_select_all_build_a_multiselection_deleted_in_one_step()
    {
        var s = new EditorSession(TestCatalog.Create());
        foreach (var column in new[] { 10, 20, 30 })
        {
            s.BeginPlace("resistencia_330");
            s.MoveCursor(Over(new Hole("c", column)));
            s.Click(Over(new Hole("c", column)));
        }
        Assert.Equal(["R3"], s.Selection);
        s.PressAt(Over(new Hole("c", 10)), new Point2(0, 0));
        Assert.True(s.ReleaseAt(Over(new Hole("c", 10)), new Point2(0, 0), extend: true));
        Assert.Equal(["R3", "R1"], s.Selection);
        Assert.Equal("R1", s.Selected);
        Assert.Equal(2, s.Instances().Count(i => i.Selected));
        s.PressAt(Over(new Hole("c", 10)), new Point2(0, 0));
        s.ReleaseAt(Over(new Hole("c", 10)), new Point2(0, 0), extend: true);
        Assert.Equal(["R3"], s.Selection);
        Assert.Equal("R3", s.Selected);
        // Ctrl+clic en el vacío no toca la selección; un clic normal vuelve a una sola pieza.
        s.PressAt(Over(new Hole("j", 60)), new Point2(0, 0));
        s.ReleaseAt(Over(new Hole("j", 60)), new Point2(0, 0), extend: true);
        Assert.Equal(["R3"], s.Selection);
        s.SelectAll();
        Assert.Equal(["R1", "R2", "R3"], s.Selection);
        s.Click(Over(new Hole("c", 20)));
        Assert.Equal(["R2"], s.Selection);
        s.SelectAll();
        s.DeleteSelected();
        Assert.Empty(s.Views.Circuit.Components);
        Assert.Equal("quitar 3 piezas", s.Views.History.UndoLabel);
        s.Undo();
        Assert.Equal(3, s.Views.Circuit.Components.Count);
        Assert.Empty(s.Selection);
        Assert.Null(s.Selected);
    }

    [Fact]
    public void Select_by_reference_own_bands_and_value_labels_for_the_inspector()
    {
        var s = new EditorSession(TestCatalog.Create());
        s.BeginPlace("resistencia_330");
        s.MoveCursor(Over(new Hole("c", 10)));
        s.Click(Over(new Hole("c", 10)));
        s.SelectReference(null);
        Assert.Null(s.Selected);
        s.SelectReference("R9");
        Assert.Null(s.Selected);
        s.SelectReference("R1");
        Assert.Equal("R1", s.Selected);
        Assert.Equal(["R1"], s.Selection);

        // Con el valor del catálogo el GLB ya trae las bandas buenas: ni bandas propias ni rótulo.
        Assert.Null(s.OwnBands("R1"));
        Assert.Empty(s.ValueLabels());
        s.Views.SetValue("R1", 390);
        s.ViewsChanged();
        Assert.Equal([BandColor.Orange, BandColor.White, BandColor.Brown, BandColor.Gold], s.OwnBands("R1"));
        var label = Assert.Single(s.ValueLabels());
        Assert.Equal(("R1", "390 Ω"), (label.Reference, label.Text));
        Assert.True(label.Position.Y > s.Views.Layout.PlacementOf("R1")!.Position.Y);
    }

    [Fact]
    public void A_wire_from_the_supply_plus_starts_red_and_from_ground_black()
    {
        var s = new EditorSession(TestCatalog.Create());
        var v = s.Views.AddComponent("fuente_dc", new Point2(0, 0));
        s.ViewsChanged();
        s.BeginWire();
        s.WireColor = "amarillo";
        s.Click(new Ray(AutoPlace3DPin(s, v, "+") + new Vec3(0, 0.1f, 0), -Vec3.UnitY));
        Assert.Equal(new PinRef(v, "+"), s.WireStart!.Value.Pin);
        Assert.Equal("rojo", s.WireColor);
        s.Cancel();
        s.BeginWire();
        s.Click(new Ray(AutoPlace3DPin(s, v, "-") + new Vec3(0, 0.1f, 0), -Vec3.UnitY));
        Assert.Equal("negro", s.WireColor);
        // Un hueco libre no manda: se queda el último color.
        s.Cancel();
        s.BeginWire();
        s.Click(Over(new Hole("c", 10)));
        Assert.Equal("negro", s.WireColor);
    }

    private static Vec3 AutoPlace3DPin(EditorSession s, string reference, string pin) => s.TerminalPosition(Terminal.Of(new PinRef(reference, pin)))!.Value;


    /// <summary>Revisión 0+A: la decisión clic/arrastre es acumulativa (y la misma que usa la cámara): orbitar desde el vacío y volver junto al origen no es un clic que deseleccione.</summary>
    [Fact]
    public void Orbiting_from_empty_space_and_returning_near_the_origin_is_not_a_click()
    {
        var s = new EditorSession(TestCatalog.Create());
        s.BeginPlace("resistencia_330");
        s.MoveCursor(Over(new Hole("a", 10)));
        s.Click(Over(new Hole("a", 10)));
        Assert.Equal("R1", s.Selected);

        var empty = Over(new Hole("j", 60));
        s.PressAt(empty, new Point2(100, 100));
        Assert.False(s.MoveTo(empty, new Point2(160, 100)));
        Assert.True(s.Gesture.Dragged);
        s.MoveTo(empty, new Point2(101, 100));
        Assert.False(s.ReleaseAt(empty, new Point2(101, 100)));
        Assert.Equal("R1", s.Selected);

        // Un clic de verdad en el vacío sí deselecciona.
        s.PressAt(empty, new Point2(100, 100));
        Assert.True(s.ReleaseAt(empty, new Point2(101, 100)));
        Assert.Null(s.Selected);
    }

    /// <summary>C1: avisos y progreso de guía llegan de un Task sobre una copia del montaje y se avisan con Analyzed; el icono pulsado queda en ClickedWarning.</summary>
    [Fact]
    public void Los_avisos_y_el_progreso_de_la_guia_llegan_de_una_tarea_aparte()
    {
        var s = new EditorSession(TestCatalog.Create());
        int analyzed = 0;
        s.Analyzed += () => Interlocked.Increment(ref analyzed);
        s.BeginPlace("led_5mm_rojo");
        s.MoveCursor(Over(new Hole("c", 20)));
        s.Click(Over(new Hole("c", 20)));
        var supply = s.Views.AddComponent("fuente_dc");
        s.Views.Connect3D(Terminal.Of(new PinRef(supply, "+")), Terminal.Of(new Hole("a", 21)));
        s.Views.Connect3D(Terminal.Of(new PinRef(supply, "-")), Terminal.Of(new Hole("a", 20)));
        s.ViewsChanged();
        s.Settle();
        Assert.Contains(s.Warnings, w => w.Code == "LED_SIN_RESISTENCIA");
        Assert.True(analyzed >= 1);
        Assert.Null(s.GuideProgress);

        s.OpenGuide(new Guides.Guide { Title = "g", Steps = [new Guides.GuideStep(Guides.GuideStepKind.Place, "led", "D1", "led_5mm_rojo")] });
        s.Settle();
        var progress = s.GuideProgress;
        Assert.NotNull(progress);
        Assert.True(progress.Complete);
        // Sin cambios no se recalcula: leerlo devuelve el mismo objeto.
        Assert.Same(progress, s.GuideProgress);

        var icon = Assert.Single(s.WarningIcons());
        s.Click(new Ray(icon.Position + Vec3.UnitZ * 0.1f, -Vec3.UnitZ));
        Assert.Equal("LED1", s.ClickedWarning);
        s.Click(Over(new Hole("b", 50)));
        Assert.Null(s.ClickedWarning);
    }

    [Fact]
    public void Selecting_a_wire_in_either_view_highlights_its_net_in_the_other()
    {
        var s = new EditorSession(TestCatalog.Create());
        var r = s.Views.AddComponent("resistencia_330", anchor3D: new Hole("c", 1));
        var led = s.Views.AddComponent("led_5mm_rojo", anchor3D: new Hole("c", 20));
        var other = s.Views.AddComponent("resistencia_330", anchor3D: new Hole("c", 40));
        s.Views.Connect3D(Terminal.Of(new PinRef(r, "2")), Terminal.Of(new PinRef(led, "A")));
        s.Views.Connect3D(Terminal.Of(new PinRef(led, "K")), Terminal.Of(new PinRef(other, "1")));
        Assert.Empty(s.HighlightedNet());
        Assert.All(s.Wires(), w => Assert.False(w.Highlighted));
        // Clic en el cable del esquema: su tubo en el 3D (y solo ese) queda resaltado.
        var logical = s.Views.Circuit.Wires.Single(w => w.A == new PinRef(r, "2") || w.B == new PinRef(r, "2"));
        var segments = s.Views.Schematic.Wires.Single(w => w.WireId == logical.Id);
        int revision = s.Revision;
        // En mitad del primer tramo: los extremos son pines y pulsar ahí empezaría un cable.
        var middle = new Point2((segments.Points[0].X + segments.Points[1].X) / 2, (segments.Points[0].Y + segments.Points[1].Y) / 2);
        s.Schematic.Press(middle);
        s.Schematic.Release(middle);
        Assert.Equal(logical.Id, s.Schematic.SelectedWire);
        // Elegir el cable no toca Views, pero el 3D tiene que repintar sus tubos: sube Revision.
        Assert.True(s.Revision > revision);
        Assert.Equal([new PinRef(led, "A"), new PinRef(r, "2")], s.HighlightedNet().OrderBy(p => p.Component));
        // El cable 3D se tendió a mano: el lógico nació de él (Reconcile), así que se busca por su terminal.
        var physical = s.Views.Layout.Wires.Single(w => w.A.Pin == new PinRef(r, "2"));
        Assert.Equal([physical.Id], s.Wires().Where(w => w.Highlighted).Select(w => w.Id));
        // Clic en el otro cable en 3D: su red se suma a la resaltada; soltar la selección del esquema deja solo esa.
        var second = s.Views.Layout.Wires.Single(w => w.Id != physical.Id);
        var mid = s.Wires().Single(w => w.Id == second.Id).Route.At(0.5f);
        s.SelectAt(new Ray(new Vec3(mid.X, 0.2f, mid.Z), -Vec3.UnitY));
        Assert.Equal(second.Id, s.SelectedWire);
        Assert.Equal(4, s.HighlightedNet().Count);
        s.Schematic.SelectReference(null);
        Assert.Equal([new PinRef(led, "K"), new PinRef(other, "1")], s.HighlightedNet().OrderBy(p => p.Component));
        Assert.Equal([second.Id], s.Wires().Where(w => w.Highlighted).Select(w => w.Id));
    }
}
