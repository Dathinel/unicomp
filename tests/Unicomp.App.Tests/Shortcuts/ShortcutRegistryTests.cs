// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Rodaje.App.Services.Shortcuts;
using Unicomp.App.Services.Shortcuts;

namespace Unicomp.App.Tests.Shortcuts;

public sealed class ShortcutRegistryTests
{
    private static KeyChord K(string text) => KeyChord.Parse(text);

    [Fact]
    public void Custom_keys_replace_the_factory_ones_and_reset_returns_them()
    {
        ShortcutRegistry registry = ShortcutCatalog.CreateRegistry();
        int changes = 0;
        registry.Changed += (_, _) => changes++;

        registry.SetKeys("edit.undo", [K("U"), K("U"), K("Ctrl+U")]);

        Assert.Equal([K("U"), K("Ctrl+U")], registry.GetKeys("edit.undo"));
        Assert.Equal("edit.undo", registry.FindAction(K("U")));
        Assert.Null(registry.FindAction(K("Ctrl+Z")));
        Assert.True(registry.IsCustomized("edit.undo"));
        Assert.Equal(["edit.undo"], registry.Overrides.Keys);

        registry.Reset("edit.undo");

        Assert.Equal("edit.undo", registry.FindAction(K("Ctrl+Z")));
        Assert.Empty(registry.Overrides);
        Assert.Equal(2, changes);
    }

    [Fact]
    public void Setting_the_factory_keys_again_clears_the_change()
    {
        ShortcutRegistry registry = ShortcutCatalog.CreateRegistry();
        registry.SetKeys("file.save", []);
        registry.SetKeys("file.save", [K("Ctrl+S")]);

        Assert.False(registry.IsCustomized("file.save"));
    }

    [Fact]
    public void Describe_gives_label_and_key()
    {
        ShortcutRegistry registry = ShortcutCatalog.CreateRegistry();

        Assert.Equal("Guardar (Ctrl+S)", registry.Describe("file.save"));
        Assert.Equal("Simular o parar (F5)", registry.Describe("sim.toggle"));
        Assert.Equal("Salir", registry.Describe("file.exit"));
        Assert.Equal("", registry.Describe("nope"));
    }

    [Fact]
    public void Search_ignores_case_and_accents_and_matches_keys_and_groups()
    {
        ShortcutRegistry registry = ShortcutCatalog.CreateRegistry();

        Assert.Equal(["file.saveAs"], registry.Search("ctrl+mayus+s").Select(a => a.Id));
        Assert.Equal(["file.saveAs"], registry.Search("guardar COMO").Select(a => a.Id));
        Assert.Equal(["view.pinLabels"], registry.Search("PINES").Select(a => a.Id));
        Assert.All(registry.Search("edición"), a => Assert.Equal("edit", a.Group));
        Assert.Equal(registry.Actions.Count, registry.Search("  ").Count());
    }

    [Fact]
    public void Unknown_or_repeated_actions_are_rejected()
    {
        ShortcutRegistry registry = ShortcutCatalog.CreateRegistry();

        Assert.Throws<ArgumentException>(() => registry.SetKeys("nope", [K("A")]));
        Assert.Throws<InvalidOperationException>(() => registry.Register(new ShortcutAction("file.save", "Otra", "file")));
        Assert.Empty(registry.GetKeys("nope"));
    }
}
