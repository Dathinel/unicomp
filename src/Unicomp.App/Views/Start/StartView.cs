// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Rodaje.App.Services.Crashes;
using Unicomp.App.Theme;
using Unicomp.App.Views.Catalog.Logic;
using Unicomp.App.Views.Start.Logic;
using Windows.Storage.Streams;

namespace Unicomp.App.Views.Start;

/// <summary>
/// Página Inicio (diseno.md §3.8), montada en código como la Ficha: «Empezar» (Nuevo, Abrir…), «Recientes» con la
/// miniatura del <c>.unicomp</c> (atenuados si el archivo ya no está; «Recuperable» si hay autoguardado) y las guías
/// instaladas. La ventana decide qué hace cada clic.
/// </summary>
internal sealed partial class StartView : UserControl
{
    public StartView(IReadOnlyList<RecentEntry> recents, IReadOnlyList<InstalledGuide> guides, bool showAtStart)
    {
        ArgumentNullException.ThrowIfNull(recents);
        ArgumentNullException.ThrowIfNull(guides);
        var start = new StackPanel { Spacing = 8, MinWidth = 180 };
        start.Children.Add(Title("Empezar"));
        var create = new Button { Content = "Nuevo montaje", Style = ThemeResources.Style("AccentButtonStyle"), HorizontalAlignment = HorizontalAlignment.Stretch };
        create.Click += (_, _) => NewRequested?.Invoke();
        var open = new Button { Content = "Abrir…", HorizontalAlignment = HorizontalAlignment.Stretch };
        open.Click += (_, _) => OpenRequested?.Invoke();
        start.Children.Add(create);
        start.Children.Add(open);
        var hide = new CheckBox { Content = "No mostrar al inicio", IsChecked = !showAtStart, Margin = new Thickness(0, 16, 0, 0) };
        hide.Checked += (_, _) => ShowAtStartChanged?.Invoke(false);
        hide.Unchecked += (_, _) => ShowAtStartChanged?.Invoke(true);
        start.Children.Add(hide);

        var recent = new StackPanel { Spacing = 4 };
        recent.Children.Add(Title("Recientes"));
        if (recents.Count == 0)
        {
            recent.Children.Add(new TextBlock { Text = "Los montajes que abras o guardes aparecerán aquí.", Style = ThemeResources.Style("PlaceholderTextStyle"), TextWrapping = TextWrapping.Wrap });
        }

        foreach (RecentEntry entry in recents)
        {
            recent.Children.Add(RecentButton(entry));
        }

        var guideList = new StackPanel { Spacing = 4 };
        guideList.Children.Add(Title("Guías"));
        if (guides.Count == 0)
        {
            guideList.Children.Add(new TextBlock { Text = "No hay guías instaladas.", Style = ThemeResources.Style("PlaceholderTextStyle") });
        }

        foreach (InstalledGuide guide in guides)
        {
            var button = new Button { Content = guide.Title, Style = ThemeResources.Style("CatalogSectionStyle") };
            ToolTipService.SetToolTip(button, $"Montaje nuevo con la guía «{guide.Title}» ({guide.Path})");
            button.Click += (_, _) => GuidePicked?.Invoke(guide.Path);
            guideList.Children.Add(button);
        }

        var columns = new Grid { ColumnSpacing = 32, Padding = new Thickness(24) };
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        columns.ColumnDefinitions.Add(new ColumnDefinition());
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(280) });
        var recentScroll = new ScrollViewer { Content = recent };
        var guideScroll = new ScrollViewer { Content = guideList };
        Grid.SetColumn(recentScroll, 1);
        Grid.SetColumn(guideScroll, 2);
        columns.Children.Add(start);
        columns.Children.Add(recentScroll);
        columns.Children.Add(guideScroll);
        Content = columns;
    }

    public event Action? NewRequested;

    public event Action? OpenRequested;

    public event Action<RecentEntry>? RecentPicked;

    /// <summary>La ruta del JSON de la guía elegida.</summary>
    public event Action<string>? GuidePicked;

    public event Action<bool>? ShowAtStartChanged;

    private Button RecentButton(RecentEntry entry)
    {
        var slot = new Grid { Width = 96, Height = 64, Background = ThemeResources.Brush("ControlBrush") };
        if (entry.Thumbnail is { } png)
        {
            var image = new Image { Width = 96, Height = 64, Stretch = Stretch.Uniform };
            slot.Children.Add(image);
            UiTask.Run(async () =>
            {
                using var stream = new InMemoryRandomAccessStream();
                await stream.WriteAsync(png.AsBuffer());
                stream.Seek(0);
                var bitmap = new BitmapImage();
                await bitmap.SetSourceAsync(stream);
                image.Source = bitmap;
            });
        }

        var texts = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        texts.Children.Add(new TextBlock { Text = entry.Name, Style = ThemeResources.Style("BodyTextStyle") });
        texts.Children.Add(new TextBlock { Text = Path.GetDirectoryName(entry.Path) ?? "", Style = ThemeResources.Style("CaptionTextStyle") });
        if (entry.Exists && Unicomp.Core.Serialization.UnicompFolder.IsProject(entry.Path))
        {
            try
            {
                var tasks = Unicomp.Core.Collab.ProjectTeam.Tasks(Unicomp.Core.Serialization.UnicompFolder.FolderOf(entry.Path));
                foreach (var progress in tasks.ByPart().Concat(tasks.ByPerson()))
                    texts.Children.Add(new TextBlock { Text = progress.ToString(), Style = ThemeResources.Style("CaptionTextStyle") });
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
            {
                texts.Children.Add(new TextBlock { Text = "No se pudo leer el avance: " + e.Message, TextWrapping = TextWrapping.Wrap });
            }
        }
        if (entry.Recoverable is { } when)
        {
            texts.Children.Add(new TextBlock { Text = $"Recuperable · copia de las {when:HH:mm}", Style = ThemeResources.Style("CaptionTextStyle"), Foreground = ThemeResources.Brush("WarningBrush") });
        }

        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        row.Children.Add(slot);
        row.Children.Add(texts);
        var button = new Button { Content = row, Style = ThemeResources.Style("CatalogItemStyle"), Opacity = entry.Exists ? 1 : 0.5 };
        ToolTipService.SetToolTip(button, entry.Exists ? entry.Path : $"Ya no está en {entry.Path}: clic lo quita de la lista.");
        button.Click += (_, _) => RecentPicked?.Invoke(entry);
        return button;
    }

    private static TextBlock Title(string text) => new() { Text = text, Style = ThemeResources.Style("TitleTextStyle"), Margin = new Thickness(0, 0, 0, 4) };
}
