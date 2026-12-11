// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Circuit;
using Unicomp.Core.Editor;
using Unicomp.Core.Geometry;
using Unicomp.Core.Schematic;

namespace Unicomp.Core.Tests;

/// <summary>Edición del esquema en Core: selección, arrastre, cable pin a pin, vértices, valor y selección que sobrevive a deshacer y abrir.</summary>
public class SchematicSessionTests
{
    private static Point2 Pin(SchematicSession s, string reference, string pin) => s.PinEnd(new PinRef(reference, pin));

    [Fact]
    public void Selection_is_dropped_when_undo_or_load_removes_the_symbol()
    {
        var editor = new EditorSession(TestCatalog.Create());
        var s = editor.Schematic;
        var r = editor.Views.AddComponent("resistencia_330", new Point2(10, 10));
        Assert.Null(s.Press(new Point2(10, 10)));
        s.Release(new Point2(10, 10));
        Assert.Equal(r, s.SelectedReference);
        editor.Undo();
        Assert.Null(s.SelectedReference);
        Assert.False(s.RotateSelected());
        Assert.False(s.FlipSelected());
        Assert.False(s.DeleteSelected());
        editor.Redo();
        Assert.Equal(r, s.SelectedReference);
        Assert.True(s.RotateSelected());
        Assert.Equal(1, editor.Views.Schematic.SymbolOf(r)!.Rotation);
        // Abrir otro montaje sin R1 también suelta la selección y el gesto a medias.
        s.Press(new Point2(10, 10));
        using var empty = new MemoryStream();
        new EditorSession(TestCatalog.Create()).Save(empty, null);
        empty.Position = 0;
        editor.Load(empty);
        Assert.Null(s.SelectedReference);
        Assert.False(s.Move(new Point2(12, 12)));
        Assert.Null(s.Release(new Point2(12, 12)));
        Assert.Empty(editor.Views.Schematic.Symbols);
    }

    [Fact]
    public void Dragging_a_symbol_moves_it_in_one_undo_step_and_a_short_press_is_a_selection()
    {
        var editor = new EditorSession(TestCatalog.Create());
        var s = editor.Schematic;
        var r = editor.Views.AddComponent("resistencia_330", new Point2(10, 10));
        s.Press(new Point2(10.2f, 10.1f));
        Assert.Equal(SchematicDrag.Symbol, s.Drag);
        Assert.True(s.Move(new Point2(13.3f, 12.1f)));
        Assert.Equal(new Point2(3, 2), s.DragOffset);
        Assert.Equal(new Point2(13, 12), s.Placed(editor.Views.Schematic.SymbolOf(r)!).Position);
        Assert.Equal(new Point2(10, 10), editor.Views.Schematic.SymbolOf(r)!.Position);
        s.Release(new Point2(13.3f, 12.1f));
        Assert.Equal(new Point2(13, 12), editor.Views.Schematic.SymbolOf(r)!.Position);
        editor.Undo();
        Assert.Equal(new Point2(10, 10), editor.Views.Schematic.SymbolOf(r)!.Position);
        // Pulsar y soltar sin mover selecciona y no añade paso de deshacer (el rehacer sigue disponible).
        s.Press(new Point2(10, 10));
        s.Release(new Point2(10, 10));
        Assert.Equal(r, s.SelectedReference);
        Assert.True(editor.Views.History.CanRedo);
    }

    [Fact]
    public void Pin_to_pin_drag_wires_then_wire_vertex_can_be_dragged_and_wire_deleted()
    {
        var editor = new EditorSession(TestCatalog.Create());
        var s = editor.Schematic;
        var r = editor.Views.AddComponent("resistencia_330", new Point2(10, 10));
        var led = editor.Views.AddComponent("led_5mm_rojo", new Point2(20, 14));
        Assert.Contains("Cable desde", s.Press(Pin(s, r, "2")));
        s.Move(new Point2(15, 12));
        Assert.Equal(SchematicDrag.Wire, s.Drag);
        Assert.Contains("→", s.Release(Pin(s, led, "A")));
        var wire = Assert.Single(editor.Views.Schematic.Wires);
        Assert.True(editor.Views.Circuit.Connected(new PinRef(r, "2"), new PinRef(led, "A")));
        s.Press(wire.Points[1]);
        s.Release(wire.Points[1]);
        Assert.Equal(wire.WireId, s.SelectedWire);
        Assert.Null(s.SelectedReference);
        s.Press(wire.Points[1]);
        Assert.Equal(SchematicDrag.Vertex, s.Drag);
        s.Move(new Point2(15.4f, 11.6f));
        s.Release(new Point2(15.4f, 11.6f));
        Assert.Equal(new Point2(15, 12), editor.Views.Schematic.Wires[0].Points[1]);
        Assert.True(s.DeleteSelected());
        Assert.Empty(editor.Views.Schematic.Wires);
        Assert.Null(s.SelectedWire);
        // Un cable pendiente cuyo pin de origen desaparece no cablea.
        s.Press(Pin(s, r, "1"));
        editor.Views.RemoveComponent(r);
        Assert.Null(s.Release(Pin(s, led, "K")));
        Assert.Empty(editor.Views.Circuit.Wires);
    }

    [Fact]
    public void Value_edit_applies_parsed_text_and_keeps_the_old_value_on_garbage()
    {
        var editor = new EditorSession(TestCatalog.Create());
        var s = editor.Schematic;
        var r = editor.Views.AddComponent("resistencia_330", new Point2(10, 10));
        Assert.Null(s.BeginEditValue(new Point2(50, 50)));
        Assert.Equal("330 Ω", s.BeginEditValue(new Point2(10, 10)));
        Assert.Equal(r, s.EditingReference);
        Assert.Contains("4,7 kΩ", s.CommitValue("4.7k"));
        Assert.Equal(4700, editor.Views.Circuit.Component(r).Value);
        Assert.Null(s.EditingReference);
        s.BeginEditValue(new Point2(10, 10));
        Assert.Contains("no es un valor", s.CommitValue("abc"));
        Assert.Equal(4700, editor.Views.Circuit.Component(r).Value);
        // Si el símbolo desaparece mientras se edita, Intro no hace nada.
        s.BeginEditValue(new Point2(10, 10));
        editor.Views.RemoveComponent(r);
        Assert.Null(s.CommitValue("1k"));
        Assert.Empty(editor.Views.Circuit.Components);
    }

    [Fact]
    public void Ctrl_click_select_all_and_rectangle_build_a_multiselection()
    {
        var editor = new EditorSession(TestCatalog.Create());
        var s = editor.Schematic;
        var r = editor.Views.AddComponent("resistencia_330", new Point2(10, 10));
        var led = editor.Views.AddComponent("led_5mm_rojo", new Point2(20, 14));
        var v = editor.Views.AddComponent("fuente_dc", new Point2(40, 40));
        s.Press(new Point2(10, 10));
        s.Release(new Point2(10, 10));
        Assert.Null(s.Press(new Point2(20, 14), extend: true));
        Assert.Equal(SchematicDrag.None, s.Drag);
        Assert.Null(s.Release(new Point2(20, 14)));
        Assert.Equal([r, led], s.Selection);
        Assert.Equal(led, s.SelectedReference);
        s.Press(new Point2(20, 14), extend: true);
        Assert.Equal([r], s.Selection);
        // Un rectángulo desde el vacío que abarca R y LED enteros, pero no la fuente.
        Assert.Null(s.Press(new Point2(5, 5)));
        Assert.Equal(SchematicDrag.Rectangle, s.Drag);
        Assert.Empty(s.Selection);
        Assert.True(s.Move(new Point2(25, 18)));
        Assert.Equal((new Point2(5, 5), new Point2(25, 18)), s.Rectangle);
        Assert.Equal("2 seleccionados.", s.Release(new Point2(25, 18)));
        Assert.Null(s.Rectangle);
        Assert.Equal([r, led], s.Selection);
        // Pulsar y soltar en el vacío sin arrastrar solo deselecciona.
        s.Press(new Point2(5, 5));
        Assert.Null(s.Release(new Point2(5, 5)));
        Assert.Empty(s.Selection);
        s.SelectAll();
        Assert.Equal([r, led, v], s.Selection);
        Assert.True(s.DeleteSelected());
        Assert.Empty(editor.Views.Circuit.Components);
        Assert.Equal("quitar 3 piezas", editor.Views.History.UndoLabel);
        editor.Undo();
        Assert.Equal(3, editor.Views.Circuit.Components.Count);
        Assert.Empty(s.Selection);
    }

    [Fact]
    public void Pasting_twice_creates_R3_and_R4_with_their_wires_and_duplicate_is_one_step()
    {
        var editor = new EditorSession(TestCatalog.Create());
        var s = editor.Schematic;
        var r1 = editor.Views.AddComponent("resistencia_330", new Point2(10, 10));
        var r2 = editor.Views.AddComponent("resistencia_330", new Point2(10, 20), value: 4700);
        var led = editor.Views.AddComponent("led_5mm_rojo", new Point2(20, 20));
        editor.Views.Connect(new PinRef(r2, "2"), new PinRef(led, "A"));
        editor.Views.RotateSymbol(led);
        Assert.Empty(s.Paste());
        Assert.False(s.Copy());
        s.SelectRectangle(new Point2(5, 15), new Point2(25, 25));
        Assert.Equal([r2, led], s.Selection);
        Assert.True(s.Copy());
        Assert.Equal(["R3", "LED2"], s.Paste());
        Assert.Equal(["R4", "LED3"], s.Paste());
        Assert.Equal("pegar 2 piezas", editor.Views.History.UndoLabel);
        Assert.Equal(["R4", "LED3"], s.Selection);
        // Cada pegado cae un salto más abajo y a la derecha que el anterior, con valor, giro y cable entre las dos piezas.
        Assert.Equal(new Point2(10 + SchematicSession.PasteStep, 20 + SchematicSession.PasteStep), editor.Views.Schematic.SymbolOf("R3")!.Position);
        Assert.Equal(new Point2(10 + 2 * SchematicSession.PasteStep, 20 + 2 * SchematicSession.PasteStep), editor.Views.Schematic.SymbolOf("R4")!.Position);
        Assert.Equal(4700, editor.Views.Circuit.Component("R4").Value);
        Assert.Equal(1, editor.Views.Schematic.SymbolOf("LED3")!.Rotation);
        Assert.True(editor.Views.Circuit.Connected(new PinRef("R4", "2"), new PinRef("LED3", "A")));
        Assert.Equal(3, editor.Views.Circuit.Wires.Count);
        // Las piezas pegadas también se colocan en el 3D (B10): nada queda «sin sitio».
        Assert.Empty(editor.Unplaced);
        editor.Undo();
        editor.Undo();
        Assert.Equal(3, editor.Views.Circuit.Components.Count);
        Assert.Single(editor.Views.Circuit.Wires);
        // Duplicar: copia y pega la selección en un solo paso.
        s.SelectReference(r1);
        Assert.Equal(["R3"], s.Duplicate());
        Assert.Equal($"duplicar {r1}", editor.Views.History.UndoLabel);
        // Cortar: la pieza se va y vuelve pegada con otra referencia.
        s.SelectReference("R3");
        Assert.True(s.Cut());
        Assert.Null(editor.Views.Schematic.SymbolOf("R3"));
        Assert.Equal(["R3"], s.Paste());
    }

    [Fact]
    public void Arrow_keys_move_the_selection_on_the_grid_in_one_step()
    {
        var editor = new EditorSession(TestCatalog.Create());
        var s = editor.Schematic;
        var r = editor.Views.AddComponent("resistencia_330", new Point2(10, 10));
        var led = editor.Views.AddComponent("led_5mm_rojo", new Point2(20, 14));
        Assert.False(s.Nudge(1, 0));
        s.SelectReference(r);
        Assert.True(s.Nudge(1, 0));
        Assert.Equal(new Point2(11, 10), editor.Views.Schematic.SymbolOf(r)!.Position);
        Assert.Equal($"mover {r}", editor.Views.History.UndoLabel);
        s.SelectAll();
        Assert.True(s.Nudge(0, -4));
        Assert.Equal(new Point2(11, 6), editor.Views.Schematic.SymbolOf(r)!.Position);
        Assert.Equal(new Point2(20, 10), editor.Views.Schematic.SymbolOf(led)!.Position);
        Assert.Equal("mover 2 símbolos", editor.Views.History.UndoLabel);
        editor.Undo();
        Assert.Equal(new Point2(11, 10), editor.Views.Schematic.SymbolOf(r)!.Position);
        Assert.Equal(new Point2(20, 14), editor.Views.Schematic.SymbolOf(led)!.Position);
    }

    [Fact]
    public void Dragging_the_label_moves_only_the_label_and_undo_puts_it_back()
    {
        var editor = new EditorSession(TestCatalog.Create());
        var s = editor.Schematic;
        var r = editor.Views.AddComponent("resistencia_330", new Point2(10, 10));
        var shape = SymbolShapes.Of(editor.Views.Catalog.Get("resistencia_330"));
        Assert.Equal(new Point2(10, 9), shape.LabelAt(editor.Views.Schematic.SymbolOf(r)!));
        Assert.Null(s.LabelAt(new Point2(10, 10)));
        Assert.Equal(r, s.LabelAt(new Point2(10.3f, 9.2f)));
        Assert.Contains("etiqueta", s.Press(new Point2(10.3f, 9.2f)));
        Assert.Equal(SchematicDrag.Label, s.Drag);
        Assert.Equal(r, s.SelectedReference);
        Assert.True(s.Move(new Point2(12.4f, 10.1f)));
        Assert.Equal(new Point2(12, 10), s.LabelPosition(editor.Views.Schematic.SymbolOf(r)!));
        s.Release(new Point2(12.4f, 10.1f));
        var moved = editor.Views.Schematic.SymbolOf(r)!;
        Assert.Equal(new Point2(10, 10), moved.Position);
        Assert.Equal(new Point2(2, 1), moved.LabelOffset);
        Assert.Equal(new Point2(12, 10), shape.LabelAt(moved));
        Assert.Equal($"etiqueta de {r}", editor.Views.History.UndoLabel);
        // La etiqueta desplazada se encuentra en su sitio nuevo, no en el ancla; devolverla al ancla deja el desplazamiento en null.
        Assert.Equal(r, s.LabelAt(new Point2(12, 10.5f)));
        Assert.Null(s.LabelAt(new Point2(10, 9)));
        s.Press(new Point2(12, 10.5f));
        s.Move(new Point2(10, 9.5f));
        s.Release(new Point2(10, 9.5f));
        Assert.Null(editor.Views.Schematic.SymbolOf(r)!.LabelOffset);
        editor.Undo();
        Assert.Equal(new Point2(2, 1), editor.Views.Schematic.SymbolOf(r)!.LabelOffset);
        // Sobrevive a guardar y abrir.
        using var file = new MemoryStream();
        editor.Save(file, null);
        file.Position = 0;
        editor.Load(file);
        Assert.Equal(new Point2(2, 1), editor.Views.Schematic.SymbolOf(r)!.LabelOffset);
    }

    [Fact]
    public void Select_by_reference_only_takes_symbols_that_exist()
    {
        var editor = new EditorSession(TestCatalog.Create());
        var s = editor.Schematic;
        var r = editor.Views.AddComponent("resistencia_330", new Point2(10, 10));
        s.SelectReference(r);
        Assert.Equal(r, s.SelectedReference);
        Assert.Equal([r], s.Selection);
        s.SelectReference("R9");
        Assert.Null(s.SelectedReference);
        Assert.Empty(s.Selection);
    }


    /// <summary>Revisión 0+A: Nuevo (o Abrir) reinicia la sesión del esquema entera; un R1 nuevo no resucita la selección ni el arrastre del R1 viejo.</summary>
    [Fact]
    public void Replacing_the_assembly_resets_selection_and_drag_even_if_references_repeat()
    {
        var editor = new EditorSession(TestCatalog.Create());
        var s = editor.Schematic;
        Assert.Equal("R1", editor.Views.AddComponent("resistencia_330", new Point2(10, 10)));
        s.Press(new Point2(10, 10));
        s.Release(new Point2(10, 10));
        Assert.Equal("R1", s.SelectedReference);
        s.Press(new Point2(10, 10));
        Assert.Equal(SchematicDrag.Symbol, s.Drag);

        editor.Clear();
        Assert.Equal("R1", editor.Views.AddComponent("resistencia_330", new Point2(10, 10)));
        Assert.Null(s.SelectedReference);
        Assert.Empty(s.Selection);
        Assert.Equal(SchematicDrag.None, s.Drag);
        Assert.False(s.Move(new Point2(12, 12)));
        Assert.Null(s.Release(new Point2(12, 12)));
        Assert.Equal(new Point2(10, 10), editor.Views.Schematic.SymbolOf("R1")!.Position);
    }
}
