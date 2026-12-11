// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Microsoft.UI.Xaml.Controls;
using Unicomp.App.Views.Preferences;

namespace Unicomp.App.Shell;

/// <summary>
/// Archivo › Preferencias (Ctrl+,): el diálogo edita una copia de los ajustes; Guardar la lleva a los vivos y aplica lo
/// visible sin reiniciar, Cancelar deshace la vista previa del tema. Ver › Escala y Ver › Presentación pasan por aquí.
/// </summary>
internal sealed partial class MainWindow
{
    private async Task ShowPreferencesAsync()
    {
        var view = new PreferencesView();
        view.Attach(_settings.Current, Shortcuts, BoardIds());
        var dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot,
            Title = "Preferencias",
            Content = view,
            PrimaryButtonText = "Guardar",
            CloseButtonText = "Cancelar",
            DefaultButton = ContentDialogButton.Primary,
        };
        if (await DialogGate.ShowAsync(dialog) != ContentDialogResult.Primary)
        {
            view.Discard();
            return;
        }

        view.Apply();
        ApplyAppearance();
        ApplyAutosaveInterval();
        ApplyAgentGate();
    }

    private IReadOnlyList<string> BoardIds() => Session is { } s
        ? [.. s.Views.Catalog.Components.Select(c => c.Id).Where(id => id.StartsWith("Protoboard", StringComparison.OrdinalIgnoreCase))]
        : [_settings.Current.DefaultBoard];

    private void SetScale(int percent)
    {
        _settings.Current.UiScale = percent;
        ApplyUiScale();
        Hint($"Escala de la interfaz al {percent} %.");
    }

    /// <summary>Lo que cambia a la vista sin reiniciar tras Preferencias o Ver › Presentación: 3D, esquema, escala, los botones que reflejan ajustes y el paso y la velocidad de la simulación (C3).</summary>
    private void ApplyAppearance()
    {
        Canvas.Assembly.ApplyAppearance();
        Canvas.Schematic.Redraw();
        SyncModeButtons();
        ApplyUiScale();
        ApplySimulationSettings();
    }
}
