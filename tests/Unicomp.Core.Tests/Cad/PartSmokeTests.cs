// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Cad;
using Unicomp.Core.Cad.Kernel;

namespace Unicomp.Core.Tests.Cad;

public sealed class PartSmokeTests
{
    [OcctFact]
    public void BoxFilletAndHole()
    {
        var b = new PartBuilder();
        string s1 = b.Sketch(d => d.Rect(0, 0, 40, 30));
        string e1 = b.Extrude(s1, 10);
        var r = b.Ok();
        Assert.Equal(12000, PartBuilder.Volume(r), 3);
        Assert.Equal(6, r.Body!.Names.Length);
        Assert.Equal(4, PartBuilder.FacesOf(r, "side").Length);
        Assert.Single(PartBuilder.FacesOf(r, "cap-start"));
        Assert.Single(PartBuilder.FacesOf(r, "cap-end"));

        int top = PartBuilder.FacesOf(r, "cap-end")[0];
        int side = PartBuilder.FacesOf(r, "side", "S1.L1")[0];
        string f = b.Add(FeatureKinds.Fillet, ("radius", "2"));
        b.Refs(f, "edges", b.EdgeRef(r, PartBuilder.EdgeBetween(r, top, side)));
        r = b.Ok();
        Assert.Equal(12000 - (4 - Math.PI) * 40, PartBuilder.Volume(r), 2);
        Assert.Single(PartBuilder.FacesOf(r, "fillet"));
    }
}
