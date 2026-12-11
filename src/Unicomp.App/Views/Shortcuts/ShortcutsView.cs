// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Unicomp.App.Services.Shortcuts;
using Unicomp.App.Theme;

namespace Unicomp.App.Views.Shortcuts;

/// <summary>Página Ayuda › Atajos (F1): búsqueda y la lista por grupo con la tecla vigente de cada acción. Cambiarlas es de Preferencias › Teclado (B7).</summary>
internal sealed partial class ShortcutsView : UserControl
{
    private readonly ShortcutRegistry _registry;
    private readonly StackPanel _list = new() { Spacing = 16 };

    public ShortcutsView(ShortcutRegistry registry)
    {
        _registry = registry;
        var search = new TextBox { PlaceholderText = "Buscar una acción o una tecla…", Margin = new Thickness(24, 16, 24, 8) };
        search.TextChanged += (_, _) => Fill(search.Text);
        var scroll = new ScrollViewer { Content = _list, Padding = new Thickness(24, 0, 24, 24) };
        Grid.SetRow(scroll, 1);
        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition());
        root.Children.Add(search);
        root.Children.Add(scroll);
        Content = root;
        Fill("");
        Loaded += (_, _) => search.Focus(FocusState.Programmatic);
    }

    private void Fill(string query)
    {
        _list.Children.Clear();
        foreach (string group in ShortcutGroups.Order)
        {
            var actions = _registry.Search(query).Where(a => a.Group == group).ToList();
            if (actions.Count == 0)
            {
                continue;
            }

            var panel = new StackPanel { Spacing = 2 };
            panel.Children.Add(new TextBlock { Text = ShortcutGroups.Display(group), Style = ThemeResources.Style("TitleTextStyle"), Margin = new Thickness(0, 0, 0, 4) });
            foreach (ShortcutAction action in actions)
            {
                var row = new Grid { ColumnSpacing = 16 };
                row.ColumnDefinitions.Add(new ColumnDefinition());
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var keys = new TextBlock { Text = string.Join(", ", _registry.GetKeys(action.Id)) is { Length: > 0 } text ? text : "—", Style = ThemeResources.Style("BodyTextStyle"), Foreground = ThemeResources.Brush("TextMutedBrush") };
                Grid.SetColumn(keys, 1);
                row.Children.Add(new TextBlock { Text = action.Label, Style = ThemeResources.Style("BodyTextStyle") });
                row.Children.Add(keys);
                panel.Children.Add(row);
            }

            _list.Children.Add(panel);
        }

        if (_list.Children.Count == 0)
        {
            _list.Children.Add(new TextBlock { Text = "Ninguna acción coincide.", Style = ThemeResources.Style("CaptionTextStyle") });
        }
    }
}
