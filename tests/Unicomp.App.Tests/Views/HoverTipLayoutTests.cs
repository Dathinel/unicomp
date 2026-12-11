// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.App.Views.Canvas.Logic;
using Unicomp.Core.Geometry;

namespace Unicomp.App.Tests.Views;

public class HoverTipLayoutTests
{
    [Theory]
    [InlineData(100, 80, 112, 92)]
    [InlineData(790, 80, 578, 92)]
    [InlineData(100, 590, 112, 538)]
    [InlineData(790, 590, 578, 538)]
    public void Tip_follows_the_pointer_and_flips_before_crossing_each_edge(float x, float y, float expectedX, float expectedY)
    {
        Assert.Equal(new Point2(expectedX, expectedY), HoverTipLayout.Place(new(x, y), new(200, 40), new(800, 600)));
    }

    [Fact]
    public void A_tip_larger_than_the_canvas_is_anchored_at_its_origin()
    {
        Assert.Equal(new Point2(0, 0), HoverTipLayout.Place(new(10, 10), new(200, 40), new(20, 20)));
    }
}
