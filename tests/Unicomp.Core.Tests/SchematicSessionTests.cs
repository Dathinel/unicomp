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
        Assert.Contains("4.7 kΩ", s.CommitValue("4.7k"));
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
}
