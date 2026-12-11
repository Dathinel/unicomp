// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Cad;
using Unicomp.Core.Geometry;

namespace Unicomp.Core.Tests.Cad;

public sealed class EnclosureCadTests
{
    [OcctFact]
    public void Caja_de_100_por_60_por_40_es_estanca_y_tiene_tapa()
    {
        var spec = new EnclosureSpec(new Aabb(new(0, 0, -.06f), new(.1f, .04f, 0)), []);
        var plan = new EnclosurePlan("prueba", [], []);
        var part = EnclosureCad.Create(spec, plan);
        var result = new PartRegenerator(Kernel.Occt, new PartCache()).Regenerate(part, new([]));
        Assert.False(result.Blocks);
        Assert.NotNull(result.Body);
        Assert.True(Kernel.Occt.IsValid(result.Body.Shape));
        Assert.InRange(Kernel.Occt.MassProperties(result.Body.Shape).Volume, 52863.9, 52864.1);
        Assert.Equal(2, Kernel.Occt.Count(result.Body.Shape, Unicomp.Core.Cad.Kernel.SubshapeKind.Solid));
    }
}
