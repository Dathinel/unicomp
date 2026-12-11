// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Numerics;
using Unicomp.Core.Animation;
using Unicomp.Core.Meshes;

namespace Unicomp.Core.Tests.Animation;

public class HdriEnvironmentTests(Xunit.Abstractions.ITestOutputHelper output)
{
    [Fact]
    public void FromRadiance_reduces_4096_and_preserves_constant_hdr_energy()
    {
        var pixels = new float[4096 * 2048 * 4];
        for (int i = 0; i < pixels.Length; i += 4) { pixels[i] = 4; pixels[i + 1] = 2; pixels[i + 2] = 1; pixels[i + 3] = 1; }
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var map = HdriEnvironment.FromRadiance(new(4096, 2048, pixels));
        output.WriteLine($"HDRI 4096×2048 a {map.Width}×{map.Height}, SH y mips: {clock.Elapsed.TotalSeconds:F3} s");
        Assert.Equal(512, map.Width); Assert.Equal(256, map.Height);
        Assert.InRange(map.Irradiance[0].X * .282095f, 3.999f, 4.001f);
        Assert.All(map.Levels.SelectMany(p => p), p => Assert.InRange(Vector4.Distance(p, new(4, 2, 1, 1)), 0, .00001f));
    }

    [Fact]
    public void FromRadiance_accepts_one_pixel_and_averages_boxes()
    {
        var tiny = HdriEnvironment.FromRadiance(new(1, 1, [2, 1, 0, 1]));
        Assert.Equal(new Vector4(2, 1, 0, 1), tiny.Sample(Vector3.UnitZ));
        var pixels = Enumerable.Range(0, 8).SelectMany(i => new float[] { i % 4, 0, 0, 1 }).ToArray();
        var map = HdriEnvironment.FromRadiance(new(4, 2, pixels), 2);
        Assert.Equal(.5f, map.Levels[0][0].X); Assert.Equal(2.5f, map.Levels[0][1].X);
        Assert.Throws<ArgumentOutOfRangeException>(() => HdriEnvironment.FromRadiance(new(1, 1, [1, 1, 1, 1]), 1));
        Assert.Throws<ArgumentException>(() => HdriEnvironment.FromRadiance(new(1, 1, [float.NaN, 1, 1, 1])));
    }

    [Fact]
    public void Uniform_has_only_constant_irradiance()
    {
        var map = HdriEnvironment.Uniform(2);
        Assert.InRange(map.Irradiance[0].X * .282095f, 1.99999f, 2.00001f);
        Assert.All(map.Irradiance.Skip(1), p => Assert.Equal(Vector4.Zero, p));
    }
}

public class SceneLightingTests
{
    [Fact]
    public void Studio_is_valid_and_keeps_the_final_sun_direction()
    {
        SceneLighting.Studio.Validate();
        var sun = Assert.Single(SceneLighting.Studio.Lights);
        Assert.Equal(LightKind.Sun, sun.Kind);
        Assert.Equal(new[] { -.5f, -1, -.7f }, sun.Direction);
        Assert.True(SceneLighting.Studio.Shadows);
        Assert.Null(SceneLighting.Studio.Hdri);
        Assert.NotSame(new SceneLighting(), SceneLighting.Studio);
        Assert.Equal(.8f, SceneLighting.Studio.Ambient);
    }
}
