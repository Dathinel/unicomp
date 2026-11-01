using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Unicomp.App.Shell;
using Unicomp.Core.Editor;

namespace Unicomp.App.Views.Bench;

internal sealed partial class BenchView : UserControl, IEditorView
{
    private EditorServices? _services;

    public BenchView() => InitializeComponent();

    public void Attach(EditorServices services)
    {
        _services = services;
        string tab = services.Settings.Current.BenchTab;
        foreach (var button in Tabs())
        {
            button.IsChecked = (string)button.Tag == tab;
        }

        if (!Tabs().Any(b => b.IsChecked == true))
        {
            Tabs().First().IsChecked = true;
        }
    }

    /// <summary>Lectura del multímetro y resumen de materiales según la sesión.</summary>
    public void Refresh()
    {
        if (_services?.Session is not { } session)
        {
            return;
        }

        ReadingText.Text = session.Mode != EditorMode.Measure ? "—"
            : session.Reading is { } r ? r.Text
            : session.ProbeB is null ? "Falta una punta" : "Sin red";
        BomText.Text = session.Status;
    }

    private IEnumerable<RadioButton> Tabs() => TabStrip.Children.OfType<RadioButton>();

    private void OnTabChecked(object sender, RoutedEventArgs e)
    {
        string tab = (string)((RadioButton)sender).Tag;
        MultimeterPage.Visibility = tab == "multimetro" ? Visibility.Visible : Visibility.Collapsed;
        OscilloscopePage.Visibility = tab == "osciloscopio" ? Visibility.Visible : Visibility.Collapsed;
        BomPage.Visibility = tab == "materiales" ? Visibility.Visible : Visibility.Collapsed;
        if (_services is not null)
        {
            _services.Settings.Current.BenchTab = tab;
        }
    }

    private void OnActionClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string id })
        {
            _services?.Shell.Invoke(id);
        }
    }
}
