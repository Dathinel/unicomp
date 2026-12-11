// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Circuit;
using Unicomp.Core.Editor;
using Unicomp.Core.Geometry;
using Unicomp.Core.Layout3D;
using Unicomp.Core.Nets;
using Unicomp.Core.Sync;

namespace Unicomp.Core.Tests;

/// <summary>Pregunta 22 de pendientes.md: en una tira que comparten varias patas, el cable nacido de una conexión solo sigue a las piezas de esa conexión; mover otra pieza la suelta y se avisa, no recablea en silencio.</summary>
public class SharedStripTests
{
    private static PinRef P(string reference, string pin) => new(reference, pin);

    /// <summary>La tira 14 (a-e) con tres patas: R1.2 (c14), R2.1 (b14) y LED.A (d14); R3 aparte en la 30, unida a R2.1 por una conexión del esquema.</summary>
    private static CircuitViews Node(out string r1, out string r2, out string led, out string r3, out Wire connection)
    {
        var views = new CircuitViews(TestCatalog.Create());
        r1 = views.AddComponent("resistencia_330", anchor3D: new Hole("c", 10));
        r2 = views.AddComponent("resistencia_330", anchor3D: new Hole("b", 14));
        led = views.AddComponent("led_5mm_rojo", anchor3D: new Hole("d", 13));
        r3 = views.AddComponent("resistencia_330", anchor3D: new Hole("c", 30));
        connection = views.Connect(P(r3, "1"), P(r2, "1"), "verde");
        var cable = Assert.Single(views.Layout.Wires);
        Assert.Equal(connection.Id, cable.CircuitWireId);
        Assert.Equal((30, 14), (cable.A.Hole!.Value.Column, cable.B.Hole!.Value.Column));
        return views;
    }

    private static bool Joined(CircuitViews views, PinRef a, PinRef b)
    {
        var nodes = CircuitAnalysis.Nodes(views.Circuit, views.Catalog);
        return nodes.Node(a) == nodes.Node(b);
    }

    [Fact]
    public void Moving_another_piece_of_the_strip_leaves_the_cable_with_its_connection_and_warns()
    {
        var views = Node(out var r1, out var r2, out var led, out var r3, out var connection);
        Assert.True(Joined(views, P(r3, "1"), P(r1, "2")));

        views.Place3D(r1, new Hole("c", 50));

        // El cable sigue en la tira 14, enlazado a su conexión: R3 sigue unida a R2 y al LED.
        var cable = Assert.Single(views.Layout.Wires);
        Assert.Equal(14, cable.B.Hole!.Value.Column);
        Assert.Equal(connection.Id, cable.CircuitWireId);
        Assert.Contains(views.Circuit.Wires, w => w.Id == connection.Id);
        Assert.True(Joined(views, P(r3, "1"), P(r2, "1")));
        Assert.True(Joined(views, P(r3, "1"), P(led, "A")));
        // R1 es la que se fue: pierde la tira y se dice.
        Assert.False(Joined(views, P(r1, "2"), P(r2, "1")));
        Assert.False(Joined(views, P(r1, "2"), P(r3, "1")));
        Assert.NotNull(views.Notice);
        Assert.StartsWith($"Al mover {r1} ", views.Notice, StringComparison.Ordinal);
        Assert.Contains($"{r1}.2", views.Notice, StringComparison.Ordinal);
        StudentTestSupport.AssertConsistent(views);

        views.Undo();
        Assert.True(Joined(views, P(r1, "2"), P(r2, "1")));
        Assert.Null(views.Notice);
    }

    [Fact]
    public void Moving_a_piece_of_the_connection_takes_the_cable_with_its_leg()
    {
        var views = Node(out var r1, out var r2, out var led, out var r3, out var connection);

        views.Place3D(r2, new Hole("b", 44));

        var cable = Assert.Single(views.Layout.Wires);
        Assert.Equal(44, cable.B.Hole!.Value.Column);
        Assert.Equal(connection.Id, cable.CircuitWireId);
        Assert.True(Joined(views, P(r3, "1"), P(r2, "1")));
        // Las que se quedan en la tira 14 siguen unidas entre sí, ya sin R2 ni R3.
        Assert.True(Joined(views, P(r1, "2"), P(led, "A")));
        Assert.False(Joined(views, P(r1, "2"), P(r2, "1")));
        Assert.Contains($"{r2}.1", views.Notice, StringComparison.Ordinal);
        StudentTestSupport.AssertConsistent(views);
    }

    [Fact]
    public void A_hand_laid_cable_stays_in_a_shared_strip_and_follows_a_leg_that_is_alone()
    {
        var views = new CircuitViews(TestCatalog.Create());
        var r1 = views.AddComponent("resistencia_330", anchor3D: new Hole("c", 10));
        var r2 = views.AddComponent("resistencia_330", anchor3D: new Hole("b", 14));
        views.Connect3D(Terminal.Of(new Hole("a", 14)), Terminal.Of(new Hole("top+", 3)), "rojo");
        views.Connect3D(Terminal.Of(new Hole("a", 10)), Terminal.Of(new Hole("top-", 3)), "negro");

        views.Place3D(r1, new Hole("c", 40));

        // En la 14 queda la pata de R2: el cable al riel + no se va. En la 10 R1.1 estaba sola: su cable al riel − va con ella.
        Assert.Equal(new Hole("a", 14), views.Layout.Wires[0].A.Hole);
        Assert.Equal(new Hole("a", 40), views.Layout.Wires[1].A.Hole);
        Assert.Contains($"{r1}.2", views.Notice, StringComparison.Ordinal);
        StudentTestSupport.AssertConsistent(views);
    }

    [Fact]
    public void Moving_a_piece_that_shares_nothing_says_nothing_and_the_session_shows_the_warning_when_it_does()
    {
        var s = new EditorSession(TestCatalog.Create());
        var r1 = s.Views.AddComponent("resistencia_330", anchor3D: new Hole("c", 10));
        var r2 = s.Views.AddComponent("resistencia_330", anchor3D: new Hole("b", 14));
        var r3 = s.Views.AddComponent("resistencia_330", anchor3D: new Hole("h", 30));
        s.ViewsChanged();

        Assert.True(s.BeginMove(r3));
        var free = StudentTestSupport.Over(s.Board, new Hole("h", 40));
        s.MoveCursor(free);
        s.Click(free);
        Assert.Null(s.Notice);

        Assert.True(s.BeginMove(r1));
        var away = StudentTestSupport.Over(s.Board, new Hole("c", 50));
        s.MoveCursor(away);
        s.Click(away);
        Assert.Equal($"Al mover {r1} se soltó la conexión {r1}.2 → {r2}.1: lo que queda en la tira no se va con la pieza.", s.Notice);
    }

    [Fact]
    public void Dragging_a_leg_out_of_the_strip_warns_like_moving_the_piece()
    {
        var views = Node(out var r1, out var r2, out var led, out var r3, out var connection);
        var session = new EditorSession(views.Catalog, views.Assembly);
        Ray Over(Hole hole) => StudentTestSupport.Over(session.Board, hole);

        // La pata 1 de R2 (la de anclaje) pasa de b14 a b12 arrastrándola: su cable la sigue y R1 y el LED se quedan sin R3.
        session.SelectReference(r2);
        session.PressAt(Over(new Hole("b", 14)), new Point2(0, 0));
        session.MoveTo(Over(new Hole("b", 12)), new Point2(40, 0));
        session.ReleaseAt(Over(new Hole("b", 12)), new Point2(40, 0));

        Assert.Equal(new Hole("b", 12), session.Views.Layout.PlacementOf(r2)!.Anchor);
        Assert.Equal(12, Assert.Single(session.Views.Layout.Wires).B.Hole!.Value.Column);
        Assert.False(Joined(session.Views, P(r1, "2"), P(r3, "1")));
        Assert.NotNull(session.Notice);
        Assert.StartsWith($"Al mover {r2} ", session.Notice, StringComparison.Ordinal);
        Assert.Contains($"{r2}.1", session.Notice, StringComparison.Ordinal);
        StudentTestSupport.AssertConsistent(session.Views);
    }

    [Fact]
    public void Changing_the_leg_span_from_the_inspector_says_what_it_lets_go()
    {
        var views = Node(out var r1, out _, out _, out _, out _);

        // R1 va de c10 a c14: con 3 huecos su pata 2 deja la tira 14.
        views.SetLegSpan(r1, 3);

        Assert.StartsWith($"Al mover {r1} ", views.Notice, StringComparison.Ordinal);
        Assert.Contains($"{r1}.2", views.Notice, StringComparison.Ordinal);
    }
}
