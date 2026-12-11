// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using Unicomp.App.Services.Settings;

namespace Unicomp.App.Tests.Settings;

public sealed class StudentBenchPersistenceTests
{
    [Theory]
    [InlineData("en-US")]
    [InlineData("es-CO")]
    [InlineData("de-DE")]
    public void Closed_measurement_bench_keeps_its_tab_share_and_reopen_preference_after_restart(string culture)
    {
        string path = Path.Combine(AppContext.BaseDirectory, "Banco oculto de Muñoz " + culture + ".json");
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
            var store = new SettingsStore(path);
            store.Current.BenchCollapsed = false;
            store.Current.BenchTab = "osciloscopio";
            store.Current.BenchShare = 0.375;
            store.Current.OpenBenchOnMeasure = false;
            store.Save();
            var open = new SettingsStore(path);
            Assert.Null(open.Load());
            Assert.False(open.Current.BenchCollapsed);
            open.Current.BenchCollapsed = true;
            Assert.True(open.SaveIfChanged());
            var closed = new SettingsStore(path);
            Assert.Null(closed.Load());
            Assert.Equal((true, "osciloscopio", 0.375, false), (closed.Current.BenchCollapsed, closed.Current.BenchTab, closed.Current.BenchShare, closed.Current.OpenBenchOnMeasure));
            Assert.Contains("\"benchShare\": 0.375", File.ReadAllText(path), StringComparison.Ordinal);
            Assert.False(closed.SaveIfChanged());
        }
        finally { CultureInfo.CurrentCulture = previous; File.Delete(path); }
    }
}
