// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Rodaje.App.Services.Shortcuts;
using Rodaje.App.Tests.Support;
using Unicomp.App.Services.Shortcuts;

namespace Unicomp.App.Tests.Shortcuts;

public sealed class ShortcutStoreTests
{
    private static KeyChord K(string text) => KeyChord.Parse(text);

    [Fact]
    public void Save_and_load_keep_only_the_differences()
    {
        using var dir = new TempDirectory();
        string path = dir.File(ShortcutStore.FileName);
        ShortcutRegistry original = ShortcutCatalog.CreateRegistry();
        original.SetKeys("edit.undo", [K("U")]);
        original.SetKeys("edit.delete", []);
        new ShortcutStore(path).Save(original);

        ShortcutRegistry loaded = ShortcutCatalog.CreateRegistry();
        Assert.Null(new ShortcutStore(path).Load(loaded));

        Assert.Equal("edit.undo", loaded.FindAction(K("U")));
        Assert.Empty(loaded.GetKeys("edit.delete"));
        Assert.Equal("file.save", loaded.FindAction(K("Ctrl+S")));
        string json = File.ReadAllText(path);
        Assert.Contains("\"edit.undo\"", json, StringComparison.Ordinal);
        Assert.DoesNotContain("file.save", json, StringComparison.Ordinal);
    }

    [Fact]
    public void Without_file_or_changes_nothing_is_written()
    {
        using var dir = new TempDirectory();
        string path = dir.File(ShortcutStore.FileName);
        var store = new ShortcutStore(path);

        Assert.Null(store.Load(ShortcutCatalog.CreateRegistry()));
        store.Save(ShortcutCatalog.CreateRegistry());

        Assert.False(File.Exists(path));
    }

    [Fact]
    public void A_damaged_file_is_set_aside_and_the_factory_keys_stay()
    {
        using var dir = new TempDirectory();
        string path = dir.File(ShortcutStore.FileName);
        File.WriteAllText(path, "{ esto no es json");
        ShortcutRegistry registry = ShortcutCatalog.CreateRegistry();

        string? warning = new ShortcutStore(path).Load(registry);

        Assert.Contains("dañado", warning, StringComparison.Ordinal);
        Assert.False(File.Exists(path));
        Assert.True(File.Exists(dir.File("atajos.dañado.json")));
        Assert.Empty(registry.Overrides);
    }

    [Fact]
    public void Unknown_actions_and_unreadable_keys_are_ignored()
    {
        using var dir = new TempDirectory();
        string path = dir.File(ShortcutStore.FileName);
        File.WriteAllText(path, """{ "version": 1, "actions": { "nope": ["A"], "edit.redo": ["Ctrl+Hiper", "Ctrl+Shift+Y"] } }""");
        ShortcutRegistry registry = ShortcutCatalog.CreateRegistry();

        Assert.Null(new ShortcutStore(path).Load(registry));

        Assert.Equal([K("Ctrl+Mayús+Y")], registry.GetKeys("edit.redo"));
        Assert.Equal(["edit.redo"], registry.Overrides.Keys);
    }
}
