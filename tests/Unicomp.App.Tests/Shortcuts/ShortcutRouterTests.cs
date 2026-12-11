// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Rodaje.App.Services.Shortcuts;
using Unicomp.App.Services.Shortcuts;

namespace Unicomp.App.Tests.Shortcuts;

/// <summary>Las reglas de foco de diseno.md §2 sobre el catálogo real, y que menú, botón y teclado emiten el mismo Invoked.</summary>
public sealed class ShortcutRouterTests
{
    private static KeyChord K(string text) => KeyChord.Parse(text);

    private static (ShortcutRouter Router, List<string> Invoked) Router()
    {
        var router = new ShortcutRouter(ShortcutCatalog.CreateRegistry());
        var invoked = new List<string>();
        foreach (ShortcutAction action in router.Registry.Actions)
        {
            router.Bind(action.Id, () => { });
        }

        router.Invoked += (_, id) => invoked.Add(id);
        return (router, invoked);
    }

    [Theory]
    [InlineData("R", "edit.rotate", "sketch.rectangle")]
    [InlineData("L", "view.pinLabels", "sketch.line")]
    [InlineData("S", "mode.select", "sketch.new")]
    [InlineData("H", "mode.hand", "sketch.horizontal")]
    [InlineData("Ctrl+Z", "edit.undo", "edit.undo")]
    [InlineData("Supr", "edit.delete", "edit.delete")]
    public void Sketch_keys_only_win_inside_the_sketch(string key, string outside, string inside)
    {
        var (router, invoked) = Router();

        Assert.True(router.Dispatch(K(key), false, KeyFocus.Canvas));
        router.Context = ShortcutGroups.Sketch;
        Assert.True(router.Dispatch(K(key), false, KeyFocus.Canvas));
        router.Context = null;
        Assert.Equal([outside, inside], invoked);
    }

    /// <summary>Tercer repaso con ratón (hallazgo 2): la W con el lienzo enfocado lanza el modo Cable, y solo ella (sin otra acción con la misma tecla).</summary>
    [Fact]
    public void W_on_the_canvas_starts_wire_mode_and_nothing_else_takes_it()
    {
        var (router, invoked) = Router();

        Assert.Equal(["mode.wire"], router.Registry.FindActions(K("W")));
        Assert.True(router.Dispatch(K("W"), false, KeyFocus.Canvas));
        Assert.Equal(["mode.wire"], invoked);
    }

    [Fact]
    public void Sketch_only_keys_do_nothing_outside_the_sketch()
    {
        var (router, invoked) = Router();

        Assert.False(router.Dispatch(K("D"), false, KeyFocus.Canvas));
        Assert.Empty(invoked);
    }

    [Fact]
    public void Keyboard_menu_and_button_emit_the_same_invoked()
    {
        var (router, invoked) = Router();

        Assert.True(router.Dispatch(K("Ctrl+Z"), isRepeat: false, KeyFocus.Canvas));
        Assert.True(router.Invoke("edit.undo"));
        Assert.True(router.Invoke("edit.undo"));

        Assert.Equal(["edit.undo", "edit.undo", "edit.undo"], invoked);
    }

    [Theory]
    [InlineData("F")]
    [InlineData("I")]
    [InlineData("7")]
    [InlineData("R")]
    [InlineData("S")]
    [InlineData("+")]
    [InlineData("Supr")]
    [InlineData("Intro")]
    [InlineData("Espacio")]
    [InlineData("←")]
    [InlineData("Ctrl+Z")]
    [InlineData("Ctrl+A")]
    [InlineData("Ctrl+C")]
    [InlineData("Ctrl+→")]
    public void Typing_in_a_text_box_fires_no_shortcut(string key)
    {
        var (router, invoked) = Router();

        Assert.False(router.Dispatch(K(key), false, KeyFocus.TextInput));
        Assert.Empty(invoked);
    }

    [Theory]
    [InlineData("Esc", "mode.cancel")]
    [InlineData("Ctrl+S", "file.save")]
    [InlineData("Ctrl+Mayús+S", "file.saveAs")]
    [InlineData("F5", "sim.toggle")]
    [InlineData("Mayús+F5", "sim.pause")]
    [InlineData("Ctrl+1", "view.assembly")]
    [InlineData("F1", "help.shortcuts")]
    public void A_text_box_lets_escape_and_chords_of_file_view_sim_and_help_through(string key, string expected)
    {
        var (router, invoked) = Router();

        Assert.True(router.Dispatch(K(key), false, KeyFocus.TextInput));
        Assert.Equal([expected], invoked);
    }

    [Fact]
    public void The_canvas_takes_every_key_of_the_catalog()
    {
        var (router, invoked) = Router();

        foreach (string key in new[] { "Espacio", "Intro", "←", "Mayús+→", "Supr", "S", "Ctrl+S", "7" })
        {
            Assert.True(router.Dispatch(K(key), false, KeyFocus.Canvas), key);
        }

        Assert.Equal(["sim.toggle", "edit.editValue", "edit.nudge", "edit.nudgeBig", "edit.delete", "mode.select", "file.save", "view.top"], invoked);
    }

    [Fact]
    public void A_button_keeps_space_enter_and_the_arrows()
    {
        var (router, invoked) = Router();

        Assert.False(router.Dispatch(K("Espacio"), false, KeyFocus.Other));
        Assert.False(router.Dispatch(K("Intro"), false, KeyFocus.Other));
        Assert.False(router.Dispatch(K("←"), false, KeyFocus.Other));
        Assert.False(router.Dispatch(K("Mayús+←"), false, KeyFocus.Other));
        Assert.True(router.Dispatch(K("S"), false, KeyFocus.Other));
        Assert.True(router.Dispatch(K("Supr"), false, KeyFocus.Other));
        Assert.True(router.Dispatch(K("Ctrl+Inicio"), false, KeyFocus.Other));
        Assert.True(router.Dispatch(K("Ctrl+→"), false, KeyFocus.Other));

        Assert.Equal(["mode.select", "edit.delete", "view.centerSelection", "guide.next"], invoked);
    }

    [Fact]
    public void A_list_keeps_everything_but_delete_and_control_chords()
    {
        var (router, invoked) = Router();

        Assert.False(router.Dispatch(K("R"), false, KeyFocus.List));
        Assert.False(router.Dispatch(K("←"), false, KeyFocus.List));
        Assert.False(router.Dispatch(K("Espacio"), false, KeyFocus.List));
        Assert.True(router.Dispatch(K("Supr"), false, KeyFocus.List));
        Assert.True(router.Dispatch(K("Ctrl+Z"), false, KeyFocus.List));
        Assert.True(router.Dispatch(K("Ctrl+→"), false, KeyFocus.List));

        Assert.Equal(["edit.delete", "edit.undo", "guide.next"], invoked);
    }

    [Fact]
    public void A_menu_opened_with_the_keyboard_keeps_plain_keys()
    {
        var (router, invoked) = Router();

        Assert.False(router.Dispatch(K("S"), false, KeyFocus.KeyboardMenu));
        Assert.True(router.Dispatch(K("Ctrl+S"), false, KeyFocus.KeyboardMenu));

        Assert.Equal(["file.save"], invoked);
    }

    [Fact]
    public void An_open_page_restricts_the_keyboard_to_file_but_not_the_menus()
    {
        var (router, invoked) = Router();

        using (router.Restrict(a => a.Group == ShortcutGroups.File))
        {
            Assert.False(router.Dispatch(K("Ctrl+Z"), false, KeyFocus.Canvas));
            Assert.False(router.Dispatch(K("F1"), false, KeyFocus.Canvas));
            Assert.True(router.Dispatch(K("Ctrl+S"), false, KeyFocus.Canvas));
            Assert.True(router.Invoke("edit.undo"));
        }

        Assert.True(router.Dispatch(K("Ctrl+Z"), false, KeyFocus.Canvas));
        Assert.Equal(["file.save", "edit.undo", "edit.undo"], invoked);
    }

    [Fact]
    public void Held_keys_repeat_only_the_actions_that_repeat()
    {
        var (router, invoked) = Router();

        Assert.True(router.Dispatch(K("Ctrl+Z"), isRepeat: true, KeyFocus.Canvas));
        Assert.True(router.Dispatch(K("←"), isRepeat: true, KeyFocus.Canvas));
        Assert.True(router.Dispatch(K("+"), isRepeat: true, KeyFocus.Canvas));

        Assert.Equal(["edit.nudge", "view.zoomIn"], invoked);
    }

    [Fact]
    public void The_chord_that_fires_the_action_is_visible_only_while_it_runs()
    {
        var router = new ShortcutRouter(ShortcutCatalog.CreateRegistry());
        var seen = new List<KeyChord?>();
        router.Bind("edit.nudge", () => seen.Add(router.LastChord));

        Assert.True(router.Dispatch(K("→"), isRepeat: false, KeyFocus.Canvas));
        Assert.True(router.Invoke("edit.nudge"));

        Assert.Equal([K("→"), null], seen);
        Assert.Null(router.LastChord);
    }

    [Fact]
    public void Without_an_executor_the_key_goes_on_its_way()
    {
        var router = new ShortcutRouter(ShortcutCatalog.CreateRegistry());
        router.Bind("edit.undo", () => { }, () => false);

        Assert.False(router.Dispatch(K("Ctrl+Z"), false, KeyFocus.Canvas));
        Assert.False(router.Dispatch(K("Ctrl+S"), false, KeyFocus.Canvas));
        Assert.False(router.Dispatch(K("Ctrl+Alt+Q"), false, KeyFocus.Canvas));
        Assert.False(router.Invoke("edit.undo"));
        Assert.False(router.CanInvoke("edit.undo"));
    }

    [Fact]
    public void Rebinding_moves_the_key()
    {
        var (router, invoked) = Router();
        router.Registry.SetKeys("edit.undo", [K("U")]);

        Assert.False(router.Dispatch(K("Ctrl+Z"), false, KeyFocus.Canvas));
        Assert.True(router.Dispatch(K("U"), false, KeyFocus.Canvas));

        Assert.Equal(["edit.undo"], invoked);
    }
}
