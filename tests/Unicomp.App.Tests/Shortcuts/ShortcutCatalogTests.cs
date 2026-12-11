// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Xml.Linq;
using Unicomp.App.Services.Shortcuts;
using Unicomp.App.Tests.Theme;

namespace Unicomp.App.Tests.Shortcuts;

/// <summary>La tabla única de diseno.md §3.9: sin repetidos ni conflictos, cada Tag de la interfaz registrado y ningún KeyboardAccelerator viejo.</summary>
public sealed class ShortcutCatalogTests
{
    [Fact]
    public void No_duplicate_ids_labels_or_keys()
    {
        IReadOnlyList<ShortcutAction> all = ShortcutCatalog.All;

        Assert.Equal(all.Count, all.Select(a => a.Id).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(all.Count, all.Select(a => a.Group + "/" + a.Label).Distinct(StringComparer.Ordinal).Count());
        Assert.All(all, a => Assert.Contains(a.Group, ShortcutGroups.Order));
        IReadOnlyList<ShortcutConflict> conflicts = ShortcutCatalog.CreateRegistry().FindConflicts();
        Assert.True(conflicts.Count == 0, string.Join("; ", conflicts.Select(c => $"{c.Chord}: {string.Join(", ", c.ActionIds)}")));
    }

    [Theory]
    [InlineData("file.saveAs", "Ctrl+Mayús+S")]
    [InlineData("file.preferences", "Ctrl+,")]
    [InlineData("edit.delete", "Supr")]
    [InlineData("edit.editValue", "Intro")]
    [InlineData("mode.cancel", "Esc")]
    [InlineData("view.cycle", "Ctrl+Tab")]
    [InlineData("view.centerSelection", "Ctrl+Inicio")]
    [InlineData("view.zoomIn", "+")]
    [InlineData("view.zoomOut", "-")]
    [InlineData("view.catalog", "F7")]
    [InlineData("view.bench", "Ctrl+B")]
    [InlineData("view.presentation", "Ctrl+Mayús+P")]
    [InlineData("sim.toggle", "F5")]
    [InlineData("sim.pause", "Mayús+F5")]
    [InlineData("sim.reset", "Ctrl+F5")]
    [InlineData("guide.previous", "Ctrl+←")]
    [InlineData("help.shortcuts", "F1")]
    [InlineData("help.about", "")]
    public void Factory_keys_follow_the_table(string id, string key) => Assert.Equal(key, ShortcutCatalog.CreateRegistry().GetKeyText(id));

    [Fact]
    public void Text_input_only_lets_file_view_sim_and_help_through() =>
        Assert.All(ShortcutCatalog.All, a => Assert.Equal(a.Group is "file" or "view" or "sim" or "debug" or "help", a.WorksInTextInput));

    [Fact]
    public void Every_action_tag_in_the_xaml_is_registered()
    {
        ShortcutRegistry registry = ShortcutCatalog.CreateRegistry();
        var tags = new List<string>();
        foreach (string path in AppFiles("*.xaml"))
        {
            tags.AddRange(XElement.Load(path).Descendants()
                .Where(e => (string?)e.Attribute("Click") == "OnActionClick")
                .Select(e => (string?)e.Attribute("Tag") ?? $"{Path.GetFileName(path)}: elemento {e.Name.LocalName} sin Tag"));
        }

        Assert.True(tags.Count >= 70, $"solo {tags.Count} acciones en los XAML");
        Assert.All(tags, tag => Assert.True(registry.Find(tag) is not null, $"«{tag}» no está en ShortcutCatalog"));
    }

    [Fact]
    public void No_old_keyboard_accelerators_remain()
    {
        var offenders = AppFiles("*.cs").Concat(AppFiles("*.xaml"))
            .Where(path => File.ReadLines(path).Any(line => line.Contains("KeyboardAccelerator", StringComparison.Ordinal) && !line.Contains("KeyboardAcceleratorTextOverride", StringComparison.Ordinal)))
            .ToList();
        Assert.True(offenders.Count == 0, "KeyboardAccelerator en: " + string.Join(", ", offenders));
    }

    private static IEnumerable<string> AppFiles(string pattern) =>
        Directory.EnumerateFiles(NoLooseColorsTest.AppDirectory(), pattern, SearchOption.AllDirectories)
            .Where(p => !p.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                     && !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal));
}
