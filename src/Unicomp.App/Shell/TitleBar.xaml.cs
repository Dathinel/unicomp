// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Unicomp.App.Services.Shortcuts;

namespace Unicomp.App.Shell;

/// <summary>Barra de título: menús y botones lanzan acciones por su id (Tag); la ventana las despacha.</summary>
internal sealed partial class TitleBar : UserControl
{
    public TitleBar()
    {
        InitializeComponent();
        SizeChanged += (_, e) =>
        {
            DocumentText.Visibility = e.NewSize.Width < 1300 ? Visibility.Collapsed : Visibility.Visible;
            ReportButton.Visibility = e.NewSize.Width < 1100 ? Visibility.Collapsed : Visibility.Visible;
        };
    }

    /// <summary>Se pulsó un menú o un botón con ese id.</summary>
    public event Action<string>? ActionInvoked;

    /// <summary>El botón Simular, para anclarle un paso del recorrido.</summary>
    public FrameworkElement SimulateAnchor => SimulateButton;

    /// <summary>El botón Informe, para anclarle un paso del recorrido.</summary>
    public FrameworkElement ReportAnchor => ReportButton;

    /// <summary>Nombre del montaje en el centro, con «•» si hay cambios sin guardar.</summary>
    public void SetDocument(string name, bool dirty) => DocumentText.Text = dirty ? name + " •" : name;

    public void SetSimulating(bool running)
    {
        SimulateButton.Content = running ? "■ Parar" : "▶ Simular";
        SimulateItem.Text = running ? "Parar" : "Simular";
    }

    /// <summary>Cada entrada de menú muestra la tecla vigente de su id y los botones la llevan en su pista.</summary>
    public void ShowShortcuts(ShortcutRegistry registry)
    {
        foreach (MenuBarItem menu in Menu.Items)
        {
            Apply(menu.Items);
        }

        ToolTipService.SetToolTip(SimulateButton, registry.Describe("sim.toggle"));
        ToolTipService.SetToolTip(ReportButton, registry.Describe("file.report"));

        void Apply(IList<MenuFlyoutItemBase> items)
        {
            foreach (MenuFlyoutItemBase item in items)
            {
                if (item is MenuFlyoutSubItem sub) Apply(sub.Items);
                else if (item is MenuFlyoutItem { Tag: string id } entry) entry.KeyboardAcceleratorTextOverride = registry.GetKeyText(id);
            }
        }
    }

    /// <summary>Archivo › Recientes: una entrada por archivo (la ruta en la pista); vacío, el submenú queda apagado.</summary>
    public void ShowRecent(IReadOnlyList<string> paths, Action<string> open)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(open);
        RecentMenu.Items.Clear();
        foreach (string path in paths)
        {
            var item = new MenuFlyoutItem { Text = Path.GetFileName(path) };
            ToolTipService.SetToolTip(item, path);
            item.Click += (_, _) => open(path);
            RecentMenu.Items.Add(item);
        }

        RecentMenu.IsEnabled = paths.Count > 0;
    }

    /// <summary>Guía › Guías instaladas: una entrada por guía de la carpeta de guías (el nombre del archivo en la pista); vacío, el submenú queda apagado.</summary>
    public void ShowGuides(IReadOnlyList<Views.Catalog.Logic.InstalledGuide> guides, Action<string> open)
    {
        ArgumentNullException.ThrowIfNull(guides);
        ArgumentNullException.ThrowIfNull(open);
        GuidesMenu.Items.Clear();
        foreach (var guide in guides)
        {
            var item = new MenuFlyoutItem { Text = guide.Title };
            ToolTipService.SetToolTip(item, Path.GetFileName(guide.Path));
            item.Click += (_, _) => open(guide.Path);
            GuidesMenu.Items.Add(item);
        }

        GuidesMenu.IsEnabled = guides.Count > 0;
    }

    public void SetHistory(bool canUndo, bool canRedo)
    {
        UndoItem.IsEnabled = canUndo;
        RedoItem.IsEnabled = canRedo;
    }

    private void OnActionClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string id })
        {
            ActionInvoked?.Invoke(id);
        }
    }
}
