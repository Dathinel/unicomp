// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Numerics;
using Rodaje.Core.Model;
using Rodaje.Core.Timing;
using Unicomp.Core.Animation;
using Unicomp.Core.Serialization;

namespace Unicomp.Core.Tests.Animation;

/// <summary>Ronda A0: tiempo en ticks de Rodaje, facilidades de KeyframeMath, slerp y propiedades constantes.</summary>
public class AnimationModelTests
{
    private static AnimChannel Channel(params AnimKey[] keys) => new() { Property = AnimProperties.Location, Keys = [.. keys] };

    [Fact]
    public void A_frame_at_29_97_falls_on_the_exact_Rodaje_tick()
    {
        var model = new AnimationModel { FrameRate = Rational.Ntsc30 };
        for (long n = 0; n <= 200_000; n += 7)
        {
            long ticks = model.FrameTicks(n);
            Assert.Equal(Time.FromFrames(n, Rational.Ntsc30).Ticks, ticks);
            // 705 600 000 · 1001 / 30 000 = 23 543 520 ticks por cuadro, exactos.
            Assert.Equal(n * 23_543_520, ticks);
            Assert.Equal(n, model.FrameAt(ticks));
            Assert.Equal(n - 1, model.FrameAt(ticks - 1));
        }
    }

    [Theory]
    [InlineData(24000, 1001)]
    [InlineData(25, 1)]
    [InlineData(60000, 1001)]
    [InlineData(120, 1)]
    public void Every_common_rate_has_whole_ticks_per_frame(long num, long den)
    {
        var model = new AnimationModel { FrameRate = new Rational(num, den) };
        Assert.Equal(0, Time.TicksPerSecond * den % num);
        Assert.Equal(1000 * (Time.TicksPerSecond * den / num), model.FrameTicks(1000));
    }

    [Fact]
    public void A_linear_curve_sampled_on_29_97_frames_gives_the_frame_values()
    {
        var rate = Rational.Ntsc30;
        var channel = Channel(new AnimKey(0, 0, KeyInterpolation.Linear), new AnimKey(Time.FromFrames(300, rate).Ticks, 300, KeyInterpolation.Linear));
        var prepared = FCurveEvaluator.Prepare(channel, rate);
        var model = new AnimationModel { FrameRate = rate };
        for (int n = 0; n <= 300; n++) Assert.Equal(n, prepared.Evaluate(model.FrameTicks(n)), 1e-4);
    }

    [Fact]
    public void The_frame_count_of_the_range_starts_on_the_first_whole_frame()
    {
        var model = new AnimationModel { FrameRate = Rational.Fps30, Range = new TimeRange(1, Time.TicksPerSecond) };
        Assert.Equal(1, model.FirstFrame());
        Assert.Equal(29, model.FrameCount());
        model.Range = new TimeRange(0, 10 * Time.TicksPerSecond);
        Assert.Equal(300, model.FrameCount());
    }

    [Theory]
    [InlineData(KeyInterpolation.EaseIn, Interpolation.EaseIn)]
    [InlineData(KeyInterpolation.EaseOut, Interpolation.EaseOut)]
    [InlineData(KeyInterpolation.EaseInOut, Interpolation.EaseInOut)]
    [InlineData(KeyInterpolation.Ease, Interpolation.Bezier)]
    [InlineData(KeyInterpolation.Bounce, Interpolation.Bounce)]
    [InlineData(KeyInterpolation.Elastic, Interpolation.Elastic)]
    public void Rodaje_easings_give_the_same_curve_as_in_Rodaje(KeyInterpolation ours, Interpolation theirs)
    {
        var ease = new BezierEase(0.2, -0.5, 0.6, 1.4);
        long span = 3 * Time.TicksPerSecond;
        var channel = Channel(new AnimKey(0, -2, ours) { Easing = ease }, new AnimKey(span, 5, KeyInterpolation.Linear));
        var rodaje = new Parameter { Keyframes = [new Keyframe(Time.Zero, -2, theirs) { Ease = ease }, new Keyframe(new Time(span), 5)] };
        var prepared = FCurveEvaluator.Prepare(channel, Rational.Fps30);
        for (int i = 0; i <= 90; i++)
        {
            long t = span * i / 90;
            Assert.Equal(rodaje.Evaluate(new Time(t)), prepared.Evaluate(t), 1e-9);
        }
    }

    [Fact]
    public void Visibility_is_always_constant()
    {
        var channel = new AnimChannel { Property = AnimProperties.Visible, Keys = [new AnimKey(0, 1, KeyInterpolation.Linear), new AnimKey(Time.TicksPerSecond, 0)] };
        var animation = new AnimationModel { Actions = { new AnimAction { Id = "a", Target = "u", Channels = { channel } } } };
        var sampler = new AnimationSampler(animation);
        Assert.Equal(1, sampler.Sample(Time.TicksPerSecond * 9 / 10)[0].Value[0]);
        Assert.Equal(0, sampler.Sample(Time.TicksPerSecond)[0].Value[0]);
    }

    private static AnimationModel Rotating(Quaternion from, Quaternion to, KeyInterpolation interp, Extrapolation extrapolation = Extrapolation.Constant)
    {
        var action = new AnimAction { Id = "a", Target = "u" };
        float[] a = [from.W, from.X, from.Y, from.Z], b = [to.W, to.X, to.Y, to.Z];
        for (int i = 0; i < 4; i++)
            action.Channels.Add(new AnimChannel { Property = AnimProperties.Rotation, Index = i, Extrapolation = extrapolation, Keys = [new AnimKey(0, a[i], interp), new AnimKey(Time.TicksPerSecond, b[i], interp)] });
        return new AnimationModel { Actions = { action } };
    }

    private static Quaternion Q(double[] v) => new((float)v[1], (float)v[2], (float)v[3], (float)v[0]);

    [Fact]
    public void Rotation_is_slerped_at_constant_angular_speed()
    {
        var to = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI * 0.9f);
        var sampler = new AnimationSampler(Rotating(Quaternion.Identity, to, KeyInterpolation.Linear));
        for (int i = 0; i <= 10; i++)
        {
            var q = Q(sampler.Sample(Time.TicksPerSecond * i / 10)[0].Value);
            var expected = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI * 0.9f * i / 10);
            Assert.True(Math.Abs(Quaternion.Dot(q, expected)) > 1 - 1e-6, $"{i}: {q} frente a {expected}");
        }
    }

    [Fact]
    public void Slerp_takes_the_short_way_round()
    {
        var to = -Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.5f);
        var q = Q(new AnimationSampler(Rotating(Quaternion.Identity, to, KeyInterpolation.Linear)).Sample(Time.TicksPerSecond / 2)[0].Value);
        Assert.True(Math.Abs(Quaternion.Dot(q, Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.25f))) > 1 - 1e-6);
    }

    [Fact]
    public void A_zero_quaternion_key_turns_into_no_rotation_instead_of_NaN()
    {
        var to = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 1f);
        var sampler = new AnimationSampler(Rotating(new Quaternion(0, 0, 0, 0), to, KeyInterpolation.Linear));
        var q = Q(sampler.Sample(Time.TicksPerSecond / 2)[0].Value);
        Assert.True(Math.Abs(Quaternion.Dot(q, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.5f))) > 1 - 1e-6, q.ToString());
    }

    [Fact]
    public void A_cycled_rotation_repeats()
    {
        var to = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 1f);
        var sampler = new AnimationSampler(Rotating(Quaternion.Identity, to, KeyInterpolation.Linear, Extrapolation.Cycle));
        var inside = Q(sampler.Sample(Time.TicksPerSecond / 4)[0].Value);
        var later = Q(sampler.Sample(Time.TicksPerSecond * 5 / 4)[0].Value);
        var before = Q(sampler.Sample(-Time.TicksPerSecond * 3 / 4)[0].Value);
        Assert.True(Math.Abs(Quaternion.Dot(inside, later)) > 1 - 1e-6);
        Assert.True(Math.Abs(Quaternion.Dot(inside, before)) > 1 - 1e-6);
    }

    [Fact]
    public void Quaternion_channels_with_different_key_times_are_normalised_component_wise()
    {
        var model = Rotating(Quaternion.Identity, Quaternion.CreateFromAxisAngle(Vector3.UnitX, 1f), KeyInterpolation.Linear);
        model.Actions[0].Channels[1].Keys[1] = model.Actions[0].Channels[1].Keys[1] with { Time = Time.TicksPerSecond * 2 };
        var v = new AnimationSampler(model).Sample(Time.TicksPerSecond / 2)[0].Value;
        Assert.Equal(1, Math.Sqrt(v.Sum(x => x * x)), 1e-9);
    }

    [Fact]
    public void An_empty_range_or_a_null_list_is_rejected()
    {
        var a = new Assembly { Animation = new AnimationModel() };
        string json = AssemblyJson.Write(a);
        Assert.NotNull(AssemblyJson.Read(json).Animation);
        Assert.Throws<System.Text.Json.JsonException>(() => AssemblyJson.Read(json.Replace("\"end\": 7056000000", "\"end\": 0", StringComparison.Ordinal)));
        Assert.Throws<System.Text.Json.JsonException>(() => AssemblyJson.Read(json.Replace("\"markers\": []", "\"markers\": null", StringComparison.Ordinal)));
        Assert.Null(AssemblyJson.Read(AssemblyJson.Write(new Assembly())).Animation);
    }
}
