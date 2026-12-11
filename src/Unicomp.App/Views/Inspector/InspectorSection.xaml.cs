// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Unicomp.App.Services.Settings;
using Unicomp.App.Theme;

namespace Unicomp.App.Views.Inspector;

/// <summary>Sección plegable; con <see cref="Key"/> y <see cref="Remember"/>, guarda en los ajustes si quedó abierta (misma tabla que las secciones del catálogo).</summary>
[ContentProperty(Name = nameof(Body))]
internal sealed partial class InspectorSection : UserControl
{
    private bool _expanded = true;
    private AppSettings? _settings;

    public InspectorSection()
    {
        InitializeComponent();
        UpdateExpanded();
    }

    public string Key { get; set; } = "";

    public string Title
    {
        get => TitleText.Text;
        set
        {
            TitleText.Text = value;
            AutomationProperties.SetName(Header, value);
            UpdateExpanded();
        }
    }

    public UIElement? Body
    {
        get => BodyHost.Content as UIElement;
        set => BodyHost.Content = value;
    }

    public bool IsExpanded
    {
        get => _expanded;
        set
        {
            if (_expanded == value)
            {
                return;
            }

            _expanded = value;
            UpdateExpanded();
            if (_settings is not null && Key.Length > 0)
            {
                _settings.Sections["inspector." + Key] = value;
            }
        }
    }

    /// <summary>Lee de los ajustes si estaba abierta y desde entonces guarda cada cambio.</summary>
    public void Remember(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _settings = null;
        IsExpanded = !settings.Sections.TryGetValue("inspector." + Key, out bool open) || open;
        _settings = settings;
    }

    private void OnToggleClick(object sender, RoutedEventArgs e) => IsExpanded = !IsExpanded;

    private void UpdateExpanded()
    {
        BodyHost.Visibility = _expanded ? Visibility.Visible : Visibility.Collapsed;
        Chevron.Glyph = ThemeResources.Icon(_expanded ? "ChevronDownIcon" : "ChevronRightIcon");
        ToolTipService.SetToolTip(Header, (_expanded ? "Plegar «" : "Desplegar «") + TitleText.Text + "»");
    }
}
