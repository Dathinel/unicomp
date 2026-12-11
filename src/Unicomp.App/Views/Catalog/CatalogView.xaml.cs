// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Rodaje.App.Services.Crashes;
using Unicomp.App.Services.Settings;
using Unicomp.App.Shell;
using Unicomp.App.Theme;
using Unicomp.App.Views.Catalog.Logic;
using Unicomp.Core.Catalog;
using Windows.ApplicationModel.DataTransfer;

namespace Unicomp.App.Views.Catalog;

/// <summary>
/// Catálogo (diseno.md §3.1): búsqueda, secciones plegables (<see cref="CatalogSections"/>) en cuadrícula o lista, estrella
/// de favorito, pista con la descripción y el patillaje, menú contextual, doble clic abre la Ficha y clic o arrastre al
/// lienzo colocan. Vista, plegados, favoritos y recientes viven en <see cref="AppSettings"/>. Las miniaturas no se generan
/// aquí: cada celda pide su miniatura a <see cref="Thumbnails"/> (B2) y muestra las iniciales hasta que llega.
/// </summary>
internal sealed partial class CatalogView : UserControl, IEditorView
{
    private const int GridCellWidth = 84;
    private const int GridCellHeight = 112;
    private const int GridThumbnail = 48;
    private const int ListThumbnail = 24;

    private readonly Dictionary<string, Section> _sections = [];
    private readonly List<Item> _items = [];
    private EditorServices? _services;

    public CatalogView() => InitializeComponent();

    /// <summary>Clic en un componente: la ventana lo coloca en el 3D o lo añade al esquema.</summary>
    public event Action<ComponentDefinition>? Picked;

    /// <summary>Empezó un arrastre: la ventana pone el fantasma y soltarlo sobre el lienzo lo clava.</summary>
    public event Action<ComponentDefinition>? DragStarted;

    public event Action<ComponentDefinition>? SheetRequested;

    public int ItemCount => _items.Count;

    /// <summary>Celdas que ya muestran su miniatura desde que se abrió el catálogo (la autoprueba espera a que lleguen).</summary>
    public int ThumbnailsShown { get; private set; }

    public int SectionCount => _sections.Count;

    private AppSettings Settings => _services!.Settings.Current;

    public void Attach(EditorServices services)
    {
        _services = services;
        Rebuild();
    }

    public void FocusSearch()
    {
        Search.Focus(FocusState.Programmatic);
        Search.SelectAll();
    }

    /// <summary>Añade o quita un favorito (ajustes) y refresca su sección y sus estrellas.</summary>
    public void ToggleFavorite(string id)
    {
        if (!Settings.Favorites.Remove(id))
        {
            Settings.Favorites.Insert(0, id);
        }

        FillSection(CatalogSections.Favorites);
        foreach (Item item in _items.Where(i => i.Definition.Id == id))
        {
            PaintStar(item.Star, id);
        }

        ApplyFilter();
    }

    private bool IsFavorite(string id) => Settings.Favorites.Contains(id);

    private bool IsOpen(string key) => !Settings.Sections.TryGetValue(CatalogSections.SettingKey(key), out bool open) || open;

    private void Rebuild()
    {
        if (_services is null)
        {
            return;
        }

        Sections.Children.Clear();
        _sections.Clear();
        _items.Clear();
        bool grid = Settings.CatalogGrid;
        LayoutButton.Content = ThemeResources.Icon(grid ? "ListIcon" : "GridViewIcon");
        ToolTipService.SetToolTip(LayoutButton, grid ? "Ver como lista" : "Ver como cuadrícula");
        foreach (CatalogSection section in CatalogSections.All)
        {
            var chevron = new FontIcon { FontSize = ThemeResources.Size("IconFontSize") };
            var count = new TextBlock { Style = ThemeResources.Style("CaptionTextStyle") };
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            row.Children.Add(chevron);
            row.Children.Add(new TextBlock { Text = section.Title, Style = ThemeResources.Style("PanelTitleTextStyle") });
            row.Children.Add(count);
            var header = new Button { Style = ThemeResources.Style("CatalogSectionStyle"), Content = row };
            AutomationProperties.SetName(header, section.Title);
            header.Click += (_, _) =>
            {
                Settings.Sections[CatalogSections.SettingKey(section.Key)] = !IsOpen(section.Key);
                ApplyFilter();
            };
            Panel content = grid
                ? new VariableSizedWrapGrid { Orientation = Orientation.Horizontal, ItemWidth = GridCellWidth, ItemHeight = GridCellHeight }
                : new StackPanel();
            var root = new StackPanel();
            root.Children.Add(header);
            root.Children.Add(content);
            Sections.Children.Add(root);
            _sections[section.Key] = new Section(root, chevron, count, content);
            FillSection(section.Key);
        }

        ApplyFilter();
    }

    /// <summary>Crea las celdas de una sección (Favoritos y Recientes en su orden; las categorías por nombre); el filtro decide cuáles se ven.</summary>
    private void FillSection(string key)
    {
        _items.RemoveAll(i => i.Section == key);
        ComponentCatalog catalog = _services!.Session.Views.Catalog;
        IEnumerable<ComponentDefinition> definitions = key switch
        {
            CatalogSections.Favorites => Settings.Favorites.Select(id => catalog.Components.FirstOrDefault(c => c.Id == id)).OfType<ComponentDefinition>(),
            CatalogSections.Recent => Settings.RecentComponents.Select(id => catalog.Components.FirstOrDefault(c => c.Id == id)).OfType<ComponentDefinition>(),
            _ => catalog.Components.Where(c => CatalogSections.KeyOf(c) == key).OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase),
        };
        foreach (ComponentDefinition definition in definitions)
        {
            _items.Add(CreateItem(key, definition));
        }
    }

    private Item CreateItem(string section, ComponentDefinition definition)
    {
        bool grid = Settings.CatalogGrid;
        int size = grid ? GridThumbnail : ListThumbnail;
        var slot = new Grid { Width = size, Height = size, Background = ThemeResources.Brush("ControlBrush") };
        var initials = new TextBlock { Text = CatalogSections.Initials(definition), Style = ThemeResources.Style(grid ? "BodyTextStyle" : "MicroTextStyle"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        slot.Children.Add(initials);
        var image = new Image { Name = "Thumbnail", Width = size, Height = size, Stretch = Stretch.Uniform };
        slot.Children.Add(image);
        UiTask.Run(async () =>
        {
            if (await _services!.Thumbnails.GetOrRender(definition) is { } source)
            {
                image.Source = source;
                initials.Visibility = Visibility.Collapsed;
                ThumbnailsShown++;
            }
        });
        var name = new TextBlock { Text = definition.Name, Style = ThemeResources.Style("BodyTextStyle") };
        var value = new TextBlock { Text = CatalogTexts.Value(definition), Style = ThemeResources.Style("CaptionTextStyle") };
        var star = new Button { Style = ThemeResources.Style("ToolButtonStyle"), Width = 20, Height = 20 };
        star.Click += (_, _) => ToggleFavorite(definition.Id);
        PaintStar(star, definition.Id);

        FrameworkElement body;
        if (grid)
        {
            name.TextWrapping = TextWrapping.Wrap;
            name.MaxLines = 2;
            name.TextAlignment = TextAlignment.Center;
            name.HorizontalAlignment = HorizontalAlignment.Center;
            value.HorizontalAlignment = HorizontalAlignment.Center;
            var stack = new StackPanel { Spacing = 2, HorizontalAlignment = HorizontalAlignment.Center };
            stack.Children.Add(slot);
            stack.Children.Add(name);
            stack.Children.Add(value);
            var overlay = new Grid();
            overlay.Children.Add(stack);
            star.HorizontalAlignment = HorizontalAlignment.Right;
            star.VerticalAlignment = VerticalAlignment.Top;
            overlay.Children.Add(star);
            body = overlay;
        }
        else
        {
            var line = new Grid { ColumnSpacing = 8 };
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            line.ColumnDefinitions.Add(new ColumnDefinition());
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(name, 1);
            Grid.SetColumn(value, 2);
            Grid.SetColumn(star, 3);
            line.Children.Add(slot);
            line.Children.Add(name);
            line.Children.Add(value);
            line.Children.Add(star);
            body = line;
        }

        var item = new Button { Style = ThemeResources.Style("CatalogItemStyle"), Content = body, CanDrag = true };
        AutomationProperties.SetName(item, definition.Name);
        ToolTipService.SetToolTip(item, CatalogTexts.Tooltip(definition));
        item.Click += (_, _) => Pick(definition);
        item.DoubleTapped += (_, e) =>
        {
            e.Handled = true;
            SheetRequested?.Invoke(definition);
        };
        item.RightTapped += (_, e) =>
        {
            e.Handled = true;
            ShowMenu(definition, item, e.GetPosition(item));
        };
        item.DragStarting += (_, e) =>
        {
            e.Data.SetText(definition.Id);
            e.Data.RequestedOperation = DataPackageOperation.Copy;
            DragStarted?.Invoke(definition);
        };
        item.PointerEntered += (_, _) => star.Visibility = Visibility.Visible;
        item.PointerExited += (_, _) => star.Visibility = IsFavorite(definition.Id) ? Visibility.Visible : Visibility.Collapsed;
        return new Item(section, definition, item, star);
    }

    private void PaintStar(Button star, string id)
    {
        bool favorite = IsFavorite(id);
        star.Content = ThemeResources.Icon(favorite ? "FavoriteFilledIcon" : "FavoriteIcon");
        star.Foreground = ThemeResources.Brush(favorite ? "AccentBrush" : "TextMutedBrush");
        star.Visibility = favorite ? Visibility.Visible : Visibility.Collapsed;
        string text = favorite ? "Quitar de favoritos" : "Añadir a favoritos";
        ToolTipService.SetToolTip(star, text);
        AutomationProperties.SetName(star, text);
    }

    private void Pick(ComponentDefinition definition)
    {
        Settings.AddRecentComponent(definition.Id);
        // La celda pulsada puede estar en Recientes: se rehace la sección cuando el clic ya terminó.
        DispatcherQueue.TryEnqueue(Unicomp.App.Shell.UiTimers.Guard(() =>
        {
            FillSection(CatalogSections.Recent);
            ApplyFilter();
        }));
        Picked?.Invoke(definition);
    }

    private void ShowMenu(ComponentDefinition definition, FrameworkElement anchor, Windows.Foundation.Point at)
    {
        var menu = new MenuFlyout();
        var place = new MenuFlyoutItem { Text = "Colocar" };
        place.Click += (_, _) => Pick(definition);
        var favorite = new MenuFlyoutItem { Text = IsFavorite(definition.Id) ? "Quitar de favoritos" : "Favorito" };
        favorite.Click += (_, _) => ToggleFavorite(definition.Id);
        var sheet = new MenuFlyoutItem { Text = "Ficha…" };
        sheet.Click += (_, _) => SheetRequested?.Invoke(definition);
        menu.Items.Add(place);
        menu.Items.Add(favorite);
        menu.Items.Add(sheet);
        menu.ShowAt(anchor, new FlyoutShowOptions { Position = at });
    }

    /// <summary>Deja en cada sección solo las celdas que casan con la búsqueda; buscando, las secciones se abren solas.</summary>
    private void ApplyFilter()
    {
        string query = Search.Text;
        bool searching = !string.IsNullOrWhiteSpace(query);
        int visible = 0;
        foreach ((string key, Section section) in _sections)
        {
            section.Content.Children.Clear();
            foreach (Item item in _items.Where(i => i.Section == key && CatalogSearch.Match(i.Definition, query)))
            {
                section.Content.Children.Add(item.Element);
            }

            int shown = section.Content.Children.Count;
            visible += shown;
            bool open = searching || IsOpen(key);
            section.Root.Visibility = shown == 0 ? Visibility.Collapsed : Visibility.Visible;
            section.Content.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            section.Chevron.Glyph = ThemeResources.Icon(open ? "ChevronDownIcon" : "ChevronRightIcon");
            section.Count.Text = $"· {shown}";
        }

        Empty.Visibility = visible == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs e) => ApplyFilter();

    private void OnLayoutClick(object sender, RoutedEventArgs e)
    {
        if (_services is null)
        {
            return;
        }

        Settings.CatalogGrid = !Settings.CatalogGrid;
        Rebuild();
    }

    private sealed record Section(StackPanel Root, FontIcon Chevron, TextBlock Count, Panel Content);

    private sealed record Item(string Section, ComponentDefinition Definition, Button Element, Button Star);
}
