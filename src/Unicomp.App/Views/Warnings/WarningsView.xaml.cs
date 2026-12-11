// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Unicomp.App.Shell;
using Unicomp.App.Theme;
using Unicomp.App.Views.Warnings.Logic;
using Unicomp.Core.Warnings;

namespace Unicomp.App.Views.Warnings;

internal sealed partial class WarningsView : UserControl, IEditorView
{
    private EditorServices? _services;
    private readonly HashSet<string> _expanded = new(StringComparer.Ordinal);

    public WarningsView() => InitializeComponent();

    public void Attach(EditorServices services) => _services = services;

    /// <summary>Rehace la lista y devuelve cuántos avisos hay en total (para la pestaña y la barra de estado), con o sin filtro.</summary>
    public int Refresh()
    {
        Rows.Children.Clear();
        if (_services is null)
        {
            return 0;
        }

        var all = _services.Session.AllWarnings;
        var shown = WarningList.Order(all, OnlyErrors.IsChecked == true);
        Empty.Text = all.Count == 0 ? "Sin avisos: el montaje está bien." : "Sin errores: solo hay avisos.";
        Empty.Visibility = shown.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        Severity? group = null;
        foreach (var warning in shown)
        {
            if (group != warning.Severity)
            {
                group = warning.Severity;
                Rows.Children.Add(new TextBlock { Text = WarningList.GroupTitle(warning.Severity), Style = ThemeResources.Style("CaptionTextStyle"), Margin = new Thickness(0, 8, 0, 2) });
            }

            Rows.Children.Add(Row(warning));
        }

        return all.Count;
    }

    /// <summary>Despliega los avisos de esa pieza (el clic en su icono del 3D abre esta pestaña).</summary>
    public void Expand(string reference)
    {
        foreach (var w in _services?.Session.AllWarnings ?? [])
        {
            if (w.ComponentId == reference) _expanded.Add(WarningList.Key(w));
        }

        Refresh();
    }

    private StackPanel Row(CircuitWarning warning)
    {
        var text = WarningTexts.Explain(warning);
        string key = WarningList.Key(warning);
        string severity = warning.Severity switch { Severity.Error => "WarningError", Severity.Warning => "Warning", _ => "Info" };
        var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        header.Children.Add(new FontIcon { Glyph = ThemeResources.Icon(severity + "Glyph"), Foreground = ThemeResources.Brush(severity + "Brush"), FontSize = ThemeResources.Size("IconFontSize"), VerticalAlignment = VerticalAlignment.Top });
        header.Children.Add(new TextBlock { Text = WarningList.RowText(warning, text), Style = ThemeResources.Style("BodyTextStyle"), TextWrapping = TextWrapping.Wrap });
        var button = new Button { Content = header, Style = ThemeResources.Style("CatalogItemStyle") };
        AutomationProperties.SetName(button, $"{WarningList.GroupTitle(warning.Severity)}: {WarningList.RowText(warning, text)}");
        ToolTipService.SetToolTip(button, "Clic: selecciona y centra la pieza y despliega la explicación");
        button.Click += (_, _) =>
        {
            if (!_expanded.Remove(key)) _expanded.Add(key);
            _services?.Shell.Reveal(warning.ComponentId);
            Refresh();
        };

        var row = new StackPanel();
        row.Children.Add(button);
        if (_expanded.Contains(key))
        {
            var detail = new StackPanel { Margin = new Thickness(26, 2, 0, 8), Spacing = 4 };
            detail.Children.Add(Line("Qué pasa: ", text.What));
            detail.Children.Add(Line("Por qué: ", text.Why));
            detail.Children.Add(Line("Cómo arreglarlo: ", text.How));
            if (_services is { } services && WarningFixes.CanFix(services.Session.Views, warning))
            {
                var fix = new Button { Content = "Arreglar", Margin = new Thickness(0, 4, 0, 0) };
                AutomationProperties.SetName(fix, $"Arreglar {WarningList.RowText(warning, text)}");
                fix.Click += (_, _) =>
                {
                    bool done = services.Session.Fix(warning);
                    services.Shell.Refresh(done ? $"Arreglado: {text.Title.ToLowerInvariant()} en {warning.ComponentId} (Ctrl+Z lo deshace)." : services.Session.Notice);
                };
                detail.Children.Add(fix);
            }

            row.Children.Add(detail);
        }

        return row;
    }

    private static TextBlock Line(string label, string text)
    {
        var block = new TextBlock { Style = ThemeResources.Style("BodyTextStyle"), TextWrapping = TextWrapping.Wrap };
        block.Inlines.Add(new Run { Text = label, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        block.Inlines.Add(new Run { Text = text });
        return block;
    }

    private void OnFilterChanged(object sender, RoutedEventArgs e) => Refresh();
}
