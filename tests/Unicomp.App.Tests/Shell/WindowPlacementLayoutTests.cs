// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.App.Services;

namespace Unicomp.App.Tests.Shell;

public class WindowPlacementLayoutTests
{
    private static readonly MonitorWorkArea Primary = new(new(0, 0, 1920, 1040), 1, true);

    [Fact]
    public void Saved_window_stays_on_second_monitor()
    {
        MonitorWorkArea[] monitors = [Primary, new(new(1920, 0, 2560, 1400), 1, false)];
        var saved = new WindowRectangle(2200, 100, 1200, 800);

        Assert.Equal(saved, WindowPlacementLayout.Restore(saved, true, monitors));
    }

    [Fact]
    public void Missing_monitor_centers_window_on_primary()
    {
        MonitorWorkArea[] monitors = [new(new(-1600, 0, 1600, 900), 1, false), Primary];

        WindowRectangle restored = WindowPlacementLayout.Restore(new(2200, 100, 1200, 800), true, monitors);

        Assert.Equal(new WindowRectangle(360, 120, 1200, 800), restored);
    }

    [Fact]
    public void Second_monitor_uses_its_own_scale_for_position_and_size()
    {
        MonitorWorkArea[] monitors = [Primary, new(new(1920, 0, 2560, 1400), 1.5, false)];

        WindowRectangle restored = WindowPlacementLayout.Restore(new(1500, 100, 800, 600), true, monitors);

        Assert.Equal(new WindowRectangle(2250, 150, 1200, 900), restored);
    }

    [Fact]
    public void Largest_intersection_selects_monitor_and_clamps_inside_work_area()
    {
        MonitorWorkArea[] monitors = [Primary, new(new(1920, 0, 2560, 1400), 1, false)];

        WindowRectangle restored = WindowPlacementLayout.Restore(new(1800, 1000, 1200, 800), true, monitors);

        Assert.Equal(new WindowRectangle(1920, 600, 1200, 800), restored);
    }

    [Fact]
    public void Unsaved_oversized_window_fits_primary_work_area()
    {
        MonitorWorkArea[] monitors = [Primary, new(new(1920, 0, 2560, 1400), 1.5, false)];

        Assert.Equal(Primary.Bounds, WindowPlacementLayout.Restore(new(0, 0, 4000, 3000), false, monitors));
    }

    [Theory]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    public void A_background_run_never_maximizes_the_window(bool savedMaximized, bool background, bool maximizes)
    {
        // --capturar lee los ajustes de la persona: si cerró maximizada, Maximize enseñaría y activaría la ventana.
        Assert.Equal(maximizes, WindowPlacementLayout.Maximizes(savedMaximized, background));
    }
}
