// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Unicomp.App.Theme;
using Unicomp.App.Views.Catalog.Logic;
using Unicomp.Core.Catalog;

namespace Unicomp.App.Views.Catalog;

/// <summary>
/// Ficha del componente (página modal, diseno.md §3.1), montada solo con lo que trae <see cref="ComponentDefinition"/>:
/// miniatura grande (hueco <see cref="Thumbnail"/> para B2), modelo eléctrico y límites, pines con su papel, huella,
/// tamaño y las guías que lo colocan.
/// </summary>
internal sealed partial class ComponentSheetView : UserControl
{
    public ComponentSheetView(ComponentDefinition definition, IReadOnlyList<string> guides, bool canUpdate = false)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(guides);
        var slot = new Grid { Width = 96, Height = 96, Background = ThemeResources.Brush("ControlBrush") };
        slot.Children.Add(new TextBlock { Text = CatalogSections.Initials(definition), Style = ThemeResources.Style("SubtitleTextStyle"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
        Thumbnail = new Image { Name = "Thumbnail", Width = 96, Height = 96, Stretch = Stretch.Uniform };
        slot.Children.Add(Thumbnail);

        var titles = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        titles.Children.Add(new TextBlock { Text = definition.Name, Style = ThemeResources.Style("SubtitleTextStyle"), IsTextSelectionEnabled = true });
        string section = CatalogSections.All.First(s => s.Key == CatalogSections.KeyOf(definition)).Title;
        titles.Children.Add(new TextBlock { Text = $"{definition.Id} · {section} · referencia {definition.ReferencePrefix}", Style = ThemeResources.Style("LabelTextStyle"), IsTextSelectionEnabled = true });
        titles.Children.Add(Line(string.Join(" · ", new[] { CatalogTexts.Model(definition.Electrical.Model), CatalogTexts.Value(definition), CatalogTexts.Limits(definition.Electrical) }.Where(t => t.Length > 0))));
        var place = new Button { Content = "Colocar", Style = ThemeResources.Style("AccentButtonStyle"), Margin = new Thickness(0, 4, 0, 0) };
        place.Click += (_, _) => PlaceRequested?.Invoke();
        titles.Children.Add(place);
        if (canUpdate)
        {
            var update = new Button { Content = "Actualizar a la definición nueva" };
            update.Click += (_, _) => UpdateRequested?.Invoke();
            titles.Children.Add(update);
        }
        var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16 };
        header.Children.Add(slot);
        header.Children.Add(titles);

        var body = new StackPanel { Spacing = 8, MaxWidth = 720, HorizontalAlignment = HorizontalAlignment.Left };
        body.Children.Add(header);
        if (definition.Source is { } source) body.Children.Add(Line($"{source.Package} {source.Version} · {source.License}"));
        if (!string.IsNullOrWhiteSpace(definition.Description))
        {
            body.Children.Add(Line(definition.Description!));
        }

        body.Children.Add(Title("Pines"));
        var table = new Grid { ColumnSpacing = 16, RowSpacing = 2 };
        table.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        table.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        table.ColumnDefinitions.Add(new ColumnDefinition());
        int row = 0;
        foreach (PinDefinition pin in definition.Pins.Where(p => !p.Internal))
        {
            table.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            string role = CatalogTexts.Role(pin.Role);
            if (pin.MaxVoltage is { } max) role += $" · hasta {CatalogTexts.Amount(max, "V")}";
            if (pin.NominalVoltage is { } nominal) role += $" · da {CatalogTexts.Amount(nominal, "V")}";
            if (pin.Aliases is { Count: > 0 } aliases) role += $" · también {string.Join(", ", aliases)}";
            Cell(table, row, 0, pin.Name, "PanelTitleTextStyle");
            Cell(table, row, 1, CatalogTexts.Kind(pin.Kind), "LabelTextStyle");
            Cell(table, row, 2, role.TrimStart(' ', '·'), "LabelTextStyle");
            row++;
        }

        body.Children.Add(table);
        body.Children.Add(Title("Montaje"));
        body.Children.Add(Line(definition.Footprint is { } f
            ? $"Huella de {f.Pins.Count} pines a paso {CatalogTexts.Amount(f.PitchMeters * 1000, "mm")}: se clava en la protoboard."
            : "Sin huella: se apoya sobre la protoboard o se cablea desde fuera."));
        if (definition.SizeMm is { Count: 3 } s)
        {
            body.Children.Add(Line($"Tamaño {CatalogTexts.Amount(s[0], "")}× {CatalogTexts.Amount(s[1], "")}× {CatalogTexts.Amount(s[2], "mm")}" + (definition.Inferred ? " (medidas inferidas, sin hoja de datos)." : ".")));
        }

        body.Children.Add(Line($"Símbolo en el esquema: {definition.Symbol.Kind}." + (definition.Bonds is { Count: > 0 } b ? $" Pines unidos por dentro: {string.Join(", ", b.Select(g => string.Join("-", g)))}." : "")));
        body.Children.Add(Title("Guías que lo usan"));
        body.Children.Add(Line(guides.Count == 0 ? "Ninguna de las guías instaladas." : string.Join(Environment.NewLine, guides.Select(g => "• " + g))));
        Content = new ScrollViewer { Content = body, Padding = new Thickness(24) };
    }

    /// <summary>Hueco de la miniatura grande (B2 le pone el Source).</summary>
    public Image Thumbnail { get; }

    public event Action? PlaceRequested;
    public event Action? UpdateRequested;

    private static TextBlock Title(string text) => new() { Text = text, Style = ThemeResources.Style("TitleTextStyle"), Margin = new Thickness(0, 8, 0, 0) };

    private static TextBlock Line(string text) => new() { Text = text, Style = ThemeResources.Style("BodyTextStyle"), TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.None, IsTextSelectionEnabled = true };

    private static void Cell(Grid table, int row, int column, string text, string style)
    {
        var cell = new TextBlock { Text = text, Style = ThemeResources.Style(style), TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.None };
        Grid.SetRow(cell, row);
        Grid.SetColumn(cell, column);
        table.Children.Add(cell);
    }
}
