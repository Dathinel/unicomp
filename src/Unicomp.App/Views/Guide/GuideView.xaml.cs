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

    public void Refresh()
    {
        Steps.Children.Clear();
        Current.Children.Clear();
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
        Counter.Text = GuidePanel.Counter(step, guide.Steps.Count);
        Bar.Value = GuidePanel.Fraction(progress);
        CurrentText = finished ? GuidePanel.Completed : current.Text;
        if (finished) ShowCompleted(); else ShowStep(session, current, progress);
        for (int i = 0; i < guide.Steps.Count; i++)
        {
            Steps.Children.Add(Row(i, guide.Steps[i].Text, progress.Done[i], i == step));
        }

        Status.Text = finished ? "" : GuidePanel.StatusText(progress, step);
        PreviousButton.IsEnabled = step > 0;
        NextButton.IsEnabled = step < guide.Steps.Count - 1 && progress.Done[step];
        ShowWhereButton.IsEnabled = !finished && current.Kind != GuideStepKind.Check;
    }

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
                var place = new Button { Content = "Colocar", VerticalAlignment = VerticalAlignment.Center };
                string hint = GuidePanel.PlaceHint(step, definition);
                ToolTipService.SetToolTip(place, hint);
                AutomationProperties.SetName(place, $"Colocar {definition.Name}");
                place.Click += (_, _) =>
                {
                    _services!.Shell.Refresh(session.GuidePlace() ? hint : session.Notice ?? hint);
                };
                row.Children.Add(place);
                Current.Children.Add(row);
                break;
            case GuideStepKind.Connect:
                Current.Children.Add(new TextBlock { Text = GuidePanel.ConnectText(step, progress), Style = ThemeResources.Style("BodyTextStyle"), TextWrapping = TextWrapping.Wrap });
                var color = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
                if (step.Color is { } name)
                {
                    color.Children.Add(new Border { Width = 14, Height = 14, CornerRadius = new CornerRadius(2), Background = ThemeResources.Brush(ThemeResources.WireKey(name) + "Brush"), BorderBrush = ThemeResources.Brush("StrokeBrush"), BorderThickness = new Thickness(1), VerticalAlignment = VerticalAlignment.Center });
                }

                color.Children.Add(new TextBlock { Text = GuidePanel.ColorText(step), Style = ThemeResources.Style("CaptionTextStyle"), VerticalAlignment = VerticalAlignment.Center });
                Current.Children.Add(color);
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
