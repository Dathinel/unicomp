// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Numerics;
using Unicomp.App.Views.Canvas.Logic;
using Unicomp.Core.Catalog;
using Unicomp.Core.Editor;
using Unicomp.Core.Nets;
using Ray = Unicomp.Core.Geometry.Ray;

namespace Unicomp.App.Tests.Views;

public sealed class LabelLayoutTests
{
    [Fact]
    public void Pin_names_follow_the_visibility_setting()
    {
        var catalog = CatalogJson.ReadFile(Path.Combine(AppContext.BaseDirectory, "Datos", "catalogo.json"));
        var session = new EditorSession(catalog);
        using var live = session.Live;
        session.BeginPlace("Resistencia_4k7");
        var at = new Breadboard(BreadboardKind.Points830).Position(new Hole("c", 10));
        var ray = new Ray(at.ToNumerics() + Vector3.UnitY * 0.1f, -Vector3.UnitY);
        session.MoveCursor(ray);
        session.Click(ray);
        Assert.NotEmpty(LabelLayout.Pins(session, null, show: true));
        Assert.Empty(LabelLayout.Pins(session, null, show: false));
    }

    [Fact]
    public void Dense_headers_and_references_never_paint_intersecting_rectangles()
    {
        var labels = new List<LabelCandidate>();
        for (int row = 0; row < 2; row++)
            for (int pin = 0; pin < 19; pin++)
                labels.Add(new(labels.Count, new Vector2(100 + pin * 9, 180 + row * 80), new Vector2(42, 14), 1, new Vector2(0, row == 0 ? -1 : 1), 9));
        for (int r = 0; r < 12; r++)
            labels.Add(new(labels.Count, new Vector2(100 + r * 9, 215), new Vector2(24, 14), 2, Vector2.UnitY, 9));

        var placed = LabelLayout.Place(labels, new Vector2(800, 600));

        Assert.True(placed.Count >= 30);
        for (int i = 0; i < placed.Count; i++)
            for (int j = i + 1; j < placed.Count; j++)
                Assert.False(placed[i].Bounds.Overlaps(placed[j].Bounds), $"Los rótulos {placed[i].Id} y {placed[j].Id} se pisan.");
    }

    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    public void Connected_and_selected_pins_have_priority_over_an_ordinary_reference(int priority)
    {
        LabelCandidate[] labels = [
            new(0, new(100, 100), new(40, 16), 2, Vector2.Zero),
            new(1, new(100, 100), new(28, 16), priority, Vector2.Zero),
        ];

        var placed = LabelLayout.Place(labels, new Vector2(800, 600));

        Assert.Equal(1, Assert.Single(placed).Id);
    }

    [Fact]
    public void A_label_tries_levels_away_from_the_body_before_being_hidden()
    {
        LabelCandidate[] labels = [
            new(0, new(200, 200), new(50, 16), 4, -Vector2.UnitY, 10),
            new(1, new(210, 200), new(50, 16), 1, -Vector2.UnitY, 10),
        ];

        var placed = LabelLayout.Place(labels, new Vector2(800, 600));

        Assert.Equal(2, placed.Count);
        Assert.Equal(labels[0].Center, placed[0].Bounds.Center);
        Assert.True(placed[1].Bounds.Center.Y < labels[1].Center.Y);
        Assert.False(placed[0].Bounds.Overlaps(placed[1].Bounds));
    }

    [Fact]
    public void A_label_with_its_outward_spot_taken_and_off_screen_takes_a_free_side()
    {
        LabelCandidate[] labels = [
            new(0, new(200, 20), new(50, 16), 4, Vector2.Zero),
            new(1, new(200, 20), new(30, 16), 2, -Vector2.UnitY, 10),
        ];

        var placed = LabelLayout.Place(labels, new Vector2(800, 600));

        Assert.Equal(2, placed.Count);
        Assert.Equal(20, placed[1].Bounds.Center.Y, 3);
        Assert.False(placed[0].Bounds.Overlaps(placed[1].Bounds));
    }

    [Fact]
    public void A_label_does_not_slide_sideways_onto_another_piece_it_hides_instead()
    {
        LabelCandidate[] labels = [
            new(0, new(200, 20), new(120, 16), 4, Vector2.Zero),
            new(1, new(200, 20), new(30, 16), 2, -Vector2.UnitY, 10),
        ];

        var placed = LabelLayout.Place(labels, new Vector2(800, 600));

        Assert.Single(placed);
    }

    [Fact]
    public void A_reference_does_not_climb_far_from_its_piece_it_hides_instead()
    {
        // Tapan su sitio y los dos de encima; antes subía hasta doce rótulos.
        LabelCandidate[] labels = [
            new(0, new(200, 300), new(160, 60), 4, Vector2.Zero),
            new(1, new(200, 300), new(30, 16), 2, -Vector2.UnitY),
        ];

        var placed = LabelLayout.Place(labels, new Vector2(800, 600));

        Assert.Single(placed);
    }

    [Fact]
    public void A_label_that_cannot_fit_on_screen_is_hidden()
    {
        LabelCandidate[] labels = [new(0, new(-10, 10), new(40, 16), 1, Vector2.Zero)];
        Assert.Empty(LabelLayout.Place(labels, new Vector2(800, 600)));
    }
}
