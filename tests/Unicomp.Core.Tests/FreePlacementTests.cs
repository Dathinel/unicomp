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

namespace Unicomp.Core.Tests;

/// <summary>Colocación libre: cualquier pieza puede estar suelta en la mesa con posición y giro propios, moverse y girarse como las clavadas, y sus cables salen del pin real.</summary>
public class FreePlacementTests
{
    private static readonly ComponentCatalog Exported = StudentTestSupport.ExportedCatalog();
    private const string Esp = "ESP32_DevKit_30P";
    private const string Supply = "Fuente_12V_5A";

    private static PinRef P(string reference, string pin) => new(reference, pin);

    private static Ray Down(float x, float z) => new(new System.Numerics.Vector3(x, 0.1f, z), new System.Numerics.Vector3(0, -1, 0));

    private static Aabb Box(CircuitViews views, string reference) =>
        AutoPlace3D.BoxOf(views.Catalog.Get(views.Circuit.Component(reference).DefinitionId), views.Layout.PlacementOf(reference)!)!.Value;

    private static (float X, float Z) Center(CircuitViews views, string reference)
    {
        var box = Box(views, reference);
        return ((box.Min.X + box.Max.X) / 2, (box.Min.Z + box.Max.Z) / 2);
    }

    private static bool OverlapsFloor(Aabb a, Aabb b) => a.Min.X < b.Max.X && b.Min.X < a.Max.X && a.Min.Z < b.Max.Z && b.Min.Z < a.Max.Z;

    private static void AssertCenter(CircuitViews views, string reference, float x, float z)
    {
        var (cx, cz) = Center(views, reference);
        Assert.Equal(x, cx, 4);
        Assert.Equal(z, cz, 4);
    }

    [Fact]
    public void A_piece_with_footprint_is_left_on_the_table_beside_the_board_or_plugged_over_it()
    {
        var s = new EditorSession(Exported);
        s.BeginPlace(Esp);
        s.MoveCursor(Down(-0.15f, 0.02f));
        Assert.Null(s.Ghost!.Anchor);
        s.Click(Down(-0.15f, 0.02f));

        var u = s.Selected!;
        var p = s.Views.Layout.PlacementOf(u)!;
        Assert.Null(p.Anchor);
        AssertCenter(s.Views, u, -0.15f, 0.02f);
        // Apoya en la mesa, como las placas, no a la altura de su superficie.
        Assert.Equal(-Breadboard.SurfaceHeight, Box(s.Views, u).Min.Y, 6);
        Assert.Equal(s.Board.Boards[0].Bounds.Min.Y, Box(s.Views, u).Min.Y, 6);
        Assert.Equal($"colocar {u}", s.Views.History.UndoLabel);
        Assert.Empty(s.Unplaced);
        Assert.Equal(EditorMode.Select, s.Mode);

        // El cable a uno de sus pines sale de donde el pin está de verdad.
        s.Views.Connect3D(Terminal.Of(P(u, "G23")), Terminal.Of(new Hole("a", 5)), "azul");
        var route = AutoPlace3D.Route(s.Views.Layout.Wires[0], s.Views.Circuit, s.Views.Layout, s.Views.Catalog)!;
        var tip = AutoPlace3D.PinPosition(p, Exported.Get(Esp).Pin("G23")).Position;
        Assert.Equal(tip with { Y = p.Position.Y + AutoPlace3D.ModuleBoardThickness }, route.Start);
        Assert.Contains(s.PinLabels(), l => l.Text == "G23" && MathF.Abs(l.Position.X - route.Start.X) < 1e-5f && MathF.Abs(l.Position.Z - route.Start.Z) < 1e-5f);

        // Sobre la placa, la misma pieza se clava en el hueco.
        s.BeginPlace(Esp);
        s.MoveCursor(StudentTestSupport.Over(s.Board, new Hole("j", 40)));
        Assert.Equal(new Hole("j", 40), s.Ghost!.Anchor);
        s.Cancel();
        StudentTestSupport.AssertConsistent(s.Views);
    }

    [Fact]
    public void A_loose_piece_moves_with_the_ghost_or_dragging_and_turns_in_place()
    {
        var s = new EditorSession(Exported);
        var v = s.Views.AddComponent(Supply);
        s.ViewsChanged();

        Assert.True(s.BeginMove(v));
        Assert.Equal((EditorMode.Move, v), (s.Mode, s.Moving));
        s.MoveCursor(Down(0.25f, -0.1f));
        Assert.Contains(s.Instances(), i => i.Ghost && i.Reference == v);
        s.Click(Down(0.25f, -0.1f));
        Assert.Equal(EditorMode.Select, s.Mode);
        AssertCenter(s.Views, v, 0.25f, -0.1f);
        Assert.Equal($"mover {v}", s.Views.History.UndoLabel);

        // Arrastrándola, como una pieza clavada.
        s.PressAt(Down(0.25f, -0.1f), new Point2(0, 0));
        Assert.True(s.MoveTo(Down(0.2f, 0.15f), new Point2(40, 40)));
        Assert.Equal(EditorMode.Move, s.Mode);
        s.ReleaseAt(Down(0.2f, 0.15f), new Point2(40, 40));
        AssertCenter(s.Views, v, 0.2f, 0.15f);

        // R gira 90° sobre el centro de su caja; el giro fino, 15°.
        s.SelectReference(v);
        s.Rotate();
        Assert.Equal(90, s.Views.Layout.PlacementOf(v)!.RotationDegrees);
        Assert.Equal($"girar {v}", s.Views.History.UndoLabel);
        AssertCenter(s.Views, v, 0.2f, 0.15f);
        s.Rotate(15);
        Assert.Equal(105, s.Views.Layout.PlacementOf(v)!.RotationDegrees);
        AssertCenter(s.Views, v, 0.2f, 0.15f);
        Assert.Null(s.Views.Layout.PlacementOf(v)!.Anchor);
        s.Undo();
        s.Undo();
        Assert.Equal(0, s.Views.Layout.PlacementOf(v)!.RotationDegrees);
        StudentTestSupport.AssertConsistent(s.Views);
    }

    [Fact]
    public void A_plugged_piece_only_turns_by_quarters_and_the_ghost_of_a_loose_one_by_any_step()
    {
        var s = new EditorSession(Exported);
        var r = s.Views.AddComponent("Resistencia_330", anchor3D: new Hole("c", 10));
        s.ViewsChanged();
        s.SelectReference(r);
        s.Rotate(15);
        Assert.Equal("Una pieza clavada gira de 90° en 90°.", s.Notice);
        Assert.Equal(0, s.Views.Layout.PlacementOf(r)!.RotationDegrees);

        s.BeginPlace(Supply);
        s.MoveCursor(Down(-0.2f, 0.1f));
        s.Rotate(15);
        s.Rotate(15);
        Assert.Equal(30, s.Ghost!.RotationDegrees);
        s.Click(Down(-0.2f, 0.1f));
        var v = s.Selected!;
        Assert.Equal(30, s.Views.Layout.PlacementOf(v)!.RotationDegrees);
        AssertCenter(s.Views, v, -0.2f, 0.1f);

        // Guardar y abrir conserva sitio y giro (desde el formato 3).
        using var file = new MemoryStream();
        s.Save(file, null);
        file.Position = 0;
        var back = new EditorSession(Exported);
        back.Load(file);
        Assert.Equal(s.Views.Layout.PlacementOf(v), back.Views.Layout.PlacementOf(v));
        Assert.Equal(FormatVersion.Current, back.Views.Assembly.Version);
    }

    [Fact]
    public void Unplugging_a_piece_to_the_table_keeps_its_connections_through_its_own_legs()
    {
        var views = new CircuitViews(TestCatalog.Create());
        var r = views.AddComponent("resistencia_330", anchor3D: new Hole("c", 10));
        var led = views.AddComponent("led_5mm_rojo", anchor3D: new Hole("c", 40));
        views.Connect3D(Terminal.Of(new Hole("a", 14)), Terminal.Of(new Hole("a", 41)), "verde");
        string circuit = string.Join("|", views.Circuit.Wires);
        Assert.Equal($"w1 {r}.2 {led}.A", string.Join("|", views.Circuit.Wires.Select(w => $"{w.Id} {w.A} {w.B}")));

        views.PlaceFree(r, new Vector3(-0.15f, 0, 0.05f), 30);

        var p = views.Layout.PlacementOf(r)!;
        Assert.Equal(new Placement(r, new Vector3(-0.15f, 0, 0.05f), 30), p);
        Assert.Equal($"mover {r}", views.History.UndoLabel);
        // El cable que llegaba a la tira de la pata 2 cuelga ahora de la pata, girada con la pieza.
        var wire = Assert.Single(views.Layout.Wires);
        Assert.Equal(Terminal.Of(P(r, "2")), wire.A);
        Assert.Equal(circuit, string.Join("|", views.Circuit.Wires));
        var tip = AutoPlace3D.PinPosition(p, views.Catalog.Get("resistencia_330").Pin("2")).Position;
        Assert.Equal(tip, AutoPlace3D.Route(wire, views.Circuit, views.Layout, views.Catalog)!.Start);
        Assert.Equal(4 * Breadboard.Pitch * MathF.Cos(30 * MathF.PI / 180), tip.X - p.Position.X, 5);
        StudentTestSupport.AssertConsistent(views);

        // El montaje.json lo conserva tal cual.
        var back = AssemblyJson.Read(AssemblyJson.Write(views.Assembly));
        Assert.Equal(p, back.Layout3D.PlacementOf(r));

        // De vuelta a la placa sigue conectada.
        views.Place3D(r, new Hole("c", 20));
        Assert.Equal(circuit, string.Join("|", views.Circuit.Wires));
        StudentTestSupport.AssertConsistent(views);
        views.Undo();
        views.Undo();
        Assert.Equal(new Hole("c", 10), views.Layout.PlacementOf(r)!.Anchor);
        Assert.Equal(Terminal.Of(new Hole("a", 14)), views.Layout.Wires[0].A);
    }

    [Fact]
    public void What_does_not_fit_on_the_board_is_spread_over_the_table_without_stacking()
    {
        var views = new CircuitViews(Exported, new Assembly { Layout3D = { Board = BreadboardKind.Points400 } });
        string[] ids = [Esp, Esp, Esp, Supply, Supply, "L298N", "L298N", "L298N", "PC817_x2", "PC817_x2", "PC817_x2", "TB6612FNG", "TB6612FNG", "TB6612FNG"];
        var references = ids.Select(id => views.AddComponent(id)).ToList();

        Assert.All(references, r => Assert.NotNull(views.Layout.PlacementOf(r)));
        var loose = references.Where(r => views.Layout.PlacementOf(r)!.Anchor is null).ToList();
        Assert.Equal(13, loose.Count);
        var board = views.Layout.NewBoard()!.Boards[0].Bounds;
        foreach (var a in loose)
        {
            var box = Box(views, a);
            Assert.Equal(-Breadboard.SurfaceHeight, box.Min.Y, 6);
            Assert.False(OverlapsFloor(board, box), $"{a} pisa la placa");
            Assert.All(loose.Where(b => b != a), b => Assert.False(OverlapsFloor(box, Box(views, b)), $"{a} pisa a {b}"));
            // Cerca de la placa, no en una fila que se aleja.
            var (x, z) = Center(views, a);
            Assert.InRange(MathF.Sqrt(x * x + z * z), 0, 0.35f);
        }
        string before = AssemblyJson.Write(views.Assembly);
        AutoPlace3D.Fill(views.Circuit, views.Layout, views.Catalog);
        Assert.Equal(before, AssemblyJson.Write(views.Assembly));

        // Un cable del esquema entre dos piezas sueltas va de pin real a pin real.
        var wire = views.Connect(P(references[1], "G23"), P(references[5], "IN1"), "verde");
        var physical = Assert.Single(views.Layout.Wires);
        Assert.Equal((P(references[1], "G23"), P(references[5], "IN1")), (physical.A.Pin, physical.B.Pin));
        var route = AutoPlace3D.Route(physical, views.Circuit, views.Layout, views.Catalog)!;
        Assert.Equal(AutoPlace3D.LoosePinTop(views.Layout.PlacementOf(references[1])!, Exported.Get(Esp), Exported.Get(Esp).Pin("G23")), route.Start);
        Assert.Equal(AutoPlace3D.PinPosition(views.Layout.PlacementOf(references[5])!, Exported.Get("L298N").Pin("IN1")).Position, route.End);
        Assert.Equal(wire.Id, physical.CircuitWireId);
        StudentTestSupport.AssertConsistent(views);
    }

    [Fact]
    public void Every_placed_piece_has_its_reference_label_over_the_centre_of_its_box()
    {
        var s = new EditorSession(Exported);
        var r = s.Views.AddComponent("Resistencia_330", anchor3D: new Hole("c", 10));
        var u = s.Views.AddComponent(Esp, anchor3D: new Hole("j", 40));
        var v = s.Views.AddComponent(Supply);
        s.Views.PlaceFree(v, s.Views.Layout.PlacementOf(v)!.Position, 30);
        s.ViewsChanged();

        var labels = s.ReferenceLabels().ToDictionary(l => l.Reference, l => l.Position);
        Assert.Equal(new[] { r, u, v }.Order(), labels.Keys.Order());
        foreach (var (reference, at) in labels)
        {
            var box = Box(s.Views, reference);
            var (x, z) = Center(s.Views, reference);
            Assert.Equal(x, at.X, 5);
            Assert.Equal(z, at.Z, 5);
            // La pinchada, sobre su cuerpo; el tope de altura es solo para las sueltas (sus patas no bajan de la mesa).
            if (s.Views.Layout.PlacementOf(reference)!.Anchor is not null) Assert.Equal(box.Max.Y + 0.002f, at.Y, 5);
            else Assert.InRange(at.Y, box.Min.Y, box.Max.Y + 0.002f + 1e-5f);
        }
        s.DeleteSelected();
        s.SelectReference(r);
        s.DeleteSelected();
        Assert.DoesNotContain(r, s.ReferenceLabels().Select(l => l.Reference));
    }

    [Fact]
    public void A_tall_piece_carries_its_reference_on_its_body_not_on_the_tip_of_its_antenna()
    {
        var s = new EditorSession(Exported);
        var m = s.Views.AddComponent("E01-ML01DP5");
        s.ViewsChanged();
        var box = Box(s.Views, m);
        Assert.True(box.Max.Y - box.Min.Y > 0.05f, "la antena levanta la caja");
        var at = s.ReferenceLabels().Single(l => l.Reference == m).Position;
        Assert.Equal(box.Min.Y + EditorSession.ReferenceLabelLift + 0.002f, at.Y, 5);
    }

    [Fact]
    public void A_loose_piece_cannot_be_dropped_over_a_board_or_over_another_loose_piece()
    {
        var s = new EditorSession(Exported);
        s.BeginPlace(Supply);
        // El ratón está fuera de la placa, pero la caja de 110 mm la pisaría.
        var edge = Down(-0.0825f - 0.02f, 0);
        s.MoveCursor(edge);
        Assert.Null(s.Ghost!.Anchor);
        s.Click(edge);
        Assert.Equal("No cabe: pisa la protoboard.", s.Notice);
        Assert.Empty(s.Views.Circuit.Components);
        Assert.Equal(EditorMode.Place, s.Mode);

        s.MoveCursor(Down(-0.2f, 0));
        s.Click(Down(-0.2f, 0));
        var first = s.Selected!;
        s.BeginPlace(Supply);
        s.MoveCursor(Down(-0.22f, 0.02f));
        s.Click(Down(-0.22f, 0.02f));
        Assert.Equal($"No cabe: pisa a {first}.", s.Notice);
        Assert.Single(s.Views.Circuit.Components);

        // Sin huella y con el ratón sobre la placa: al sitio libre más cercano de la mesa.
        var over = StudentTestSupport.Over(s.Board, new Hole("c", 30));
        s.MoveCursor(over);
        s.Click(over);
        var second = s.Selected!;
        Assert.NotEqual(first, second);
        Assert.False(OverlapsFloor(Box(s.Views, first), Box(s.Views, second)));
        Assert.False(OverlapsFloor(s.Views.Layout.NewBoard()!.Boards[0].Bounds, Box(s.Views, second)));
    }

    [Fact]
    public void A_board_is_never_left_over_a_loose_piece()
    {
        var views = new CircuitViews(Exported);
        // El micro suelto delante de la placa, justo donde «Añadir placa» pone la siguiente.
        var u = views.AddComponent(Esp, free3D: AutoPlace3D.OnTable(Exported.Get(Esp), "?", 0, 0.06f, 0).Position);

        int added = views.AddBoard(BreadboardKind.Points400);

        Assert.False(OverlapsFloor(Box(views, u), views.Layout.NewBoard()!.Boards[added].Bounds));
        Assert.False(BoardSet.Overlap(views.Layout.Boards[0], views.Layout.Boards[added]));
        string before = AssemblyJson.Write(views.Assembly);
        Assert.False(views.MoveBoard(added, new Vector3(0, 0, 0.06f), 0));
        Assert.Equal($"Ahí pisa a {u}.", views.Notice);
        Assert.Equal(before, AssemblyJson.Write(views.Assembly));
        // A su izquierda cabe la de 400; la de 830 llegaría hasta el micro.
        Assert.True(views.MoveBoard(added, new Vector3(-0.08f, 0, 0.06f), 0));
        Assert.False(views.SetBoard(BreadboardKind.Points830, false, added));
        Assert.Equal($"Con ese tamaño pisa a {u}: sepáralas antes de cambiar.", views.Notice);
        Assert.Equal(BreadboardKind.Points400, views.Layout.Boards[added].Kind);
    }

    [Fact]
    public void A_piece_turned_45_degrees_takes_its_own_rectangle_not_its_envelope()
    {
        var s = new EditorSession(Exported);
        var v = s.Views.AddComponent(Supply, free3D: AutoPlace3D.OnTable(Exported.Get(Supply), "?", -0.25f, 0.2f, 45).Position, rotation3D: 45);
        s.ViewsChanged();
        // Una esquina de su envolvente (133 × 133 mm): ahí no hay fuente.
        var box = Box(s.Views, v);
        float x = box.Max.X - 0.012f, z = box.Max.Z - 0.012f;

        Assert.Equal(v, s.Pick(Down(-0.25f, 0.2f)));
        Assert.Null(s.Pick(Down(x, z)));
        s.BeginPlace("Resistencia_330");
        s.MoveCursor(Down(-0.25f, 0.2f));
        s.Click(Down(-0.25f, 0.2f));
        Assert.Equal($"No cabe: pisa a {v}.", s.Notice);
        s.MoveCursor(Down(x, z));
        s.Click(Down(x, z));
        Assert.Null(s.Notice);
        Assert.Equal(2, s.Views.Layout.Placements.Count);
    }

    [Fact]
    public void A_long_cable_can_be_picked_all_along_not_only_near_its_samples()
    {
        var s = new EditorSession(Exported);
        // De punta a punta de la placa: 15,7 cm de arco, con las muestras del centro a 5 mm unas de otras.
        s.Views.Connect3D(Terminal.Of(new Hole("a", 1)), Terminal.Of(new Hole("a", 63)), "verde", WireShape.Arc);
        s.ViewsChanged();
        var wire = s.Wires().Single();

        for (var i = 0; i <= 40; i++)
        {
            var at = wire.Route.At(0.4f + i * 0.005f);
            Assert.True(s.PickWire(Down(at.X, at.Z)) == wire.Id, $"El cable no responde en t = {0.4f + i * 0.005f:0.000}.");
        }
        var middle = wire.Route.At(0.5f);
        Assert.Null(s.PickWire(Down(middle.X, middle.Z + 0.004f)));
    }

    [Fact]
    public void Moving_a_loose_piece_or_a_board_does_not_restart_the_simulation()
    {
        var s = new EditorSession(Exported);
        var v = s.Views.AddComponent(Supply);
        var r = s.Views.AddComponent("Resistencia_330", anchor3D: new Hole("c", 10));
        s.Views.Connect(P(v, "+V1"), P(r, "1"));
        s.Views.Connect(P(r, "2"), P(v, "-V1"));
        s.ViewsChanged();
        s.Live.Advance(0.01);
        int rebuilds = s.Live.Rebuilds;

        // La fuente suelta a otro sitio de la mesa, un giro fino, una placa más y esa placa a otro sitio.
        Assert.True(s.BeginMove(v));
        s.MoveCursor(Down(-0.3f, 0.25f));
        s.Click(Down(-0.3f, 0.25f));
        Assert.Null(s.Notice);
        AssertCenter(s.Views, v, -0.3f, 0.25f);
        s.SelectReference(v);
        s.Rotate(15);
        int second = s.AddBoard(BreadboardKind.Points400);
        Assert.True(s.BeginMoveBoard(second));
        s.MoveCursor(Down(0.3f, 0.3f));
        s.Click(Down(0.3f, 0.3f));
        Assert.Equal(0.3f, s.Views.Layout.Boards[second].Position.X, 4);

        Assert.NotNull(s.Live.Snapshot);
        s.Live.Advance(0.01);
        Assert.Equal(rebuilds, s.Live.Rebuilds);
        Assert.InRange(s.Live.Snapshot!.Time, 0.019, 0.021);
        // Lo que sí cambia el Circuit rearma, como siempre.
        s.Views.RemoveComponent(r);
        s.ViewsChanged();
        Assert.Null(s.Live.Snapshot);
    }

    [Theory]
    [InlineData(30, 1)]
    [InlineData(45, 1)]
    [InlineData(45, -1)]
    [InlineData(60, 1)]
    [InlineData(90, 1)]
    public void A_slanted_ray_picks_the_pin_it_points_at_on_a_loose_board_not_one_further_along_the_row(int elevation, int along)
    {
        var s = new EditorSession(Exported);
        s.BeginPlace(Esp);
        s.MoveCursor(Down(-0.15f, 0.05f));
        s.Click(Down(-0.15f, 0.05f));
        var u = s.Selected!;
        var p = s.Views.Layout.PlacementOf(u)!;
        var def = Exported.Get(Esp);
        // Un pin del medio de la hilera de G23, con vecinos a los dos lados a 2,54 mm.
        var row = def.Pins.Where(x => MathF.Abs(x.Position.Z - def.Pin("G23").Position.Z) < 1e-5f).OrderBy(x => x.Position.X).ToList();
        var pin = row[row.Count / 2];
        var pad = AutoPlace3D.LoosePinTop(p, def, pin).ToNumerics();
        // La punta, que es lo que antes se picaba, está 10 mm más abajo, debajo de la placa del módulo.
        Assert.True(pad.Y - AutoPlace3D.PinPosition(p, pin).Position.Y > 0.009f);
        float angle = elevation * MathF.PI / 180;
        var direction = new System.Numerics.Vector3(along * MathF.Cos(angle), -MathF.Sin(angle), 0);

        var picked = s.TerminalAt(new Ray(pad - direction * 0.1f, direction));

        Assert.Equal(Terminal.Of(P(u, pin.Name)), picked);
        Assert.Equal(pad, s.TerminalPosition(picked!.Value)!.Value);
    }
}
