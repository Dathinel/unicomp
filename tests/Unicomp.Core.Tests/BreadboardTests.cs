// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Circuit;
using Unicomp.Core.Editor;
using Unicomp.Core.Geometry;
using Unicomp.Core.Nets;

namespace Unicomp.Core.Tests;

public class BreadboardTests
{
    [Fact]
    public void KindOf_reads_the_catalog_id_and_Clear_starts_the_new_assembly_on_that_board()
    {
        Assert.Equal(BreadboardKind.Points400, Breadboard.KindOf("Protoboard_400"));
        Assert.Equal(BreadboardKind.Points830, Breadboard.KindOf("protoboard_830"));
        Assert.Null(Breadboard.KindOf("Protoboard_170"));
        Assert.Null(Breadboard.KindOf(null));

        var s = new EditorSession(TestCatalog.Create());
        s.Views.AddComponent("resistencia_330", anchor3D: new Hole("c", 20));
        s.Clear(BreadboardKind.Points400);
        Assert.Empty(s.Views.Circuit.Components);
        Assert.Equal((BreadboardKind.Points400, 30), (s.Views.Layout.Board, s.Board.Boards[0].Columns));
        Assert.False(s.Views.History.CanUndo);
        s.Clear();
        Assert.Equal(BreadboardKind.Points830, s.Views.Layout.Board);
    }

    [Theory]
    [InlineData(BreadboardKind.Points830, 830, 130)]
    [InlineData(BreadboardKind.Points400, 400, 64)]
    public void Every_hole_falls_in_exactly_one_net(BreadboardKind kind, int holes, int nets)
    {
        var board = new Breadboard(kind);
        var all = board.Holes().ToList();
        Assert.Equal(holes, all.Count);
        Assert.Equal(holes, board.HoleCount);
        Assert.Equal(holes, all.Distinct().Count());
        var netIds = all.Select(board.NetOf).ToList();
        Assert.Equal(nets, netIds.Distinct().Count());
        Assert.Equal(nets, board.NetCount);
        Assert.All(netIds, id => Assert.InRange(id, 1, nets));
        // Cada red de las tiras tiene 5 huecos; cada riel, todos los suyos.
        var sizes = netIds.GroupBy(id => id).Select(g => g.Count()).ToList();
        Assert.Equal(board.Columns * 2, sizes.Count(s => s == 5));
        Assert.Equal(4, sizes.Count(s => s == board.RailHoles));
    }

    [Fact]
    public void Column_sides_are_separate_and_rails_are_shared()
    {
        var board = new Breadboard(BreadboardKind.Points830);
        Assert.Equal(board.NetOf(new Hole("a", 7)), board.NetOf(new Hole("e", 7)));
        Assert.NotEqual(board.NetOf(new Hole("e", 7)), board.NetOf(new Hole("f", 7)));
        Assert.NotEqual(board.NetOf(new Hole("a", 7)), board.NetOf(new Hole("a", 8)));
        Assert.Equal(board.NetOf(new Hole("bot-", 1)), board.NetOf(new Hole("bot-", 50)));
        Assert.NotEqual(board.NetOf(new Hole("bot-", 1)), board.NetOf(new Hole("bot+", 1)));
        Assert.Throws<ArgumentOutOfRangeException>(() => board.NetOf(new Hole("k", 1)));
        Assert.Throws<ArgumentOutOfRangeException>(() => board.NetOf(new Hole("a", 64)));
    }

    [Fact]
    public void Split_rails_break_each_rail_in_two_nets_at_the_middle()
    {
        var board = new Breadboard(BreadboardKind.Points830) { SplitRails = true };
        Assert.Equal(board.NetOf(new Hole("top+", 1)), board.NetOf(new Hole("top+", 25)));
        Assert.NotEqual(board.NetOf(new Hole("top+", 25)), board.NetOf(new Hole("top+", 26)));
        Assert.Equal(board.NetOf(new Hole("top+", 26)), board.NetOf(new Hole("top+", 50)));
        Assert.NotEqual(board.NetOf(new Hole("top+", 26)), board.NetOf(new Hole("bot+", 26)));
        Assert.Equal(134, board.NetCount);
        Assert.Equal(134, board.Holes().Select(board.NetOf).Distinct().Count());
    }

    [Fact]
    public void Hole_positions_follow_the_library_geometry()
    {
        var board = new Breadboard(BreadboardKind.Points830);
        var a1 = board.Position(new Hole("a", 1));
        var a2 = board.Position(new Hole("a", 2));
        Assert.Equal(Breadboard.Pitch, a2.X - a1.X, 1e-6f);
        // Catálogo: columna 1 en x0_mm = -78,74; fila a en y = -13,97 de Blender (= +z en glTF); riel rojo superior en 21,59.
        Assert.Equal(-0.07874f, a1.X, 1e-6f);
        Assert.Equal(0.01397f, a1.Z, 1e-6f);
        Assert.Equal(-0.00381f, board.Position(new Hole("f", 1)).Z, 1e-6f);
        Assert.Equal(0.00381f, board.Position(new Hole("e", 1)).Z, 1e-6f);
        Assert.Equal(-0.02159f, board.Position(new Hole("top+", 1)).Z, 1e-6f);
        Assert.Equal(-0.07366f, board.Position(new Hole("top+", 1)).X, 1e-6f);
        Assert.Equal(-0.05842f, board.Position(new Hole("top+", 6)).X, 1e-6f);
        Assert.Equal(0.07366f, board.Position(new Hole("top+", 50)).X, 1e-6f);
        var (nearest, distance) = board.NearestHole(new Vector3(-0.0780f, 0.004f, 0.0135f));
        Assert.Equal(new Hole("a", 1), nearest);
        Assert.InRange(distance, 0, 0.001f);
        var rail = board.NearestRailHole("bot-", 34);
        Assert.InRange(MathF.Abs(board.Position(rail).X - board.Position(new Hole("a", 34)).X), 0, Breadboard.Pitch);
    }

    /// <summary>La búsqueda vieja (recorrer los 830 huecos), que queda solo aquí como referencia de NearestHole.</summary>
    internal static (Hole Hole, float Distance) NearestHoleByBruteForce(Breadboard board, Vector3 point)
    {
        var best = new Hole("a", 1);
        var bestDistance = float.MaxValue;
        foreach (var h in board.Holes())
        {
            var p = board.Position(h);
            var d = MathF.Sqrt((p.X - point.X) * (p.X - point.X) + (p.Z - point.Z) * (p.Z - point.Z));
            if (d < bestDistance - Breadboard.TieDistance) (best, bestDistance) = (h, d);
        }
        return (best, bestDistance);
    }

    [Theory]
    [InlineData(BreadboardKind.Points830)]
    [InlineData(BreadboardKind.Points400)]
    public void NearestHole_matches_the_brute_force_search_on_random_points(BreadboardKind kind)
    {
        var board = new Breadboard(kind);
        var holes = board.Holes().ToList();
        var random = new Random(830);
        for (int i = 0; i < 1000; i++)
        {
            // Por toda la mesa (también lejos de la protoboard), a menos de medio paso de un hueco (donde se decide la pata) y en los empates exactos a medio paso.
            var hole = board.Position(holes[random.Next(holes.Count)]);
            var point = (i % 4) switch
            {
                0 => new Vector3(random.NextSingle() * 0.4f - 0.2f, 0, random.NextSingle() * 0.12f - 0.06f),
                1 => hole + new Vector3(Breadboard.Pitch / 2, 0, 0),
                2 => hole + new Vector3((random.NextSingle() - 0.5f) * Breadboard.Pitch, 0.004f, (random.NextSingle() - 0.5f) * Breadboard.Pitch),
                _ => hole + new Vector3(0, 0, Breadboard.Pitch / 2),
            };
            Assert.Equal(NearestHoleByBruteForce(board, point), board.NearestHole(point));
        }
        Assert.Equal((new Hole("a", 1), float.MaxValue), board.NearestHole(new Vector3(float.NaN, 0, 0)));
    }

    [Fact]
    public void Hole_describes_itself_for_the_status_bar()
    {
        Assert.Equal("Fila c · columna 12", new Hole("c", 12).Describe());
        Assert.Equal("Riel + superior · 5", new Hole("top+", 5).Describe());
        Assert.Equal("Riel − inferior · 50", new Hole("bot-", 50).Describe());
    }

    [Fact]
    public void NetBuilder_joins_pins_by_board_wires_and_female_headers()
    {
        var b = new NetBuilder(new Breadboard(BreadboardKind.Points830));
        var r1 = new PinRef("R1", "1");
        var r2 = new PinRef("R1", "2");
        var led = new PinRef("LED1", "A");
        var hdr = new PinRef("U1", "G2");
        b.Plug(r1, new Hole("b", 10));
        b.Plug(r2, new Hole("b", 14));
        b.Plug(led, new Hole("c", 14));                                    // misma columna que R1.2
        b.Wire(Terminal.Of(new Hole("e", 10)), Terminal.Of(hdr));           // Dupont de un hueco a un header hembra
        var nets = b.Build();
        Assert.Equal(2, nets.Count);
        Assert.True(b.Connected(r1, hdr));
        Assert.True(b.Connected(r2, led));
        Assert.False(b.Connected(r1, r2));
    }
}
