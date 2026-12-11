// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.App.Views.Warnings.Logic;
using Unicomp.Core.Warnings;

namespace Unicomp.App.Tests.Views;

/// <summary>Panel Avisos (diseno.md §3.6): orden por gravedad, filtro «Solo errores» y textos del contador.</summary>
public sealed class WarningListTests
{
    private static readonly CircuitWarning Info = new("COLOR_CABLE", "c2", "rojo a tierra", Severity.Info);
    private static readonly CircuitWarning Loose = new("PIN_A_MEDIAS", "R1", "pata al aire", Severity.Warning);
    private static readonly CircuitWarning Burn = new("LED_SIN_RESISTENCIA", "LED1", "se quema", Severity.Error);
    private static readonly CircuitWarning Short = new("CORTO", "V1", "corto", Severity.Error);

    [Fact]
    public void Errors_come_first_and_the_rule_order_is_kept_inside_each_group()
    {
        var ordered = WarningList.Order([Info, Loose, Burn, Short], onlyErrors: false);
        Assert.Equal([Burn, Short, Loose, Info], ordered);
        Assert.Equal([Burn, Short], WarningList.Order([Info, Loose, Burn, Short], onlyErrors: true));
        Assert.Empty(WarningList.Order([Info, Loose], onlyErrors: true));
    }

    [Fact]
    public void Counter_and_row_texts()
    {
        Assert.Equal("Avisos", WarningList.TabText(0));
        Assert.Equal("Avisos (3)", WarningList.TabText(3));
        Assert.Equal("", WarningList.StatusText(0));
        Assert.Equal("⚠ 2", WarningList.StatusText(2));
        Assert.Equal("Errores", WarningList.GroupTitle(Severity.Error));
        Assert.Equal("Avisos", WarningList.GroupTitle(Severity.Warning));
        Assert.Equal("Información", WarningList.GroupTitle(Severity.Info));
        Assert.Equal("LED1 · LED sin resistencia", WarningList.RowText(Burn, WarningTexts.Explain(Burn)));
        Assert.Equal("LED_SIN_RESISTENCIA|LED1", WarningList.Key(Burn));
    }
}
