// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.App.Tests.Theme;
using Unicomp.App.Views.Catalog.Logic;

namespace Unicomp.App.Tests.Views;

public sealed class GuideIndexTests
{
    [Fact]
    public void Lists_the_shipped_guides_that_place_a_component()
    {
        string guides = Path.Combine(NoLooseColorsTest.RepositoryRoot(), "guias");

        IReadOnlyList<string> led = GuideIndex.TitlesUsing(guides, "LED_5mm_Rojo");

        Assert.True(led.Count >= 2, string.Join("; ", led));
        Assert.Empty(GuideIndex.TitlesUsing(guides, "no-existe"));
        Assert.Empty(GuideIndex.TitlesUsing(Path.Combine(guides, "carpeta-que-no-existe"), "LED_5mm_Rojo"));
    }

    [Fact]
    public void Lists_the_installed_guides_with_title_and_path()
    {
        string guides = Path.Combine(NoLooseColorsTest.RepositoryRoot(), "guias");

        IReadOnlyList<InstalledGuide> installed = GuideIndex.Installed(guides);

        Assert.True(installed.Count >= 4, string.Join("; ", installed.Select(g => g.Title)));
        Assert.All(installed, g => { Assert.NotEmpty(g.Title); Assert.True(File.Exists(g.Path), g.Path); });
        Assert.Contains(installed, g => Path.GetFileName(g.Path) == "led-basico.json");
        Assert.Empty(GuideIndex.Installed(Path.Combine(guides, "carpeta-que-no-existe")));
    }
}
