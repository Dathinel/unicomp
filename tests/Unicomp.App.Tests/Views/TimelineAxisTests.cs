// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Rodaje.Core.Timing;
using Unicomp.App.Views.Timeline.Logic;

namespace Unicomp.App.Tests.Views;

/// <summary>Ronda A1: el eje del tiempo y el de valores del panel de animación (zoom, encuadre, marcas de la regla y cuadros).</summary>
public sealed class TimelineAxisTests
{
    private const long S = Time.TicksPerSecond;

    [Fact]
    public void X_and_Ticks_are_inverse_and_the_default_is_100_pixels_per_second()
    {
        var axis = new TimeAxis();
        Assert.Equal(100, axis.X(S), 1e-9);
        Assert.Equal(S / 2, axis.Ticks(50));
        axis.Pan(30);
        Assert.Equal(S, axis.Ticks(axis.X(S)));
        Assert.Equal(70, axis.X(S), 1e-6);
    }

    [Fact]
    public void Zooming_keeps_the_tick_under_the_cursor_where_it_was_and_stays_in_range()
    {
        var axis = new TimeAxis();
        axis.Pan(200);
        long under = axis.Ticks(150);
        axis.ZoomAt(150, 2);
        Assert.True(Math.Abs(under - axis.Ticks(150)) <= 2);
        Assert.Equal(200, axis.X(under + S) - axis.X(under), 1e-6);
        for (int i = 0; i < 100; i++) axis.ZoomAt(10, 10);
        Assert.Equal(TimeAxis.MinTicksPerPixel, axis.TicksPerPixel, 1e-6);
        for (int i = 0; i < 100; i++) axis.ZoomAt(10, 0.1);
        Assert.Equal(TimeAxis.MaxTicksPerPixel, axis.TicksPerPixel, 1);
        axis.ZoomAt(10, double.NaN);
        axis.ZoomAt(10, -1);
        Assert.Equal(TimeAxis.MaxTicksPerPixel, axis.TicksPerPixel, 1);
    }

    [Fact]
    public void Fit_puts_the_whole_range_inside_the_width_with_a_margin()
    {
        var axis = new TimeAxis();
        axis.Fit(0, 10 * S, 1000, margin: 20);
        Assert.Equal(20, axis.X(0), 1e-6);
        Assert.Equal(980, axis.X(10 * S), 1e-6);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(10, 0)]
    [InlineData(15, 0)]
    [InlineData(16, 1)]
    [InlineData(25, 1)]
    public void The_nearest_frame_is_chosen_at_30_fps(long thirtiethsOfAFrame, long expectedFrame)
    {
        long perFrame = S / 30;
        Assert.Equal(expectedFrame * perFrame, TimeAxis.NearestFrameTicks(perFrame * thirtiethsOfAFrame / 30, Rational.Fps30));
    }

    [Fact]
    public void The_ruler_step_goes_1_2_5_by_decades_and_keeps_72_pixels_between_marks()
    {
        var axis = new TimeAxis();
        // 100 px/s: 72 px son 0,72 s → el paso es de 1 s.
        Assert.Equal(1, axis.RulerStepSeconds());
        axis.ZoomAt(0, 10);
        // 1000 px/s: 72 px son 0,072 s → 0,1 s.
        Assert.Equal(0.1, axis.RulerStepSeconds(), 1e-9);
        axis.ZoomAt(0, 0.01);
        // 10 px/s: 7,2 s → 10 s.
        Assert.Equal(10, axis.RulerStepSeconds(), 1e-9);
        var marks = new TimeAxis().RulerMarks(450).ToList();
        Assert.Equal(["0 s", "1 s", "2 s", "3 s", "4 s"], marks.Select(m => m.Label));
        Assert.Equal("0,5 s", TimeAxis.Label(0.5, 0.5));
        Assert.Equal("0,25 s", TimeAxis.Label(0.25, 0.05));
    }

    [Fact]
    public void Ticks_per_frame_is_exact_at_29_97_and_30()
    {
        Assert.Equal(23_543_520, TimeAxis.TicksPerFrame(Rational.Ntsc30), 1e-9);
        Assert.Equal(S / 30.0, TimeAxis.TicksPerFrame(Rational.Fps30), 1e-9);
    }

    [Fact]
    public void The_value_axis_fits_with_a_margin_flips_y_and_zooms_about_the_cursor()
    {
        var axis = new ValueAxis { Height = 200 };
        axis.Fit([0, 10, 5]);
        Assert.Equal(-1, axis.Min, 1e-9);
        Assert.Equal(11, axis.Max, 1e-9);
        Assert.True(axis.Y(10) < axis.Y(0));
        Assert.Equal(7.5, axis.Value(axis.Y(7.5)), 1e-9);
        double anchor = axis.Value(50);
        axis.ZoomAt(50, 2);
        Assert.Equal(anchor, axis.Value(50), 1e-9);
        Assert.Equal(6, axis.Max - axis.Min, 1e-9);
        axis.Fit([3, 3]);
        Assert.True(axis.Max - axis.Min > 2);
        axis.Fit([]);
        Assert.Equal((-1, 1), (axis.Min, axis.Max));
    }

    [Fact]
    public void The_value_grid_step_is_1_2_5_by_decades_and_panning_moves_the_range()
    {
        var axis = new ValueAxis { Height = 280 };
        axis.Fit([0, 100]);
        // Unos 120 de alto por 28 px → 12 por línea como mucho: 20.
        Assert.Equal(20, axis.GridStep(), 1e-9);
        double before = axis.Min;
        axis.Pan(28);
        Assert.True(axis.Min > before);
    }
}
