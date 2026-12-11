// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Xml.Linq;
using Unicomp.App.Tests.Theme;

namespace Unicomp.App.Tests.Shell;

/// <summary>Los menús lanzan acciones por id (diseno.md §2): cada entrada lleva un Tag único y el mismo manejador; <c>ShortcutCatalogTests</c> exige que cada Tag esté en el registro.</summary>
public sealed class TitleBarMenuTests
{
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";

    [Fact]
    public void Every_menu_item_has_a_unique_id_and_the_single_handler()
    {
        XElement bar = XElement.Load(Path.Combine(NoLooseColorsTest.AppDirectory(), "Shell", "TitleBar.xaml"));
        var items = bar.Descendants().Where(e => e.Name.LocalName == "MenuFlyoutItem").ToList();
        Assert.True(items.Count >= 60, $"solo {items.Count} entradas");
        Assert.All(items, item => Assert.Equal("OnActionClick", (string?)item.Attribute("Click")));
        var ids = items.Select(item => (string?)item.Attribute("Tag")).ToList();
        // anim.*: Ver › Generar animación dispara las mismas acciones del panel (A2), por el mismo Invoke.
        Assert.All(ids, id => Assert.Matches("^(file|edit|view|sim|guide|help|anim)\\.[a-zA-Z0-9]+$", id));
        Assert.Equal(ids.Count, ids.Distinct(StringComparer.Ordinal).Count());
        foreach (string expected in new[] { "file.new", "file.open", "file.save", "edit.undo", "mode.select", "view.assembly", "sim.toggle", "guide.next", "help.about" })
        {
            if (expected.StartsWith("mode.", StringComparison.Ordinal))
            {
                continue; // Los modos viven en la barra de herramientas, no en los menús.
            }

            Assert.Contains(expected, ids);
        }
    }
}
