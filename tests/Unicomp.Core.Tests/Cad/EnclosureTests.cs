// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Cad;

namespace Unicomp.Core.Tests.Cad;

public sealed class EnclosureTests
{
    [Fact]
    public void Caja_cerrada_y_rejilla_caso_de_libro()
    {
        Assert.Equal(10, EnclosurePhysics.ClosedRise(4, 0.08, 5), 8);
        Assert.True(EnclosurePhysics.VentedRise(4, 0.0006, 0.08, 25) > 0);
    }

    [Fact]
    public void Torres_ganchos_y_pasacables_casos_de_libro()
    {
        Assert.Equal(2, EnclosurePhysics.ScrewStress(30 * Math.PI, 3, 5), 8);
        Assert.Equal(0.015, EnclosurePhysics.HookStrain(1, 1, 10), 8);
        Assert.Equal(1 + 1.15 * Math.Sqrt(8), EnclosurePhysics.CableDiameter([2, 2]), 8);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(-1)]
    [InlineData(double.PositiveInfinity)]
    public void Rechaza_potencia_no_fisica(double power) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => EnclosurePhysics.ClosedRise(power, 0.08, 5));
}
