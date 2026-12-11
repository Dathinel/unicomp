// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Layout3D;
using Unicomp.Core.Sync;

namespace Unicomp.Core.Tests;

public sealed class MontageReviewTests
{
    [Fact]
    public void Automatic_table_placement_uses_the_empty_corner_of_a_turned_body()
    {
        var catalog = StudentTestSupport.ExportedCatalog();
        var views = new CircuitViews(catalog);
        var supply = catalog.Get("Fuente_12V_5A");
        var source = views.AddComponent(supply.Id, rotation3D: 45,
            free3D: AutoPlace3D.OnTable(supply, "?", -0.15f, 0, 45).Position);
        var resistor = catalog.Get("Resistencia_330");
        var body = views.Layout.PlacementOf(source)!;

        var placed = AutoPlace3D.FreeStanding(resistor, "R1", views.Circuit, views.Layout, catalog);

        Assert.Null(placed.Anchor);
        Assert.False(AutoPlace3D.FloorOf(supply, body)!.Value.Overlaps(AutoPlace3D.FloorOf(resistor, placed)!.Value));
        var envelope = AutoPlace3D.BoxOf(supply, body)!.Value;
        var box = AutoPlace3D.BoxOf(resistor, placed)!.Value;
        Assert.True(envelope.Min.X < box.Max.X && box.Min.X < envelope.Max.X && envelope.Min.Z < box.Max.Z && box.Min.Z < envelope.Max.Z,
            $"El sitio más cercano está en una esquina vacía de la envolvente, pero se dejó en {placed.Position}.");
        Assert.DoesNotContain(views.Layout.Boards, b => AutoPlace3D.FloorOf(resistor, placed)!.Value.Overlaps(Core.Nets.BoardSet.Floor(b)));
    }
}
