// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.App.Services;
using Unicomp.App.Tests.Theme;
using Unicomp.Core.Catalog;
using Unicomp.Core.Editor;
using Unicomp.Core.Nets;

namespace Unicomp.App.Tests.Views;

public class ConnectionsPanelTests
{
    [Fact]
    public void Panel_refreshes_after_edits_undo_redo_and_new_sessions_but_reuses_rows_on_selection()
    {
        var catalog = CatalogJson.ReadFile(Path.Combine(NoLooseColorsTest.RepositoryRoot(), "tests", "Unicomp.Core.Tests", "Datos", "catalogo.json"));
        var session = new EditorSession(catalog);
        using var live = session.Live;
        var panel = new ConnectionsPanel();
        Assert.True(panel.Refresh(session));
        Assert.Empty(panel.Rows);
        session.Views.Connect3D(Terminal.Of(new Hole("a", 1)), Terminal.Of(new Hole("a", 10)), "azul");
        session.ViewsChanged();
        Assert.True(panel.Refresh(session));
        var row = Assert.Single(panel.Rows);
        session.SelectConnection(row.Target);
        var rows = panel.Rows;
        Assert.False(panel.Refresh(session));
        Assert.Same(rows, panel.Rows);
        session.Views.SetWireColor(row.Reference, "verde");
        session.ViewsChanged();
        Assert.True(panel.Refresh(session));
        Assert.Equal("verde", Assert.Single(panel.Rows).Color);
        session.Undo();
        Assert.True(panel.Refresh(session));
        Assert.Equal("azul", Assert.Single(panel.Rows).Color);
        session.Redo();
        Assert.True(panel.Refresh(session));
        Assert.Equal("verde", Assert.Single(panel.Rows).Color);
        var other = new EditorSession(catalog);
        using var otherLive = other.Live;
        Assert.True(panel.Refresh(other));
        Assert.Empty(panel.Rows);
    }
}
