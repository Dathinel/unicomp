// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.App.Views.Canvas.Logic;

namespace Unicomp.App.Tests.Views;

/// <summary>En Esquema el 3D no pinta: las lecturas de la simulación necesitan su temporizador, y solo entonces.</summary>
public sealed class LiveReadoutTests
{
    [Theory]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    public void The_timer_runs_only_while_simulating_with_the_3d_hidden(bool running, bool assemblyPainting, bool expected)
    {
        Assert.Equal(expected, LiveReadout.NeedsTimer(running, assemblyPainting));
    }

    [Fact]
    public void The_readout_refreshes_about_ten_times_a_second()
    {
        Assert.InRange(LiveReadout.Interval.TotalMilliseconds, 50, 150);
    }
}
