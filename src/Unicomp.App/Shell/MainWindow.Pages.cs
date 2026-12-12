// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Rodaje.App.Services.Crashes;
using Unicomp.App.Services.Shortcuts;
using Unicomp.App.Theme;
using Unicomp.App.Views.Catalog;
using Unicomp.App.Views.Catalog.Logic;
using Unicomp.App.Views.Shortcuts;
using Unicomp.App.Views.Start;
using Unicomp.App.Views.Start.Logic;
using Unicomp.Core.Catalog;

namespace Unicomp.App.Shell;

/// <summary>Páginas que se abren encima del editor en <c>ModalLayer</c> (Inicio, Acerca de, Atajos, Ficha; Informe en la ronda D). Esc cierra; mientras hay una abierta solo pasan los atajos de Archivo.</summary>
internal sealed partial class MainWindow
{
    private IDisposable? _pageRestriction;

    private void OpenPage(string title, UIElement content)
    {
        ModalTitle.Text = title;
        ModalContent.Content = content;
        ModalLayer.Visibility = Visibility.Visible;
        _pageRestriction ??= _router.Restrict(a => a.Group == ShortcutGroups.File);
    }

    private void ClosePage()
    {
        ModalLayer.Visibility = Visibility.Collapsed;
        ModalContent.Content = null;
        _pageRestriction?.Dispose();
        _pageRestriction = null;
    }

    private void OnCloseModal(object sender, RoutedEventArgs e) => ClosePage();

    private void OpenShortcuts() => OpenPage("Atajos de teclado", new ShortcutsView(Shortcuts));

    /// <summary>Inicio (diseno.md §3.8): al arrancar sin archivo y con Archivo › Cerrar. Cada clic cierra la página y sigue por el camino normal.</summary>
    private void OpenStart()
    {
        if (Session is null)
        {
            return;
        }

        var start = new StartView(RecentList.Build(_settings.Current.RecentFiles, _autosave), GuideIndex.Installed(EditorServices.GuidesDirectory), _settings.Current.ShowStartPage);
        start.NewRequested += () => { ClosePage(); Refresh("Montaje nuevo."); };
        start.OpenRequested += () => { ClosePage(); UiTask.Run(OpenAsync()); };
        start.RecentPicked += entry =>
        {
            if (!entry.Exists)
            {
                _settings.Current.RecentFiles.RemoveAll(p => string.Equals(p, entry.Path, StringComparison.OrdinalIgnoreCase));
                ShowRecentFiles();
                OpenStart();
                return;
            }

            ClosePage();
            UiTask.Run(OpenRecentAsync(entry.Path));
        };
        start.GuidePicked += path => { ClosePage(); OpenGuideFile(path); };
        start.ShowAtStartChanged += show => _settings.Current.ShowStartPage = show;
        OpenPage("Inicio", start);
    }

    /// <summary>Ficha del componente (diseno.md §3.1), desde el catálogo o desde la pieza seleccionada; «Colocar» la cierra y arranca el fantasma.</summary>
    private void OpenSheet(ComponentDefinition definition)
        => OpenSheet(definition, null);

    private void OpenSheet(ComponentDefinition definition, string? reference)
    {
        var sheet = new ComponentSheetView(definition, GuideIndex.TitlesUsing(EditorServices.GuidesDirectory, definition.Id),
            reference is not null && Session?.CanUpdateDefinition(reference) == true);
        sheet.UpdateRequested += () =>
        {
            if (reference is not null && Session is { } session)
            {
                session.UpdateDefinition(reference);
                ClosePage(); Refresh(session.Notice);
            }
        };
        sheet.PlaceRequested += () =>
        {
            ClosePage();
            OnCatalogPicked(definition);
        };
        OpenPage("Ficha del componente", sheet);
    }

    private void OpenSelectedSheet()
    {
        if (Session is not { } session)
        {
            return;
        }

        string? reference = Canvas.ShowingSchematic ? session.Schematic.SelectedReference : session.Selected;
        if (reference is null)
        {
            Hint("Selecciona una pieza para ver su ficha (o haz doble clic en el catálogo).");
            return;
        }

        OpenSheet(session.Views.Catalog.Get(session.Views.Circuit.Component(reference).DefinitionId), reference);
    }

    private void OpenAbout()
    {
        string version = typeof(MainWindow).Assembly.GetName().Version?.ToString(3) ?? "?";
        var name = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        name.Children.Add(new TextBlock { Text = "Unicomp", Style = ThemeResources.Style("SubtitleTextStyle") });
        name.Children.Add(new TextBlock { Text = $"Montajes electrónicos en 3D para estudiantes · versión {version}", Style = ThemeResources.Style("LabelTextStyle"), IsTextSelectionEnabled = true });
        var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16 };
        header.Children.Add(new AppLogo { Width = 64, Height = 64 });
        header.Children.Add(name);
        var body = new StackPanel { Spacing = 12, MaxWidth = 520, Margin = new Thickness(24), HorizontalAlignment = HorizontalAlignment.Left };
        body.Children.Add(header);
        body.Children.Add(new Border { Height = 1, Background = ThemeResources.Brush("StrokeBrush") });
        body.Children.Add(new TextBlock { Text = $"GPU: {Canvas.Assembly.AdapterName}", Style = ThemeResources.Style("BodyTextStyle"), IsTextSelectionEnabled = true });
        body.Children.Add(new TextBlock { Text = "Copyright (C) 2026 Dathinel. Software libre bajo la GPL v3 (solo la versión 3), con un permiso adicional de la sección 7 para ciertos componentes de Microsoft (LICENSE-EXCEPTION): se puede usar, estudiar, copiar y mejorar. Las licencias de lo que incluye están en LICENCIAS.md, AVISOS-TERCEROS.txt y la carpeta licenses junto al programa.", Style = ThemeResources.Style("CaptionTextStyle"), TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.None });
        body.Children.Add(new TextBlock { Text = "Usa Open CASCADE Technology 8.0.1 (LGPL-2.1 con la excepción de OCCT; la fuente acompaña cada release), Manifold, Jolt Physics y Wasmtime, entre otros: avisos completos en AVISOS-TERCEROS.txt.", Style = ThemeResources.Style("CaptionTextStyle"), TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.None });
        // Lo exige la sección 7 de la licencia de Rodaje, cuyo código enlaza Unicomp.
        body.Children.Add(new HyperlinkButton { Content = "Basado en el editor de video de código abierto de Dathinel / Rodaje (https://github.com/Dathinel/rodaje)", NavigateUri = new Uri("https://github.com/Dathinel/rodaje"), Padding = new Thickness(0) });
        OpenPage("Acerca de Unicomp", body);
    }
}
