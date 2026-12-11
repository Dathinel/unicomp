// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.App.Views.Canvas.Logic;

namespace Unicomp.App.Tests.Views;

public sealed class LabelAtlasCacheTests
{
    [Fact]
    public void A_full_frame_keeps_every_cell_already_used_by_its_labels()
    {
        var cache = new LabelAtlasCache(2);
        cache.BeginFrame();
        Assert.True(cache.TryCell("R1", out int first, out bool rasterize));
        Assert.True(rasterize);
        Assert.True(cache.TryCell("3,30 V", out int second, out _));
        Assert.NotEqual(first, second);
        Assert.False(cache.TryCell("1,2 mA", out _, out _));
        Assert.True(cache.TryCell("3,30 V", out int repeated, out rasterize));
        Assert.Equal(second, repeated);
        Assert.False(rasterize);
    }

    [Fact]
    public void Changing_readings_evict_the_least_recently_used_text_between_frames()
    {
        var cache = new LabelAtlasCache(3);
        cache.BeginFrame();
        cache.TryCell("vieja", out int old, out _);
        cache.TryCell("R1", out int reference, out _);
        cache.TryCell("3,30 V", out _, out _);

        for (int frame = 0; frame < 200; frame++)
        {
            cache.BeginFrame();
            Assert.True(cache.TryCell("R1", out int same, out bool rasterize));
            Assert.Equal(reference, same);
            Assert.False(rasterize);
            Assert.True(cache.TryCell($"{frame} mA", out int reading, out rasterize));
            Assert.True(rasterize);
            if (frame == 0) Assert.Equal(old, reading);
            Assert.NotEqual(reference, reading);
        }
    }
}
