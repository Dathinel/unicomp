// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.App.Views.Canvas.Logic;

namespace Unicomp.App.Tests.Views;

/// <summary>El lienzo del boceto: ida y vuelta px ↔ mm con la y hacia arriba, zoom anclado al ratón, encuadre y rejilla.</summary>
public sealed class SketchViewportTests
{
    [Fact]
    public void Pixels_and_millimetres_round_trip_with_y_up()
    {
        var v = new SketchViewport();
        var (px, py) = v.ToPx(10, 5);
        var (x, y) = v.ToMm(px, py);
        Assert.Equal(10, x, 9);
        Assert.Equal(5, y, 9);
        Assert.True(v.ToPx(0, 10).Y < v.ToPx(0, 0).Y);
    }

    [Fact]
    public void Zoom_keeps_the_point_under_the_mouse()
    {
        var v = new SketchViewport();
        var before = v.ToMm(300, 120);
        v.ZoomAt(300, 120, 2.5);
        var after = v.ToMm(300, 120);
        Assert.Equal(before.X, after.X, 9);
        Assert.Equal(before.Y, after.Y, 9);
    }

    [Fact]
    public void Fit_centres_the_box()
    {
        var v = new SketchViewport();
        v.Fit((0, 0, 100, 50), 800, 600);
        var (cx, cy) = v.ToPx(50, 25);
        Assert.Equal(400, cx, 6);
        Assert.Equal(300, cy, 6);
        Assert.True(v.ToPx(100, 0).X < 800 && v.ToPx(0, 0).X > 0);
    }

    [Theory]
    [InlineData(4, 5)]
    [InlineData(1, 20)]
    [InlineData(40, 0.5)]
    public void Grid_lines_stay_at_least_16_px_apart(double zoom, double expected)
    {
        var v = new SketchViewport();
        v.ZoomAt(0, 0, zoom / v.Zoom);
        Assert.Equal(expected, v.GridStep(), 9);
        Assert.True(v.GridStep() * v.Zoom >= 16);
    }
}
