// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Circuit;
using Unicomp.Core.Editor;
using Unicomp.Core.Layout3D;
using Unicomp.Core.Nets;
using Unicomp.Core.Serialization;
using Unicomp.Core.Sync;

namespace Unicomp.Core.Tests;

public class StudentAutoPlaceTests
{
    [Theory]
    [InlineData(false, BreadboardKind.Points400)]
    [InlineData(true, BreadboardKind.Points400)]
    [InlineData(false, BreadboardKind.Points830)]
    [InlineData(true, BreadboardKind.Points830)]
    public void Filling_a_partly_placed_connected_schematic_is_stable_even_after_undo(bool undo, BreadboardKind board)
    {
        const int repetitions = 10;
        var views = new CircuitViews(TestCatalog.Create(), new Assembly { Layout3D = { Board = board } });
        var r = views.AddComponent("resistencia_330", anchor3D: new Hole("c", 3));
        var led = views.AddComponent("led_5mm_rojo");
        views.Connect(new PinRef(r, "2"), new PinRef(led, "A"), "amarillo");
        views.SetNotes(r, "ensayo");
        if (undo) views.Undo();
        AutoPlace3D.Fill(views.Circuit, views.Layout, views.Catalog);
        _ = views.Schematic;
        var expected = AssemblyJson.Write(views.Assembly);
        var versions = (views.ElectricalVersion, views.VisualVersion, views.WarningsVersion);
        for (var i = 0; i < repetitions; i++)
        {
            AutoPlace3D.Fill(views.Circuit, views.Layout, views.Catalog);
            StudentTestSupport.AssertConsistent(views);
            Assert.Equal(expected, AssemblyJson.Write(views.Assembly));
        }
        Assert.Equal(2, views.Layout.Placements.Count);
        Assert.Single(views.Layout.Wires);
        Assert.Equal(versions, (views.ElectricalVersion, views.VisualVersion, views.WarningsVersion));
        Assert.Equal(undo, views.History.CanRedo);
    }

    [Fact]
    public void Full_board_keeps_every_existing_placement_and_leaves_what_did_not_fit_on_the_table()
    {
        const int repetitions = 10;
        var catalog = TestCatalog.Create();
        var assembly = new Assembly { Layout3D = { Board = BreadboardKind.Points400 } };
        var board = assembly.Layout3D.NewBoard()!;
        int index = 0;
        foreach (string row in new[] { "c", "h" })
            for (int column = 1; column <= 26; column += 5)
            {
                string reference = "R" + ++index;
                assembly.Circuit.Components.Add(new(reference, "resistencia_330"));
                assembly.Layout3D.Place(AutoPlace3D.PlacementAt(board, catalog.Get("resistencia_330"), reference, new Hole(row, column), 0));
            }
        // Todas las tiras, incluidas las que no ocupan las resistencias, quedan reservadas por un cable.
        foreach (string row in new[] { "a", "j" })
            for (int column = 1; column <= 30; column++)
                assembly.Layout3D.AddWire(Terminal.Of(new Hole(row, column)), Terminal.Of(new Hole(row == "a" ? "b" : "i", column)), "verde");
        var session = new EditorSession(catalog, assembly);
        session.Settle();
        using var live = session.Live;
        var placements = session.Views.Layout.Placements.ToArray();
        var added = session.Views.AddComponent("resistencia_330");
        _ = session.Views.Schematic;
        string expected = AssemblyJson.Write(session.Views.Assembly);
        for (int i = 0; i < repetitions; i++) AutoPlace3D.Fill(session.Views.Circuit, session.Views.Layout, catalog);
        Assert.Equal(placements, session.Views.Layout.Placements.Where(p => p.Reference != added));
        // Lo que no cabe queda suelto en la mesa, fuera de la placa, y ya no hay nada «sin sitio».
        var loose = session.Views.Layout.PlacementOf(added)!;
        Assert.Null(loose.Anchor);
        Assert.Null(session.Views.Layout.NewBoard()!.BoardAt(loose.Position));
        Assert.Empty(session.Unplaced);
        Assert.Null(session.UnplacedNotice);
        Assert.Equal(expected, AssemblyJson.Write(session.Views.Assembly));
        session.Undo();
        session.Settle();
        Assert.Empty(session.Unplaced);
        Assert.Equal(placements, session.Views.Layout.Placements);
        Assert.DoesNotContain(session.Views.Circuit.Components, c => c.Reference == added);
    }
}
