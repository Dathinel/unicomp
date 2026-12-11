// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Catalog;
using Unicomp.Core.Editor;
using Unicomp.Core.Sync;

namespace Unicomp.Core.Tests;

public class PendingCleanupRegressionTests
{
    [Fact]
    public void Clear_pauses_a_running_simulation()
    {
        var session = new EditorSession(TestCatalog.Create());
        using var live = session.Live;
        session.Views.AddComponent("resistencia_330");
        session.ViewsChanged();
        live.Run();
        Assert.True(live.Running);

        session.Clear();

        Assert.False(live.Running);
    }

    [Fact]
    public void Ten_k_on_the_exported_vertical_resistor_keeps_a_fixed_resistor()
    {
        var catalog = CatalogJson.ReadFile(Path.Combine(StudentTestSupport.Root, "dist", "biblioteca", "catalogo.json"));
        var views = new CircuitViews(catalog);
        string reference = views.AddComponent("Resistencia_330_vertical");
        Assert.True(UnitValue.TryParse("10k", out double value));

        Assert.True(views.SetValue(reference, value));

        var component = views.Circuit.Component(reference);
        Assert.Equal("Resistencia_10k", component.DefinitionId);
        Assert.True(catalog.Get(component.DefinitionId).IsFixedResistor);
        Assert.Equal(10_000, component.Value ?? catalog.Get(component.DefinitionId).Electrical.Value);
    }
}
