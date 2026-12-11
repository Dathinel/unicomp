// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Numerics;
using Unicomp.Core.Animation;

namespace Unicomp.Core.Tests.Animation;

public class AgxBlenderTests(Xunit.Abstractions.ITestOutputHelper output)
{
    [AgxTheory]
    [InlineData(0,0,0, 0,0,0)]
    [InlineData(.0001,.0001,.0001, 0,0,0)]
    [InlineData(.01,.01,.01, .072499,.072498,.072509)]
    [InlineData(.18,.18,.18, .461320,.461318,.461354)]
    [InlineData(1,1,1, .770958,.770958,.770980)]
    [InlineData(4,4,4, .913671,.913670,.913683)]
    [InlineData(16,16,16, .998549,.998549,.998550)]
    [InlineData(100,100,100, 1.000017,1.000017,1.000017)]
    [InlineData(1,0,0, .857989,.224088,.129189)]
    [InlineData(0,1,0, .432454,.772627,.318423)]
    [InlineData(0,0,1, .079088,.337600,.821487)]
    [InlineData(10,0,0, 1.000017,.743513,.708340)]
    [InlineData(1000,0,0, 1.000017,1.000017,1.000017)]
    [InlineData(.5,.25,.1, .679977,.519420,.367334)]
    public void Agx_matches_Blender_5_1_AgX_view(float r, float g, float b, float red, float green, float blue)
    {
        Vector3 actual = Agx.Transform(new(r, g, b));
        output.WriteLine($"Entrada ({r}, {g}, {b}); AgX {actual}; referencia ({red}, {green}, {blue})");
        Assert.InRange(MathF.Abs(actual.X - red), 0, .001f);
        Assert.InRange(MathF.Abs(actual.Y - green), 0, .001f);
        Assert.InRange(MathF.Abs(actual.Z - blue), 0, .001f);
    }

    [AgxFact]
    public void Exposure_is_applied_in_linear_Rec709()
    {
        Assert.Equal(Agx.Transform(new(.5f, 1, 2)), Agx.Transform(new(.125f, .25f, .5f), 2));
        Assert.Equal(Agx.Transform(Vector3.Zero), Agx.Transform(new(-1, -2, -3)));
    }
}
