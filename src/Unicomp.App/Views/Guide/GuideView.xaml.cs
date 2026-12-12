// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Rodaje.App.Services.Crashes;
using Unicomp.App.Shell;
using Unicomp.App.Theme;
using Unicomp.App.Views.Guide.Logic;
using Unicomp.App.Views.Warnings.Logic;
using Unicomp.Core.Editor;
using Unicomp.Core.Guides;
using Unicomp.Core.Warnings;

namespace Unicomp.App.Views.Guide;

internal sealed partial class GuideView : UserControl, IEditorView
{
    private EditorServices? _services;

    public GuideView() => InitializeComponent();

    public void Attach(EditorServices services) => _services = services;

    /// <summary>Lo que el panel enseña como paso actual («Lab completado» al terminar): la autoprueba sigue solo esto.</summary>
    public string CurrentText { get; private set; } = "";

    private readonly GuidePanelRefresh _refresh = new();

    public void Refresh() => _refresh.Refresh(_services?.Session, RefreshContent);

    private void RefreshContent()
    {
        Steps.Children.Clear();
        Current.Children.Clear();
        _reading = null;
        if (GuidePanel.ExpectationIsStale(_measuring, _services?.Session is { Guide: not null } shown ? shown.GuideStep : null))
        {
            _measuring = null;
            _services!.Shell.ExpectMeasurement(null, null, null);
        }

        bool open = _services?.Session is { Guide: not null, GuideProgress: not null };
        EmptyPanel.Visibility = open ? Visibility.Collapsed : Visibility.Visible;
        foreach (FrameworkElement element in new FrameworkElement[] { HeaderPanel, Status, Buttons })
        {
            element.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        }

        if (_services?.Session is not { Guide: { } guide, GuideProgress: { } progress } session)
        {
            CurrentText = "";
            return;
        }

        int step = session.GuideStep;
        var current = guide.Steps[step];
        bool finished = progress.Complete && step == guide.Steps.Count - 1;
        Title.Text = guide.Title;
        Counter.Text = GuidePanel.Counter(guide, step);
        Bar.Value = GuidePanel.Fraction(progress);
        CurrentText = finished ? GuidePanel.Completed : current.Text;
        if (finished) ShowCompleted(); else ShowStep(session, current, progress);
        for (int i = 0; i < guide.Steps.Count; i++)
        {
            if (guide.Steps[i].Stage is { } stage)
            {
                Steps.Children.Add(new TextBlock { Text = stage, Style = ThemeResources.Style("CaptionTextStyle"), Margin = new Thickness(0, i == 0 ? 0 : 6, 0, 0), TextWrapping = TextWrapping.Wrap });
            }

            Steps.Children.Add(Row(i, guide.Steps[i].Text, progress.Done[i], i == step));
        }

        Status.Text = finished ? "" : GuidePanel.StatusText(progress, step);
        PreviousButton.IsEnabled = step > 0;
        NextButton.IsEnabled = step < guide.Steps.Count - 1 && progress.Done[step];
        ShowWhereButton.IsEnabled = !finished && current.Kind is GuideStepKind.Place or GuideStepKind.Connect or GuideStepKind.Measure;
    }

    private TextBlock? _reading;
    private int? _measuring;

    /// <summary>Con la simulación en marcha (el reloj de las lecturas en vivo): el paso «medir» vuelve a leer mientras sus puntas sigan puestas.</summary>
    public void RefreshLive()
    {
        if (_services?.Session is not { Guide: { } guide } session || _reading is null || _measuring != session.GuideStep || session.Mode != EditorMode.Measure)
        {
            return;
        }

        _reading.Text = GuidePanel.ReadingText(guide.Steps[session.GuideStep], session.GuideMeasure()?.Value ?? Stored(session));
    }

    private static double? Stored(EditorSession session) => session.GuideReadings.TryGetValue(session.GuideStep, out double v) ? v : null;

    private void ShowStep(EditorSession session, GuideStep step, GuideProgress progress)
    {
        Current.Children.Add(new TextBlock { Text = step.Text, Style = ThemeResources.Style("SubtitleTextStyle"), TextWrapping = TextWrapping.Wrap });
        if (step.Explanation is { } why)
        {
            Current.Children.Add(new TextBlock { Text = why, Style = ThemeResources.Style("BodyTextStyle"), TextWrapping = TextWrapping.Wrap });
        }

        switch (step.Kind)
        {
            case GuideStepKind.Place:
                var definition = session.Views.Catalog.Get(step.DefinitionId!);
                var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                var image = new Image { Width = 48, Height = 48, Stretch = Stretch.Uniform };
                AutomationProperties.SetName(image, definition.Name);
                UiTask.Run(async () =>
                {
                    if (await _services!.Thumbnails.GetOrRender(definition) is { } source) image.Source = source;
                });
                row.Children.Add(image);
                var place = new Button { Content = GuidePanel.PlaceButton(step), VerticalAlignment = VerticalAlignment.Center };
                string hint = GuidePanel.PlaceHint(step, definition);
                ToolTipService.SetToolTip(place, hint);
                AutomationProperties.SetName(place, $"{GuidePanel.PlaceButton(step)}, {definition.Name}");
                place.Click += (_, _) =>
                {
                    _services!.Shell.Refresh(session.GuidePlace() ? hint : session.Notice ?? hint);
                };
                row.Children.Add(place);
                Current.Children.Add(row);
                break;
            case GuideStepKind.Connect:
                Current.Children.Add(new TextBlock { Text = GuidePanel.ConnectText(step, progress, session.Board), Style = ThemeResources.Style("BodyTextStyle"), TextWrapping = TextWrapping.Wrap });
                var color = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
                if (step.Color is { } name)
                {
                    color.Children.Add(new Border { Width = 14, Height = 14, CornerRadius = new CornerRadius(2), Background = ThemeResources.Brush(ThemeResources.WireKey(name) + "Brush"), BorderBrush = ThemeResources.Brush("StrokeBrush"), BorderThickness = new Thickness(1), VerticalAlignment = VerticalAlignment.Center });
                }

                color.Children.Add(new TextBlock { Text = GuidePanel.ColorText(step), Style = ThemeResources.Style("CaptionTextStyle"), VerticalAlignment = VerticalAlignment.Center });
                Current.Children.Add(color);
                break;
            case GuideStepKind.Measure:
                Current.Children.Add(new TextBlock { Text = GuidePanel.MeasureText(step, progress, session.Board), Style = ThemeResources.Style("BodyTextStyle"), TextWrapping = TextWrapping.Wrap });
                var reading = new TextBlock { Text = GuidePanel.ReadingText(step, Stored(session)), Style = ThemeResources.Style("CaptionTextStyle"), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
                var measure = new Button { Content = "Medir", VerticalAlignment = VerticalAlignment.Center };
                ToolTipService.SetToolTip(measure, "Poner las puntas donde dice el paso y anotar la lectura");
                measure.Click += (_, _) =>
                {
                    _measuring = session.GuideStep;
                    var value = session.GuideMeasure();
                    if (value is not null) _services!.Shell.ExpectMeasurement(GuidePanel.Expected(step), step.Text, step.Function);
                    _services!.Shell.Refresh(value is null ? session.Notice ?? "Falta colocar la pieza de una de las puntas." : $"Lectura: {value.Text}.");
                };
                Current.Children.Add(Buttoned(measure, reading));
                _reading = reading;
                break;
            case GuideStepKind.Set:
                var target = step.Reference is { } r && progress.Mapping.TryGetValue(r, out var placed) ? session.Views.Catalog.Find(session.Views.Circuit.Component(placed).DefinitionId) : null;
                var set = new Button { Content = "Ajustar", VerticalAlignment = VerticalAlignment.Center };
                string setText = GuidePanel.SetText(step, target);
                ToolTipService.SetToolTip(set, setText);
                set.Click += (_, _) => _services!.Shell.Refresh(session.GuideSet() ? setText : session.Notice);
                Current.Children.Add(Buttoned(set, new TextBlock { Text = setText, Style = ThemeResources.Style("BodyTextStyle"), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center }));
                break;
            case GuideStepKind.Info:
                break;
            default:
                var warnings = session.Warnings;
                Current.Children.Add(new TextBlock { Text = GuidePanel.CheckText(warnings.Count, warnings.Count(w => w.Severity == Severity.Error)), Style = ThemeResources.Style("CaptionTextStyle"), TextWrapping = TextWrapping.Wrap });
                foreach (var warning in WarningList.Order(warnings, onlyErrors: false))
                {
                    string severity = warning.Severity switch { Severity.Error => "WarningError", Severity.Warning => "Warning", _ => "Info" };
                    Current.Children.Add(IconRow(severity + "Glyph", severity + "Brush", WarningList.RowText(warning, WarningTexts.Explain(warning)), false, 1));
                }

                break;
        }
    }

    // Botón a la izquierda y su texto a la derecha, envolviendo.
    private static Grid Buttoned(Button button, TextBlock text)
    {
        var row = new Grid { ColumnSpacing = 8 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.Children.Add(button);
        Grid.SetColumn(text, 1);
        row.Children.Add(text);
        return row;
    }

    private void ShowCompleted()
    {
        Current.Children.Add(new TextBlock { Text = GuidePanel.Completed, Style = ThemeResources.Style("SubtitleTextStyle") });
        Current.Children.Add(new TextBlock { Text = "Todos los pasos cumplidos, sin piezas ni cables de más y sin errores. Guarda el montaje y haz el informe.", Style = ThemeResources.Style("BodyTextStyle"), TextWrapping = TextWrapping.Wrap });
        var report = new Button { Content = "Hacer el informe", Style = ThemeResources.Style("AccentButtonStyle"), Tag = "file.report" };
        report.Click += OnActionClick;
        Current.Children.Add(report);
    }

    private static Grid Row(int index, string text, bool done, bool current)
    {
        var (glyph, brush) = done ? ("GuideDoneGlyph", "AccentBrush") : current ? ("ChevronRightIcon", "GuideMarkerBrush") : ("GuidePendingGlyph", "TextMutedBrush");
        var row = IconRow(glyph, brush, $"{index + 1}. {text}", current, done && !current ? 0.6 : 1);
        AutomationProperties.SetName(row, $"{(done ? "Hecho" : current ? "Actual" : "Pendiente")}: paso {index + 1}, {text}");
        return row;
    }

    // Icono a la izquierda y texto que envuelve a la derecha (una fila de la lista o un aviso del paso «comprobar»).
    private static Grid IconRow(string glyph, string brush, string text, bool bold, double opacity)
    {
        var row = new Grid { ColumnSpacing = 8, Opacity = opacity };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.Children.Add(new FontIcon { Glyph = ThemeResources.Icon(glyph), Foreground = ThemeResources.Brush(brush), FontSize = ThemeResources.Size("IconFontSize"), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 0, 0) });
        var block = new TextBlock { Text = text, Style = ThemeResources.Style("BodyTextStyle"), TextWrapping = TextWrapping.Wrap, FontWeight = bold ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal };
        Grid.SetColumn(block, 1);
        row.Children.Add(block);
        return row;
    }

    private void OnActionClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string id })
        {
            _services?.Shell.Invoke(id);
        }
    }
}
