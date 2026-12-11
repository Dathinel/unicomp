// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text.RegularExpressions;
using Unicomp.Core.Circuit;
using Unicomp.Core.Editor;
using Unicomp.Core.Geometry;
using Unicomp.Core.Guides;
using Unicomp.Core.Layout3D;
using Unicomp.Core.Nets;
using Unicomp.Core.Serialization;
using Unicomp.Core.Sync;

namespace Unicomp.Core.Tests;

/// <summary>Varias protoboards en un montaje: hueco con placa («2:j30»), redes por placa, cable de placa a placa, mover y pegar placas, añadir y quitar deshacibles.</summary>
public class MultiBoardTests
{
    private static PinRef P(string reference, string pin) => new(reference, pin);

    private static Hole H(string row, int column, int board = 0) => new(row, column, board);

    private static CircuitViews TwoBoards(BreadboardKind second = BreadboardKind.Points830)
    {
        var views = new CircuitViews(TestCatalog.Create());
        views.AddBoard(second);
        return views;
    }

    [Fact]
    public void A_hole_is_written_with_its_board_and_without_prefix_on_the_first()
    {
        Assert.Equal("j30", H("j", 30).ToString());
        Assert.Equal("2:j30", H("j", 30, 1).ToString());
        Assert.Equal("3:top+5", H("top+", 5, 2).ToString());
        Assert.Equal(H("j", 30), GuideStep.ParseHole("j30"));
        Assert.Equal(H("j", 30), GuideStep.ParseHole("1:j30"));
        Assert.Equal(H("j", 30, 1), GuideStep.ParseHole("2:j30"));
        Assert.Equal(H("top+", 5, 2), GuideStep.ParseHole("3:top+5"));
        Assert.Equal("Placa 2 · Fila j · columna 30", H("j", 30, 1).Describe());
        Assert.Equal("Fila j · columna 30", H("j", 30).Describe());
        foreach (string bad in new[] { "0:j30", "x:j30", ":j30", "2:", "2:30", "-1:j30" })
            Assert.Throws<FormatException>(() => GuideStep.ParseHole(bad));
    }

    [Fact]
    public void Each_board_has_its_own_nets_and_every_hole_falls_in_exactly_one()
    {
        var set = new BoardSet([new(BreadboardKind.Points830), new(BreadboardKind.Points400, new Vector3(0, 0, 0.055f), SplitRails: true)]);
        var holes = set.Holes().ToList();
        Assert.Equal(830 + 400, holes.Count);
        Assert.Equal(holes.Count, holes.Distinct().Count());
        Assert.Equal(130 + 68, holes.Select(set.NetOf).Distinct().Count());
        Assert.NotEqual(set.NetOf(H("a", 1)), set.NetOf(H("a", 1, 1)));
        Assert.NotEqual(set.NetOf(H("top+", 1)), set.NetOf(H("top+", 1, 1)));
        Assert.True(set.IsValid(H("a", 63)));
        Assert.False(set.IsValid(H("a", 63, 1)));
        Assert.False(set.IsValid(H("a", 1, 2)));
        Assert.Throws<ArgumentOutOfRangeException>(() => set.Position(H("a", 1, 2)));
        // Cada hueco es el más cercano a su propia posición, también en la segunda placa.
        foreach (var h in holes.Where((_, i) => i % 7 == 0))
        {
            var (nearest, distance) = set.NearestHole(set.Position(h));
            Assert.Equal(h, nearest);
            Assert.Equal(0, distance, 5);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(90)]
    [InlineData(180)]
    [InlineData(270)]
    public void A_turned_board_keeps_its_grid_and_its_nearest_hole(float rotation)
    {
        var set = new BoardSet([new(BreadboardKind.Points830), new(BreadboardKind.Points400, new Vector3(0.2f, 0, -0.1f), rotation)]);
        var board = set.Boards[1];
        var a1 = set.Position(H("a", 1, 1));
        var a2 = set.Position(H("a", 2, 1));
        Assert.Equal(Breadboard.Pitch, (a2 - a1).Length, 6);
        Assert.Equal(new Vector3(Breadboard.Pitch, 0, 0).RotateY(rotation).X, (a2 - a1).X, 6);
        Assert.Equal(new Vector3(Breadboard.Pitch, 0, 0).RotateY(rotation).Z, (a2 - a1).Z, 6);
        foreach (var h in board.Holes().Where((_, i) => i % 11 == 0))
        {
            Assert.Equal(h, set.NearestHole(set.Position(h) + new Vector3(0.0004f, 0, -0.0003f)).Hole);
            Assert.Equal(1, set.BoardAt(set.Position(h)));
        }
        Assert.Null(set.BoardAt(new Vector3(0.2f, 0, 0.3f)));
    }

    [Fact]
    public void Same_hole_name_on_two_boards_is_not_connected_until_a_cable_joins_them()
    {
        var views = TwoBoards();
        var r = views.AddComponent("resistencia_330", anchor3D: H("c", 10));
        var led = views.AddComponent("led_5mm_rojo", anchor3D: H("c", 9, 1));
        // R1.1 en c10 de la placa 1 y LED.A en c10 de la placa 2: mismas letras, redes distintas.
        Assert.Equal(H("c", 10, 1), AutoPlace3D.PinHoles(views.Layout.NewBoard(), views.Layout.PlacementOf(led)!, views.Circuit, views.Catalog).First(x => x.Pin == "A").Hole);
        Assert.Empty(views.Circuit.Wires);

        views.Connect3D(Terminal.Of(H("a", 10)), Terminal.Of(H("a", 10, 1)), "verde");

        var wire = Assert.Single(views.Circuit.Wires);
        Assert.Equal(new[] { P(led, "A").ToString(), P(r, "1").ToString() }.Order(), new[] { wire.A.ToString(), wire.B.ToString() }.Order());
        var route = AutoPlace3D.Route(views.Layout.Wires[0], views.Circuit, views.Layout, views.Catalog)!;
        Assert.Equal(views.Layout.NewBoard()!.Position(H("a", 10, 1)), route.End);
        StudentTestSupport.AssertConsistent(views);
        views.Disconnect3D(views.Layout.Wires[0].Id);
        Assert.Empty(views.Circuit.Wires);
    }

    [Fact]
    public void Montaje_json_writes_the_board_list_and_reads_a_one_board_file_as_before()
    {
        var views = TwoBoards(BreadboardKind.Points400);
        var r = views.AddComponent("resistencia_330", anchor3D: H("c", 10, 1));
        views.Connect3D(Terminal.Of(H("a", 1)), Terminal.Of(H("a", 2, 1)));
        string json = AssemblyJson.Write(views.Assembly);
        Assert.Contains("\"boards\": [", json, StringComparison.Ordinal);
        Assert.Contains("\"board\": 1", json, StringComparison.Ordinal);
        Assert.DoesNotContain("\"board\": 0", json, StringComparison.Ordinal);
        var back = AssemblyJson.Read(json);
        Assert.Equal(json, AssemblyJson.Write(back));
        Assert.Equal(views.Layout.Boards, back.Layout3D.Boards);
        Assert.Equal(H("c", 10, 1), back.Layout3D.PlacementOf(r)!.Anchor);
        Assert.Equal(H("a", 2, 1), back.Layout3D.Wires[0].B.Hole);

        // Un archivo del formato 2 trae una sola placa en «board» y «splitRails».
        string v3 = AssemblyJson.Write(new Assembly());
        string v2 = Regex.Replace(v3, "\"boards\": \\[.*?\\],", "\"board\": \"Points400\",\n    \"splitRails\": true,", RegexOptions.Singleline)
            .Replace($"\"version\": {FormatVersion.Current}", "\"version\": 2", StringComparison.Ordinal);
        Assert.DoesNotContain("boards", v2, StringComparison.Ordinal);
        var old = AssemblyJson.Read(v2);
        Assert.Equal(new[] { new BoardPlacement(BreadboardKind.Points400, SplitRails: true) }, old.Layout3D.Boards);
        Assert.Equal((BreadboardKind.Points400, true), (old.Layout3D.Board, old.Layout3D.SplitRails));
        Assert.Equal(FormatVersion.Current, old.Version);
        Assert.DoesNotContain("\"board\":", AssemblyJson.Write(old), StringComparison.Ordinal);
    }

    [Fact]
    public void Adding_a_board_sticks_it_to_the_last_one_and_undoes()
    {
        var views = new CircuitViews(TestCatalog.Create());
        Assert.Equal(1, views.AddBoard(BreadboardKind.Points830));
        Assert.Equal(2, views.AddBoard(BreadboardKind.Points400));
        Assert.Equal("añadir la protoboard 3", views.History.UndoLabel);
        var boards = views.Layout.Boards;
        Assert.Equal(3, boards.Count);
        // Pegadas por el lado largo: se tocan sin pisarse.
        Assert.Equal(BoardSet.Rect(boards[0]).MaxZ, BoardSet.Rect(boards[1]).MinZ, 5);
        Assert.Equal(BoardSet.Rect(boards[1]).MaxZ, BoardSet.Rect(boards[2]).MinZ, 5);
        for (var i = 0; i < 3; i++)
            for (var j = i + 1; j < 3; j++) Assert.False(BoardSet.Overlap(boards[i], boards[j]));
        views.Undo();
        Assert.Equal(2, views.Layout.Boards.Count);
        views.Undo();
        Assert.Single(views.Layout.Boards);
        views.Redo();
        Assert.Equal(2, views.Layout.Boards.Count);
        StudentTestSupport.AssertConsistent(views);
    }

    [Fact]
    public void Schematic_pieces_overflow_to_the_second_board_when_the_first_is_full()
    {
        var views = new CircuitViews(TestCatalog.Create(), new Assembly { Layout3D = { Board = BreadboardKind.Points400 } });
        views.AddBoard(BreadboardKind.Points400);
        var references = Enumerable.Range(0, 40).Select(_ => views.AddComponent("resistencia_330")).ToList();
        var boards = references.Select(r => views.Layout.PlacementOf(r)!.Anchor?.Board).ToList();
        Assert.Equal(0, boards[0]);
        Assert.Contains(1, boards);
        // La primera placa se llena antes de empezar la segunda.
        Assert.Equal(boards, boards.OrderBy(b => b ?? 2).ToList());
        StudentTestSupport.AssertConsistent(views);
    }

    [Fact]
    public void Removing_a_board_needs_it_empty_and_renumbers_the_following_ones()
    {
        var views = TwoBoards();
        views.AddBoard(BreadboardKind.Points400);
        var r = views.AddComponent("resistencia_330", anchor3D: H("c", 10, 1));
        var led = views.AddComponent("led_5mm_rojo", anchor3D: H("c", 5, 2));
        views.Connect3D(Terminal.Of(H("a", 1)), Terminal.Of(H("a", 2, 2)));
        var ledAt = views.Layout.PlacementOf(led)!.Position;
        var cable = AutoPlace3D.Route(views.Layout.Wires[0], views.Circuit, views.Layout, views.Catalog)!;

        Assert.False(views.RemoveBoard(1));
        Assert.Equal($"La protoboard 2 tiene {r}: quítalos o muévelos antes de quitarla.", views.Notice);
        Assert.Equal(3, views.Layout.Boards.Count);

        views.RemoveComponent(r);
        Assert.True(views.RemoveBoard(1));
        Assert.Equal("quitar la protoboard 2", views.History.UndoLabel);
        Assert.Equal(2, views.Layout.Boards.Count);
        // La que era la 3 es ahora la 2: sus huecos bajan de número y nada se mueve de sitio.
        Assert.Equal(H("c", 5, 1), views.Layout.PlacementOf(led)!.Anchor);
        Assert.Equal(ledAt, views.Layout.PlacementOf(led)!.Position);
        Assert.Equal(H("a", 2, 1), views.Layout.Wires[0].B.Hole);
        Assert.Equal(cable.End, AutoPlace3D.Route(views.Layout.Wires[0], views.Circuit, views.Layout, views.Catalog)!.End);
        StudentTestSupport.AssertConsistent(views);

        views.Undo();
        Assert.Equal(3, views.Layout.Boards.Count);
        Assert.Equal(H("c", 5, 2), views.Layout.PlacementOf(led)!.Anchor);

        // La única placa no se quita.
        var single = new CircuitViews(TestCatalog.Create());
        Assert.False(single.RemoveBoard(0));
        Assert.Equal("El montaje necesita al menos una protoboard.", single.Notice);
        Assert.False(single.History.CanUndo);
    }

    [Theory]
    [InlineData(0.25f, 0.12f, 0)]
    [InlineData(-0.3f, 0.1f, 90)]
    [InlineData(0.1f, -0.2f, 180)]
    [InlineData(0.3f, 0.3f, 270)]
    public void Moving_a_board_carries_what_is_plugged_in_it_and_keeps_the_circuit(float x, float z, float rotation)
    {
        var views = TwoBoards();
        var r = views.AddComponent("resistencia_330", anchor3D: H("c", 10, 1));
        var led = views.AddComponent("led_5mm_rojo", anchor3D: H("e", 13, 1));
        var dip = views.AddComponent("dip8", anchor3D: H("e", 30, 1), rotation3D: 0);
        views.Connect3D(Terminal.Of(H("a", 1)), Terminal.Of(H("a", 10, 1)), "rojo");
        _ = views.Schematic;
        var holes = Holes(views);
        string circuit = string.Join("|", views.Circuit.Wires);
        Assert.NotEmpty(views.Circuit.Wires);

        Assert.True(views.MoveBoard(1, new Vector3(x, 0, z), rotation));

        Assert.Equal("mover la protoboard 2", views.History.UndoLabel);
        Assert.Equal(holes, Holes(views));
        Assert.Equal(circuit, string.Join("|", views.Circuit.Wires));
        var board = views.Layout.NewBoard()!;
        foreach (var reference in new[] { r, led, dip })
        {
            var p = views.Layout.PlacementOf(reference)!;
            var def = views.Catalog.Get(views.Circuit.Component(reference).DefinitionId);
            Assert.Equal(AutoPlace3D.PlacementAt(board, def, reference, p.Anchor!.Value, p.RotationDegrees), p);
            // Cada pata sigue sobre su hueco.
            foreach (var (pin, hole) in AutoPlace3D.PinHoles(board, p, views.Circuit, views.Catalog))
            {
                var at = AutoPlace3D.PinPosition(p, def.Pin(pin)).Position;
                var over = board.Position(hole);
                Assert.Equal(0, MathF.Abs(at.X - over.X) + MathF.Abs(at.Z - over.Z), 4);
            }
        }
        Assert.Equal(rotation, views.Layout.PlacementOf(r)!.RotationDegrees);
        Assert.Equal(board.Position(H("a", 10, 1)), AutoPlace3D.Route(views.Layout.Wires[0], views.Circuit, views.Layout, views.Catalog)!.End);
        StudentTestSupport.AssertConsistent(views);
        views.Undo();
        Assert.Equal(holes, Holes(views));
        Assert.Equal(0, views.Layout.PlacementOf(r)!.RotationDegrees);
    }

    private static string Holes(CircuitViews views) =>
        string.Join(" ", views.Layout.Placements.SelectMany(p => AutoPlace3D.PinHoles(views.Layout.NewBoard(), p, views.Circuit, views.Catalog).Select(x => $"{p.Reference}.{x.Pin}={x.Hole}")));

    [Fact]
    public void A_leg_half_a_pitch_from_two_rail_holes_plugs_into_the_same_one_wherever_the_board_is()
    {
        // En la 400 los rieles van corridos medio paso de las columnas: la pata de una resistencia vertical desde la fila j queda justo entre dos huecos del riel y entra en el de columna menor.
        var def = TestCatalog.Create().Get("resistencia_330");
        var random = new Random(7);
        for (var i = 0; i < 60; i++)
        {
            int quarter = random.Next(4);
            var set = new BoardSet([new(BreadboardKind.Points830), new(BreadboardKind.Points400, new Vector3(random.NextSingle() - 0.5f, 0, 0.2f + random.NextSingle()), 90 * quarter)]);
            var placed = AutoPlace3D.PlacementAt(set, def, "R1", H("j", 10, 1), 90 * quarter + 90);
            var holes = AutoPlace3D.PinHoles(set, placed, def, 2).ToDictionary(x => x.Pin, x => x.Hole);
            Assert.Equal(H("j", 10, 1), holes["1"]);
            Assert.True(H("top-", 8, 1) == holes["2"], $"placa {i}: la pata 2 cae en {holes["2"]}");
        }
    }

    [Fact]
    public void A_board_cannot_be_moved_onto_another()
    {
        var views = TwoBoards();
        string before = AssemblyJson.Write(views.Assembly);
        Assert.False(views.MoveBoard(1, new Vector3(0.01f, 0, 0.01f), 0));
        Assert.Equal("Ahí pisa a otra protoboard.", views.Notice);
        Assert.Equal(before, AssemblyJson.Write(views.Assembly));
        Assert.False(views.MoveBoard(5, Vector3.Zero, 0));
    }

    [Fact]
    public void A_board_dropped_near_another_snaps_side_by_side_and_aligned()
    {
        var first = new BoardPlacement(BreadboardKind.Points830);
        var boards = new List<BoardPlacement> { first, new(BreadboardKind.Points830, new Vector3(0.3f, 0, 0.3f)) };

        // A 5 mm del borde largo y 4 mm descentrada: queda pegada y centrada.
        var near = BoardSet.Snap(boards, 1, boards[1] with { Position = new Vector3(0.004f, 0, 0.055f + 0.005f) });
        Assert.Equal(new Vector3(0, 0, 0.055f), near.Position);
        // Solapando un poco también se pega por fuera.
        Assert.Equal(new Vector3(0, 0, -0.055f), BoardSet.Snap(boards, 1, boards[1] with { Position = new Vector3(-0.003f, 0, -0.052f) }).Position);
        // Por el lado corto, enrasada.
        var side = BoardSet.Snap(boards, 1, boards[1] with { Position = new Vector3(0.165f + 0.006f, 0, 0.002f) });
        Assert.Equal(0.165f, side.Position.X, 5);
        Assert.Equal(0, side.Position.Z, 5);
        // Descentrada más que el imán: se pega pero corre a paso de hueco, para que las columnas sigan en la misma rejilla.
        var shifted = BoardSet.Snap(boards, 1, boards[1] with { Position = new Vector3(0.0519f, 0, 0.058f) });
        Assert.Equal(0.055f, shifted.Position.Z, 5);
        Assert.Equal(20 * Breadboard.Pitch, shifted.Position.X, 5);
        // Una 400 girada 90° se pega al lado corto de la 830.
        var turned = BoardSet.Snap(boards, 1, new BoardPlacement(BreadboardKind.Points400, new Vector3(0.0825f + 0.0275f + 0.004f, 0, 0.003f), 90));
        Assert.Equal(0.0825f + 0.0275f, turned.Position.X, 5);
        Assert.False(BoardSet.Overlap(first, turned));
        // Una 400 junto al extremo derecho del lado largo de la 830: se enrasan los bordes derechos, como los izquierdos.
        var flush = BoardSet.Snap(boards, 1, new BoardPlacement(BreadboardKind.Points400, new Vector3(0.0405f, 0, 0.055f + 0.004f)));
        Assert.Equal(0.0825f - 0.0415f, flush.Position.X, 5);
        Assert.Equal(0.055f, flush.Position.Z, 5);
        Assert.Equal(-(0.0825f - 0.0415f), BoardSet.Snap(boards, 1, new BoardPlacement(BreadboardKind.Points400, new Vector3(-0.0405f, 0, 0.055f + 0.004f))).Position.X, 5);
        // Lejos, queda donde se soltó.
        var far = boards[1] with { Position = new Vector3(0.05f, 0, 0.12f) };
        Assert.Equal(far, BoardSet.Snap(boards, 1, far));
    }

    [Fact]
    public void Changing_the_kind_of_a_board_touches_only_that_board_and_replugs_its_pieces()
    {
        var views = TwoBoards();
        var r = views.AddComponent("resistencia_330", anchor3D: H("c", 10, 1));
        var far = views.AddComponent("resistencia_330", anchor3D: H("c", 50, 1));

        Assert.False(views.SetBoard(BreadboardKind.Points400, false, index: 1));
        Assert.Contains(far, views.Notice, StringComparison.Ordinal);
        views.RemoveComponent(far);
        Assert.True(views.SetBoard(BreadboardKind.Points400, true, index: 1));

        Assert.Equal(new[] { BreadboardKind.Points830, BreadboardKind.Points400 }, views.Layout.Boards.Select(b => b.Kind));
        Assert.Equal(new[] { false, true }, views.Layout.Boards.Select(b => b.SplitRails));
        // La columna 10 de una 400 no está donde la de una 830: la pieza se vuelve a clavar en su hueco.
        var board = views.Layout.NewBoard()!;
        var p = views.Layout.PlacementOf(r)!;
        Assert.Equal(AutoPlace3D.PlacementAt(board, views.Catalog.Get("resistencia_330"), r, H("c", 10, 1), 0), p);
        StudentTestSupport.AssertConsistent(views);
    }

    [Fact]
    public void Guide_validator_accepts_a_hole_of_the_second_board_only_if_the_assembly_has_it()
    {
        const string json = """
            {
              "version": 1,
              "title": "Dos placas",
              "steps": [
                { "kind": "Place", "text": "Resistencia en la segunda placa.", "reference": "R1", "definitionId": "resistencia_330", "suggestedHole": "2:c10" },
                { "kind": "Place", "text": "Otra fuera.", "reference": "R2", "definitionId": "resistencia_330", "suggestedHole": "2:c62" },
                { "kind": "Check", "text": "Listo." }
              ]
            }
            """;
        var catalog = TestCatalog.Create();
        var one = GuideValidator.Validate(json, catalog);
        Assert.Equal(new[] { "paso 1: el hueco 2:c10 es de la placa 2 y el montaje tiene 1.", "paso 2: el hueco 2:c62 es de la placa 2 y el montaje tiene 1." }, one.Select(e => e.Message));
        var two = GuideValidator.Validate(json, catalog, new BoardSet([new(BreadboardKind.Points830), new(BreadboardKind.Points400, new Vector3(0, 0, 0.055f))]));
        Assert.Equal("paso 2: el hueco 2:c62 no existe en la 400.", Assert.Single(two).Message);
        Assert.Equal(H("c", 10, 1), GuideJson.Read(json).Steps.Select(s => GuideStep.ParseHole(s.SuggestedHole ?? "a1")).First());
    }

    [Fact]
    public void The_mouse_places_and_wires_on_the_second_board()
    {
        var s = new EditorSession(TestCatalog.Create());
        Assert.Equal(1, s.AddBoard(BreadboardKind.Points400));
        Assert.Equal(2, s.Board.Boards.Count);
        s.BeginPlace("resistencia_330");
        var over = StudentTestSupport.Over(s.Board, H("c", 10, 1));
        s.MoveCursor(over);
        Assert.Equal(H("c", 10, 1), s.Ghost!.Anchor);
        Assert.Equal(H("c", 10, 1), s.HoverHole);
        Assert.All(s.HoverNet, h => Assert.Equal(1, h.Board));
        s.Click(over);
        var r = s.Selected!;
        Assert.Equal(H("c", 10, 1), s.Views.Layout.PlacementOf(r)!.Anchor);
        Assert.Equal(1, s.BoardAt(over));

        s.BeginWire();
        s.Click(StudentTestSupport.Over(s.Board, H("a", 3)));
        s.Click(StudentTestSupport.Over(s.Board, H("a", 10, 1)));
        var wire = Assert.Single(s.Views.Layout.Wires);
        Assert.Equal((H("a", 3), H("a", 10, 1)), (wire.A.Hole, wire.B.Hole));
        StudentTestSupport.AssertConsistent(s.Views);
    }

    [Fact]
    public void The_mouse_moves_a_board_with_the_magnet_turns_it_and_undoes_in_one_step()
    {
        var s = new EditorSession(TestCatalog.Create());
        s.AddBoard(BreadboardKind.Points830);
        var r = s.Views.AddComponent("resistencia_330", anchor3D: H("c", 10, 1));
        s.ViewsChanged();
        Assert.False(s.BeginMoveBoard(7));
        Assert.True(s.BeginMoveBoard(1));
        Assert.Equal((EditorMode.Move, 1), (s.Mode, s.MovingBoard));

        // Encima de la primera no se suelta.
        var onFirst = new Ray(new System.Numerics.Vector3(0.01f, 0.1f, 0.01f), new System.Numerics.Vector3(0, -1, 0));
        s.MoveCursor(onFirst);
        s.Click(onFirst);
        Assert.Equal("Ahí pisa a otra protoboard.", s.Notice);
        Assert.Equal(EditorMode.Move, s.Mode);

        // Cerca del borde de arriba de la primera: el fantasma ya está pegado.
        var near = new Ray(new System.Numerics.Vector3(0.003f, 0.1f, -0.061f), new System.Numerics.Vector3(0, -1, 0));
        s.MoveCursor(near);
        Assert.Equal(new Vector3(0, 0, -0.055f), s.BoardGhost!.Position);
        s.Click(near);
        Assert.Equal((EditorMode.Select, (int?)null), (s.Mode, s.MovingBoard));
        Assert.Equal(new Vector3(0, 0, -0.055f), s.Views.Layout.Boards[1].Position);
        Assert.Equal(s.Board.Position(H("c", 10, 1)).Z, s.Views.Layout.PlacementOf(r)!.Position.Z, 5);

        Assert.True(s.BeginMoveBoard(1));
        var away = new Ray(new System.Numerics.Vector3(0.3f, 0.1f, 0.2f), new System.Numerics.Vector3(0, -1, 0));
        s.MoveCursor(away);
        s.Rotate();
        Assert.Equal(90, s.BoardGhost!.RotationDegrees);
        s.Click(away);
        Assert.Equal(new BoardPlacement(BreadboardKind.Points830, new Vector3(0.3f, 0, 0.2f), 90), s.Views.Layout.Boards[1]);
        Assert.Equal(90, s.Views.Layout.PlacementOf(r)!.RotationDegrees);
        s.Undo();
        Assert.Equal(new Vector3(0, 0, -0.055f), s.Views.Layout.Boards[1].Position);
        s.BeginMoveBoard(1);
        s.Cancel();
        Assert.Null(s.BoardGhost);
        StudentTestSupport.AssertConsistent(s.Views);
    }

    [Fact]
    public void A_board_cannot_grow_onto_its_neighbour()
    {
        var views = new CircuitViews(TestCatalog.Create());
        Assert.True(views.SetBoard(BreadboardKind.Points400, false));
        views.AddBoard(BreadboardKind.Points400, at: new BoardPlacement(BreadboardKind.Points400, new Vector3(0.083f, 0, 0)));
        string before = AssemblyJson.Write(views.Assembly);

        Assert.False(views.SetBoard(BreadboardKind.Points830, false));

        Assert.Equal("Con ese tamaño pisa a otra protoboard: sepáralas antes de cambiar.", views.Notice);
        Assert.Equal(before, AssemblyJson.Write(views.Assembly));
        // Partir los rieles no cambia el tamaño: sigue valiendo.
        Assert.True(views.SetBoard(BreadboardKind.Points400, true));
    }

    [Fact]
    public void Moving_a_board_leaves_alone_a_piece_anchored_outside_it()
    {
        var views = new CircuitViews(TestCatalog.Create());
        var r = views.AddComponent("resistencia_330", anchor3D: H("c", 10));
        // Como en un montaje.json escrito a mano: el ancla no existe en la placa.
        var outside = views.Layout.PlacementOf(r)! with { Anchor = H("c", 70) };
        views.Layout.Place(outside);

        Assert.True(views.MoveBoard(0, new Vector3(0.05f, 0, 0), 90));

        Assert.Equal(outside, views.Layout.PlacementOf(r));
        Assert.Equal(90, views.Layout.Boards[0].RotationDegrees);
    }

    [Fact]
    public void The_tag_of_a_board_goes_beside_a_free_edge_and_inside_the_scene_bounds()
    {
        var session = new EditorSession(TestCatalog.Create());
        int second = session.AddBoard(BreadboardKind.Points830);
        // Extremo con extremo: el borde izquierdo de la placa 2 es la placa 1.
        Assert.True(session.Views.MoveBoard(second, new Vector3(0.165f, 0, 0), 0));
        session.ViewsChanged();
        var board = session.Board;

        Assert.Equal(-0.0825f - 0.012f, board.TagSpot(0).X, 5);
        Assert.Equal(0.165f + 0.0825f + 0.012f, board.TagSpot(1).X, 5);
        Assert.Equal(0, board.TagSpot(1).Z, 5);
        var scene = session.SceneBounds();
        foreach (var b in board.Boards)
        {
            Assert.True(scene.Min.X <= b.Bounds.Min.X && scene.Max.X >= b.Bounds.Max.X && scene.Min.Z <= b.Bounds.Min.Z && scene.Max.Z >= b.Bounds.Max.Z, $"La placa {b.Index + 1} no entra en el encuadre.");
            var tag = board.TagSpot(b.Index);
            Assert.True(scene.Min.X <= tag.X - BoardSet.TagWidth / 2 && scene.Max.X >= tag.X + BoardSet.TagWidth / 2, $"El rótulo de la placa {b.Index + 1} no entra en el encuadre.");
        }
    }

    [Fact]
    public void Undoing_a_board_drops_the_hover_over_its_holes()
    {
        var session = new EditorSession(TestCatalog.Create());
        int second = session.AddBoard(BreadboardKind.Points830);
        session.MoveCursor(StudentTestSupport.Over(session.Board, H("c", 10, second)));
        Assert.Equal(H("c", 10, second), session.HoverHole);
        Assert.Contains(H("a", 10, second), session.HoverNet);

        session.Undo();

        Assert.Null(session.HoverHole);
        Assert.Empty(session.HoverNet);
        // Y al abrir otro montaje de una sola placa, igual.
        session.Redo();
        session.MoveCursor(StudentTestSupport.Over(session.Board, H("c", 10, second)));
        session.Clear();
        Assert.Empty(session.HoverNet);
    }
}
