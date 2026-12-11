// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.App.Tests.Theme;
using Unicomp.Core.Catalog;
using Unicomp.Core.Editor;
using Unicomp.Core.Guides;

namespace Unicomp.App.Tests.Views;

/// <summary>C2 (diseno.md §5, «Terminado»): las guías de serie se completan de principio a fin haciendo solo lo que el panel ofrece («Colocar», cablear lo que pide el paso, «Siguiente»).</summary>
public sealed class GuideReplayTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(90)]
    [InlineData(270)]
    public void Every_shipped_guide_completes_following_only_the_panel(int boardRotation)
    {
        string root = NoLooseColorsTest.RepositoryRoot();
        var catalog = CatalogJson.ReadFile(Path.Combine(root, "tests", "Unicomp.Core.Tests", "Datos", "catalogo.json"));
        string[] files = Directory.GetFiles(Path.Combine(root, "guias"), "*.json");
        Assert.Equal(5, files.Length);
        foreach (string file in files)
        {
            var session = new EditorSession(catalog);
            // Con la placa girada la guía sigue valiendo: sus huecos y giros se escriben respecto a la placa.
            Assert.True(session.Views.MoveBoard(0, Unicomp.Core.Geometry.Vector3.Zero, boardRotation));
            session.ViewsChanged();
            var guide = GuideJson.ReadFile(file);
            int reached = GuideReplay.Run(session, guide);
            var progress = session.GuideProgress;
            Assert.True(progress is not null && progress.Complete && reached == guide.Steps.Count - 1 && progress.Extra.Count == 0,
                $"{Path.GetFileName(file)}: llegó al paso {reached + 1} de {guide.Steps.Count}, completa {progress?.Complete}, falta {string.Join("; ", progress?.Missing ?? [])}, sobra {string.Join("; ", progress?.Extra ?? [])}.");
        }
    }
}
