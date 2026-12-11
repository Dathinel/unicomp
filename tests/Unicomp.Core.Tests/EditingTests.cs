// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Numerics;
using Vec3 = System.Numerics.Vector3;
using Unicomp.Core.Circuit;
using Unicomp.Core.Editor;
using Unicomp.Core.Geometry;
using Unicomp.Core.Nets;
using Unicomp.Core.Schematic;
using Unicomp.Core.Sync;

namespace Unicomp.Core.Tests;

/// <summary>Edición completa: cables en 3D, colisiones, mover, cámara, giro de símbolos, vértices y valores.</summary>
public class EditingTests
{
    private static readonly Breadboard Board = new(BreadboardKind.Points830);

    private static Ray Over(Hole hole, float dx = 0, float dz = 0)
    {
        var p = Board.Position(hole);
        return new Ray(new Vec3(p.X + dx, 0.2f, p.Z + dz), -Vec3.UnitY);
    }

    private static Ray Over(Vec3 p) => new(new Vec3(p.X, 0.2f, p.Z), -Vec3.UnitY);

    private static EditorSession Place(EditorSession s, string id, Hole hole)
    {
        s.BeginPlace(id);
        s.MoveCursor(Over(hole));
        s.Click(Over(hole));
        return s;
    }

    [Fact]
    public void Pending_wire_follows_the_cursor_and_a_tended_wire_can_be_picked_and_deleted()
    {
        var s = Place(new EditorSession(TestCatalog.Create()), "resistencia_330", new Hole("c", 10));
        s.BeginWire();
        s.Click(Over(new Hole("a", 14)));
        Assert.Equal(Board.Position(new Hole("a", 14)), s.PendingWire()!.Route.End);
        s.MoveCursor(Over(new Hole("a", 30)));
        var pending = s.PendingWire()!;
        Assert.Equal(Board.Position(new Hole("a", 30)), pending.Route.End);
        s.Click(Over(new Hole("a", 30)));
        Assert.Null(s.PendingWire());
        s.BeginWire();
        Assert.Equal(EditorMode.Select, s.Mode);
        // El tubo pasa por la mitad del arco: ahí el rayo lo roza; en el vacío no.
        var mid = Assert.Single(s.Wires()).Route.At(0.5f).ToNumerics();
        s.Click(Over(mid));
        Assert.Equal("c1", s.SelectedWire);
        Assert.Null(s.Selected);
        Assert.True(Assert.Single(s.Wires()).Selected);
        s.Click(Over(new Hole("j", 60)));
        Assert.Null(s.SelectedWire);
        s.Click(Over(mid));
        s.DeleteSelected();
        Assert.Empty(s.Views.Layout.Wires);
        s.Undo();
        Assert.Single(s.Views.Layout.Wires);
    }

    [Fact]
    public void Occupied_holes_block_placing_and_rotating_with_a_notice()
    {
        var s = Place(new EditorSession(TestCatalog.Create()), "resistencia_330", new Hole("c", 10));
        s.BeginPlace("led_5mm_rojo");
        s.MoveCursor(Over(new Hole("c", 14)));
        s.Click(Over(new Hole("c", 14)));
        Assert.Equal(EditorMode.Place, s.Mode);
        Assert.Equal("El hueco c14 está ocupado.", s.Notice);
        Assert.Single(s.Views.Circuit.Components);
        s.MoveCursor(Over(new Hole("c", 16)));
        s.Click(Over(new Hole("c", 16)));
        Assert.Null(s.Notice);
        Assert.Equal(2, s.Views.Circuit.Components.Count);
        // Girar el LED lo llevaría a d16: libre. Girar la resistencia en c10 la llevaría a g10... libre también; la ponemos encima de un cable.
        s.BeginWire();
        s.Click(Over(new Hole("d", 16)));
        s.Click(Over(new Hole("d", 30)));
        s.BeginWire();
        s.Click(Over(new Hole("c", 16)));
        Assert.Equal("LED1", s.Selected);
        s.Rotate();
        Assert.Equal("El hueco d16 está ocupado.", s.Notice);
        Assert.Equal(0, s.Views.Layout.PlacementOf("LED1")!.RotationDegrees);
    }

    [Fact]
    public void Dragging_a_placed_component_replugs_it_and_its_wires_follow()
    {
        var s = Place(new EditorSession(TestCatalog.Create()), "resistencia_330", new Hole("c", 10));
        s.BeginWire();
        s.Click(Over(new Hole("a", 14)));
        s.Click(Over(new Hole("top+", 3)));
        s.BeginWire();
        var body = s.Views.Layout.PlacementOf("R1")!.Position.ToNumerics() + new Vec3(0.005f, 0, 0);
        Assert.False(s.BeginMove(Over(new Hole("j", 60))));
        Assert.True(s.BeginMove(Over(body)));
        Assert.Equal(EditorMode.Move, s.Mode);
        s.MoveCursor(Over(new Hole("c", 20)));
        Assert.Contains(s.Instances(), i => i.Ghost && i.Reference == "R1");
        s.Click(Over(new Hole("c", 20)));
        Assert.Equal(EditorMode.Select, s.Mode);
        Assert.Equal("R1", s.Selected);
        Assert.Equal(new Hole("c", 20), s.Views.Layout.PlacementOf("R1")!.Anchor);
        Assert.Equal(new Hole("a", 24), Assert.Single(s.Views.Layout.Wires).A.Hole);
        s.Undo();
        Assert.Equal(new Hole("c", 10), s.Views.Layout.PlacementOf("R1")!.Anchor);
        // Soltar donde estaba no apunta nada en la historia.
        s.BeginMove(Over(body));
        s.Click(Over(new Hole("c", 10)));
        Assert.True(s.Views.History.CanRedo);
    }

    [Fact]
    public void Press_and_release_without_drag_is_a_click_and_only_a_real_drag_moves()
    {
        var s = Place(new EditorSession(TestCatalog.Create()), "interruptor", new Hole("c", 10));
        var body = Over(s.Views.Layout.PlacementOf("S1")!.Position.ToNumerics() + new Vec3(0.002f, 0, 0));
        // Clic sin arrastre (menos del umbral): alterna el interruptor y no entra en Move.
        s.PressAt(body, new Point2(100, 100));
        Assert.True(s.MoveTo(body, new Point2(102, 101)));
        Assert.Equal(EditorMode.Select, s.Mode);
        Assert.True(s.ReleaseAt(body, new Point2(102, 101)));
        Assert.True(s.Views.Circuit.Component("S1").Closed);
        Assert.Equal("S1", s.Selected);
        // Arrastre por encima del umbral: mueve y no alterna.
        s.PressAt(body, new Point2(100, 100));
        Assert.True(s.MoveTo(Over(new Hole("c", 20)), new Point2(110, 100)));
        Assert.Equal(EditorMode.Move, s.Mode);
        Assert.True(s.ReleaseAt(Over(new Hole("c", 20)), new Point2(110, 100)));
        Assert.Equal(new Hole("c", 20), s.Views.Layout.PlacementOf("S1")!.Anchor);
        Assert.True(s.Views.Circuit.Component("S1").Closed);
        Assert.Equal(EditorMode.Select, s.Mode);
        // Arrastre en el vacío: la sesión lo cede (orbitar) y al soltar no hay clic.
        s.PressAt(Over(new Hole("j", 60)), new Point2(0, 0));
        Assert.False(s.MoveTo(Over(new Hole("j", 55)), new Point2(20, 0)));
        Assert.False(s.ReleaseAt(Over(new Hole("j", 55)), new Point2(20, 0)));
        Assert.Equal("S1", s.Selected);
    }

    [Fact]
    public void Top_view_is_orthographic_and_frame_fits_the_scene()
    {
        var s = Place(new EditorSession(TestCatalog.Create()), "resistencia_330", new Hole("c", 10));
        var box = s.SceneBounds();
        Assert.True(box.Min.X < Board.Position(new Hole("a", 1)).X && box.Max.X > Board.Position(new Hole("a", 63)).X);
        var camera = new OrbitCamera();
        camera.TopView();
        Assert.True(camera.Orthographic);
        Assert.True(camera.Position.Y > camera.Target.Y + 0.99f * camera.Distance);
        camera.Frame(box);
        var vp = camera.View * camera.Projection(1f);
        foreach (var corner in new[] { box.Min, box.Max })
        {
            var c = Vector4.Transform(new Vector4(corner.ToNumerics(), 1), vp);
            Assert.InRange(c.X / c.W, -1, 1);
            Assert.InRange(c.Y / c.W, -1, 1);
        }
        camera.Orbit(0.1f, 0);
        Assert.False(camera.Orthographic);
    }

    [Fact]
    public void Rotating_and_flipping_a_symbol_moves_its_pins_and_reroutes_wires()
    {
        var views = new CircuitViews(TestCatalog.Create());
        var r = views.AddComponent("resistencia_330", new Point2(10, 10));
        var led = views.AddComponent("led_5mm_rojo", new Point2(20, 10));
        views.Connect(new PinRef(r, "2"), new PinRef(led, "A"));
        Assert.Equal(new Point2(11, 10), AutoLayoutSchematic.PinPosition(new PinRef(r, "2"), views.Circuit, views.Schematic, views.Catalog));
        views.RotateSymbol(r);
        Assert.Equal(1, views.Schematic.SymbolOf(r)!.Rotation);
        Assert.Equal(new Point2(10, 11), AutoLayoutSchematic.PinPosition(new PinRef(r, "2"), views.Circuit, views.Schematic, views.Catalog));
        Assert.Equal(new Point2(10, 11), Assert.Single(views.Schematic.Wires).Points[0]);
        views.FlipSymbol(led);
        Assert.Equal(new Point2(21, 10), AutoLayoutSchematic.PinPosition(new PinRef(led, "A"), views.Circuit, views.Schematic, views.Catalog));
        var (min, max) = SymbolShapes.Of(views.Catalog.Get("resistencia_330")).Bounds(views.Schematic.SymbolOf(r)!);
        Assert.Equal(new Point2(9.75f, 9), min);
        Assert.Equal(new Point2(10.25f, 11), max);
        views.Undo();
        views.Undo();
        Assert.Equal(0, views.Schematic.SymbolOf(r)!.Rotation);
        Assert.Contains("x1=\"216\"", SvgWriter.Write(views.Circuit, views.Schematic, views.Catalog));
    }

    [Fact]
    public void Wire_vertices_move_and_values_are_edited_and_parsed()
    {
        var views = new CircuitViews(TestCatalog.Create());
        var r = views.AddComponent("resistencia_330", new Point2(10, 10));
        var led = views.AddComponent("led_5mm_rojo", new Point2(20, 14));
        var wire = views.Connect(new PinRef(r, "2"), new PinRef(led, "A"));
        views.MoveWireVertex(wire.Id, 1, new Point2(15, 12));
        Assert.Equal(new Point2(15, 12), views.Schematic.Wires[0].Points[1]);
        Assert.Throws<ArgumentOutOfRangeException>(() => views.MoveWireVertex(wire.Id, views.Schematic.Wires[0].Points.Count - 1, new Point2(0, 0)));
        views.MoveSymbol(r, new Point2(10, 12));
        Assert.Equal(new Point2(11, 12), views.Schematic.Wires[0].Points[0]);

        views.SetValue(r, SymbolShapes.ParseValue("4,7 kΩ"));
        Assert.Equal(4700, views.Circuit.Component(r).Value!.Value, 1e-6);
        Assert.Equal("4,7 kΩ", SymbolShapes.ValueText(views.Catalog.Get("resistencia_330"), views.Circuit.Component(r).Value));
        views.Undo();
        Assert.Null(views.Circuit.Component(r).Value);
        Assert.Equal(1e-7, SymbolShapes.ParseValue("100nF")!.Value, 1e-15);
        Assert.Equal(12, SymbolShapes.ParseValue("12V"));
        Assert.Equal(2.2e-6, SymbolShapes.ParseValue("2.2u")!.Value, 1e-12);
        Assert.Null(SymbolShapes.ParseValue("abc"));
        Assert.Null(SymbolShapes.ParseValue(""));
    }
}
