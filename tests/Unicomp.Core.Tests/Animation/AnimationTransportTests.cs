// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Rodaje.Core.Timing;
using Unicomp.Core.Animation;

namespace Unicomp.Core.Tests.Animation;

/// <summary>Ronda A1: el reloj de la barra de tiempo.</summary>
public class AnimationTransportTests
{
    private const long S = Time.TicksPerSecond;

    private static AnimationTransport Make(Rational? rate = null, long seconds = 2)
    {
        var t = new AnimationTransport();
        t.Configure(rate ?? Rational.Fps30, new TimeRange(0, seconds * S));
        return t;
    }

    [Fact]
    public void Stepping_goes_one_frame_at_a_time_on_the_exact_Rodaje_tick_and_stops_at_both_ends()
    {
        var t = Make(Rational.Ntsc30);
        t.StepFrames(3);
        Assert.Equal(3, t.Frame);
        Assert.Equal(3 * 23_543_520L, t.Ticks);
        t.StepFrames(-10);
        Assert.Equal(0, t.Frame);
        t.StepFrames(10_000);
        Assert.Equal(t.LastFrame, t.Frame);
        Assert.Equal(59, Make(Rational.Fps30).LastFrame);
    }

    [Fact]
    public void Pausing_on_a_range_that_does_not_start_on_a_frame_keeps_the_playhead_inside()
    {
        // Revisión ucrev4: un rango importado que empieza a mitad de cuadro; pausar no lleva el cabezal antes de su inicio.
        var t = new AnimationTransport();
        t.Configure(Rational.Fps30, new TimeRange(S / 100, 2 * S));
        t.Play(0);
        t.Advance(S / 1000, S / 1000);
        t.Pause();
        Assert.True(t.Ticks >= t.Range.Start, $"el cabezal quedó en {t.Ticks}, antes del inicio {t.Range.Start}");
    }

    [Fact]
    public void Playing_advances_with_wall_time_and_loops_back_to_the_start()
    {
        var t = Make();
        t.Play(0);
        Assert.True(t.Advance(S / 2, S / 2));
        Assert.Equal(S / 2, t.Ticks);
        Assert.Equal(15, t.Frame);
        t.Advance(S + S / 4, S);
        Assert.Equal(S + S / 2 + S / 4, t.Ticks);
        Assert.True(t.Playing);
        // 1,75 + 1 = 2,75 s: vuelve a 0,75 s.
        t.Advance(S, 2 * S);
        Assert.Equal(S / 2 + S / 4, t.Ticks);
        Assert.True(t.Playing);
    }

    [Fact]
    public void Without_loop_playing_stops_on_the_last_frame_and_playing_again_starts_over()
    {
        var t = Make();
        t.Loop = false;
        t.Play(0);
        t.Advance(3 * S, 3 * S);
        Assert.False(t.Playing);
        Assert.Equal(t.LastFrame, t.Frame);
        t.Play(0);
        Assert.Equal(0, t.Ticks);
    }

    [Fact]
    public void Pausing_while_between_frames_lands_on_the_frame_start()
    {
        var t = Make();
        t.Play(0);
        t.Advance(S / 30 + S / 60, S / 30 + S / 60);
        t.Pause();
        Assert.Equal(1, t.Frame);
        Assert.Equal(S / 30, t.Ticks);
    }

    [Fact]
    public void A_display_slower_than_the_animation_reports_how_many_frames_it_showed()
    {
        var t = Make(seconds: 10);
        t.Play(0);
        // Una pantalla a 20 Hz con una animación a 30 fps: 20 de 30.
        long wall = 0;
        for (int i = 0; i < 20; i++)
        {
            wall += S / 20;
            t.Advance(S / 20, wall);
        }
        Assert.Equal("20 de 30 fps", t.Report);
        // A 60 Hz se ve cada cuadro: no hay aviso.
        for (int i = 0; i < 60; i++)
        {
            wall += S / 60;
            t.Advance(S / 60, wall);
        }
        Assert.Null(t.Report);
    }

    [Fact]
    public void Seek_is_clamped_to_the_range_and_a_changed_range_keeps_the_playhead_inside()
    {
        var t = Make();
        t.Seek(-5);
        Assert.Equal(0, t.Ticks);
        t.Seek(99 * S);
        Assert.Equal(t.LastFrame, t.Frame);
        t.Configure(Rational.Fps24, new TimeRange(0, S));
        Assert.True(t.Ticks < S);
    }

    [Fact]
    public void The_first_frame_tick_is_the_first_frame_at_or_after_the_start_of_the_range()
    {
        var t = new AnimationTransport();
        t.Configure(Rational.Fps30, new TimeRange(S / 30 + 1, 2 * S));
        Assert.Equal(2 * (S / 30), t.FirstFrameTicks);
    }
}
