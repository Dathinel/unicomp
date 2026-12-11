// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Editor;

namespace Unicomp.Core.Tests;

/// <summary>UnitValue (B5): doce casos de ida y vuelta texto → valor → texto, con coma o punto, prefijo al final o en medio y unidad opcional.</summary>
public class UnitValueTests
{
    [Theory]
    [InlineData("4.7k", 4700, "Ω", "4,7 kΩ")]
    [InlineData("4,7 kΩ", 4700, "Ω", "4,7 kΩ")]
    [InlineData("100n", 1e-7, "F", "100 nF")]
    [InlineData("12", 12, "V", "12 V")]
    [InlineData("2M2", 2.2e6, "Ω", "2,2 MΩ")]
    [InlineData("470", 470, "Ω", "470 Ω")]
    [InlineData("1k5", 1500, "Ω", "1,5 kΩ")]
    [InlineData("10u", 1e-5, "F", "10 µF")]
    [InlineData("22pF", 2.2e-11, "F", "22 pF")]
    [InlineData("0.1", 0.1, "Ω", "100 mΩ")]
    [InlineData("3,3V", 3.3, "V", "3,3 V")]
    [InlineData("1M", 1e6, "Ω", "1 MΩ")]
    public void Parses_and_formats_round_trip(string text, double value, string unit, string formatted)
    {
        Assert.True(UnitValue.TryParse(text, out var parsed));
        Assert.Equal(value, parsed, value * 1e-9);
        Assert.Equal(formatted, UnitValue.Format(parsed, unit));
        Assert.True(UnitValue.TryParse(formatted, out var back));
        Assert.Equal(value, back, value * 1e-9);
    }

    [Theory]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("k")]
    [InlineData("-5")]
    [InlineData("0")]
    [InlineData("4.7k5")]
    public void Rejects_what_is_not_a_value(string text)
    {
        Assert.False(UnitValue.TryParse(text, out _));
        Assert.Equal("", UnitValue.Format(0, "Ω"));
        Assert.Equal("4,7k", UnitValue.Format(4700));
    }
}
