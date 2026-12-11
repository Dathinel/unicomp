// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Rodaje.App.Services.Shortcuts;
using Unicomp.App.Services.Shortcuts;
using Windows.System;
using Windows.UI.Core;

namespace Unicomp.App.Shell;

/// <summary>
/// Atajos de toda la ventana: escucha el túnel (<c>PreviewKeyDown</c>) en la raíz, antes que cualquier control, y pasa
/// cada combinación al <see cref="ShortcutRouter"/> con dónde está el foco. Si es un atajo, la marca como manejada
/// también al soltarla, porque un botón con el foco se activa con Espacio al soltar. Mismo patrón que Rodaje, con el
/// lienzo (<see cref="CanvasHost"/>) como foco propio; vive lo que la ventana.
/// </summary>
internal sealed partial class KeyboardShortcutHost
{
    private readonly UIElement _root;
    private readonly ShortcutRouter _router;
    private readonly Func<KeyChord, bool>? _intercept;
    private readonly HashSet<VirtualKey> _consumed = [];
    private bool _menuByKeyboard;

    /// <param name="intercept">Se consulta antes que los atajos (por ejemplo, Esc cierra una página); <c>true</c> la consume.</param>
    public KeyboardShortcutHost(UIElement root, ShortcutRouter router, Func<KeyChord, bool>? intercept = null)
    {
        _root = root;
        _router = router;
        _intercept = intercept;
        _root.PreviewKeyDown += OnPreviewKeyDown;
        _root.PreviewKeyUp += OnPreviewKeyUp;
        _root.GettingFocus += OnGettingFocus;
    }

    /// <summary>Modo caos: una tecla por el mismo camino que <c>PreviewKeyDown</c>, con el foco que haya; <c>true</c> si fue un atajo.</summary>
    public bool Press(KeyChord chord) => _intercept?.Invoke(chord) == true || _router.Dispatch(chord, false, FocusKind(null));

    public static KeyModifiers CurrentModifiers() => ModifierKeys.From(
        IsDown(VirtualKey.LeftControl),
        IsDown(VirtualKey.RightControl),
        IsDown(VirtualKey.Shift),
        IsDown(VirtualKey.LeftMenu),
        IsDown(VirtualKey.RightMenu),
        IsDown(VirtualKey.LeftWindows) || IsDown(VirtualKey.RightWindows));

    private static bool IsDown(VirtualKey key) =>
        InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);

    private void OnPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (KeyChord.IsModifierKey((int)e.Key))
        {
            return;
        }

        var chord = new KeyChord((int)e.Key, CurrentModifiers());
        if (_intercept?.Invoke(chord) == true || _router.Dispatch(chord, e.KeyStatus.WasKeyDown, FocusKind(e.OriginalSource)))
        {
            _consumed.Add(e.Key);
            e.Handled = true;
        }
    }

    private void OnPreviewKeyUp(object sender, KeyRoutedEventArgs e)
    {
        if (_consumed.Remove(e.Key))
        {
            e.Handled = true;
        }
    }

    // Si WinUI lleva el foco a la barra de menús por su cuenta, no llega por el teclado: las letras siguen siendo atajos.
    private void OnGettingFocus(UIElement sender, GettingFocusEventArgs args) =>
        _menuByKeyboard = args.NewFocusedElement is MenuBarItem && args.InputDevice == FocusInputDeviceKind.Keyboard;

    // La tecla nace en el control con el foco: más fiable que preguntar al FocusManager (Rodaje llegó a perder Ctrl+A así).
    private KeyFocus FocusKind(object? source) =>
        (source ?? (_root.XamlRoot is { } root ? FocusManager.GetFocusedElement(root) : null)) switch
        {
            TextBox or PasswordBox or RichEditBox or AutoSuggestBox or NumberBox => KeyFocus.TextInput,
            Views.Code.CodeEditor => KeyFocus.Code,
            // Los lienzos del panel de animación (A1) son como el del montaje: pasan las teclas de una letra, Espacio y las flechas.
            Views.Timeline.TimelineSurface => KeyFocus.Canvas,
            MenuFlyoutItemBase => KeyFocus.KeyboardMenu,
            MenuBarItem => _menuByKeyboard ? KeyFocus.KeyboardMenu : KeyFocus.Other,
            SelectorItem or ListViewBase => KeyFocus.List,
            // Lo demás de la pestaña Código (sus botones y listas) no es lienzo: las letras sueltas no son atajos allí.
            DependencyObject element when IsInsideCode(element) => KeyFocus.Other,
            DependencyObject element when IsInsideCanvas(element) => KeyFocus.Canvas,
            _ => KeyFocus.Other,
        };

    private static bool IsInsideCode(DependencyObject element)
    {
        for (DependencyObject? current = element; current is not null; current = VisualTreeHelper.GetParent(current))
        {
            if (current is Views.Code.CodeView)
            {
                return true;
            }
        }

        return false;
    }

    internal static bool IsInsideCanvas(DependencyObject element)
    {
        for (DependencyObject? current = element; current is not null; current = VisualTreeHelper.GetParent(current))
        {
            if (current is CanvasHost)
            {
                return true;
            }
        }

        return false;
    }
}
