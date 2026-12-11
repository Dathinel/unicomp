// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Rodaje.Core.Timing;
using Unicomp.Core.Animation;

namespace Unicomp.Core.Tests.Animation;

public class AnimationRenderTests
{
    [Fact]
    public void Offline_evaluation_keeps_the_exact_tick_without_moving_the_transport()
    {
        var session = new Unicomp.Core.Editor.EditorSession(StudentTestSupport.ExportedCatalog());
        using var live = session.Live;
        session.Animation.OfflineTicks = 17;
        Assert.Equal(17, session.Animation.EvaluatedTicks);
        Assert.Equal(0, session.Animation.Transport.Ticks);
        session.Animation.OfflineTicks = null;
        Assert.Equal(0, session.Animation.EvaluatedTicks);
    }

    [Fact]
    public void Render_uses_the_range_start_and_excludes_its_end()
    {
        var model = new AnimationModel { Range = new(17, 17 + Time.TicksPerSecond) };
        var plan = new AnimationRenderPlan(model, 1920, 1080);
        Assert.Equal(30, plan.FrameCount);
        Assert.Equal(17, plan.TicksAt(0));
        Assert.Equal(17 + Time.FromFrames(29, Rational.Fps30).Ticks, plan.TicksAt(29));
        Assert.Throws<ArgumentOutOfRangeException>(() => plan.TicksAt(30));
    }

    [Fact]
    public void Camera_markers_split_shots_at_the_first_frame_that_uses_them()
    {
        var model = new AnimationModel
        {
            Range = new(0, Time.TicksPerSecond),
            Cameras = [new() { Id = "a" }, new() { Id = "b" }],
            Markers = [new(0, "Inicio", "a"), new(1, "Nota"), new(Time.TicksPerSecond / 2, "Detalle", "b")],
        };
        var plan = new AnimationRenderPlan(model, 1920, 1080);
        Assert.Collection(plan.Shots,
            s => { Assert.Equal(0, s.FirstFrame); Assert.Equal(15, s.FrameCount); },
            s => { Assert.Equal(15, s.FirstFrame); Assert.Equal(15, s.FrameCount); });
    }

    [Theory]
    [InlineData(0, 1080)]
    [InlineData(1920, -1)]
    [InlineData(100000, 1080)]
    public void Render_rejects_invalid_dimensions_before_allocating(int width, int height) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new AnimationRenderPlan(new(), width, height));

    [Fact]
    public void Render_rejects_an_empty_range()
    {
        var model = new AnimationModel { Range = new(5, 5) };
        Assert.Throws<ArgumentException>(() => new AnimationRenderPlan(model, 1920, 1080));
    }

    [Fact]
    public void Fractional_rate_has_no_accumulated_rounding_error()
    {
        var model = new AnimationModel { FrameRate = Rational.Ntsc30, Range = new(0, 30 * Time.TicksPerSecond) };
        var plan = new AnimationRenderPlan(model, 1920, 1080);
        Assert.Equal(900, plan.FrameCount);
        Assert.Equal(Time.FromFrames(899, Rational.Ntsc30).Ticks, plan.TicksAt(899));
    }
}
