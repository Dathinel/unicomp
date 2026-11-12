using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Unicomp.App.Shell;
using Unicomp.App.Theme;
using Unicomp.App.Views.Bench.Logic;
using Unicomp.Core.Bom;
using Unicomp.Core.Editor;
using Unicomp.Core.Serialization;
using Unicomp.Core.Sync;

namespace Unicomp.App.Views.Bench;

internal sealed partial class BenchView : UserControl, IEditorView
{
    private EditorServices? _services;
    private MeterMode _mode;
    private CircuitViews? _bomViews;
    private (int Electrical, int Visual)? _bomVersion;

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

        OscilloscopePage.Attach(services);
    }

    /// <summary>Captura PNG del osciloscopio para el informe; vacío si no hay traza.</summary>
    public Task<IReadOnlyList<byte[]>> ScopeCapturesAsync() => OscilloscopePage.CapturePngAsync();

    /// <summary>Lectura del multímetro, puntas y tabla de materiales según la sesión; la ventana la llama en cada cuadro.</summary>
    public void Refresh()
    {
        if (_services?.Session is not { } session)
        {
            return;
        }

        bool measuring = session.Mode == EditorMode.Measure;
        var reading = measuring ? session.Reading : null;
        ReadingText.Text = !measuring ? "—" : reading is null && session.ProbeB is not null ? "Sin red" : MultimeterReadout.Text(reading, _mode, session.Live.Running);
        ProbeAText.Text = MultimeterReadout.Probe("+", measuring ? session.ProbeA : null);
        ProbeBText.Text = MultimeterReadout.Probe("−", measuring ? session.ProbeB : null);
        NoteButton.IsEnabled = reading is not null;
        NotedText.Text = MultimeterReadout.Count(session.Views.Assembly.Measurements.Count);
        if (BomPage.Visibility == Visibility.Visible)
        {
            RefreshBom(session);
        }
    }

    /// <summary>Abre una pestaña por su id («multimetro», «osciloscopio», «materiales»).</summary>
    public void ShowTab(string tab)
    {
        foreach (var button in Tabs())
        {
            if ((string)button.Tag == tab) button.IsChecked = true;
        }
    }

    /// <summary>«Anotar medida»: guarda la magnitud del selector entre las dos puntas con la etiqueta (<paramref name="note"/> o la del cuadro) y la hora. Devuelve la pista para la barra de estado.</summary>
    public string NoteMeasurement(string? note = null)
    {
        if (_services?.Session is not { Mode: EditorMode.Measure, ProbeA: { } a, ProbeB: { } b, Reading: { } reading } session)
        {
            return "Pon las dos puntas (M y clic en un hueco o pin) antes de anotar.";
        }

        var selected = MultimeterReadout.Select(reading, _mode);
        note = (note ?? NoteBox.Text).Trim();
        session.Views.AddMeasurement(new NotedMeasurement(a, b, selected, note, DateTime.Now));
        NoteBox.Text = "";
        return MultimeterReadout.Noted(selected, note, session.Views.Assembly.Measurements.Count);
    }

    /// <summary>La tabla solo se rehace cuando el montaje cambió (Refresh llega con cada cuadro pintado); la identidad de Views distingue dos documentos seguidos con las versiones a cero.</summary>
    private void RefreshBom(EditorSession session)
    {
        var version = (session.Views.ElectricalVersion, session.Views.VisualVersion);
        if (ReferenceEquals(session.Views, _bomViews) && version == _bomVersion)
        {
            return;
        }

        _bomViews = session.Views;
        _bomVersion = version;
        BomTable.Children.Clear();
        BomTable.RowDefinitions.Clear();
        BomTable.ColumnDefinitions.Clear();
        for (int c = 0; c < 3; c++)
        {
            BomTable.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        }

        string[] rows = BillOfMaterials.Tsv(BillOfMaterials.Build(session.Views.Circuit, session.Views.Layout, session.Views.Catalog)).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        for (int r = 0; r < rows.Length; r++)
        {
            BomTable.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            string[] cells = rows[r].TrimEnd('\r').Split('\t');
            for (int c = 0; c < cells.Length; c++)
            {
                var text = new TextBlock { Text = cells[c], Style = ThemeResources.Style(r == 0 ? "LabelTextStyle" : "BodyTextStyle") };
                Grid.SetRow(text, r);
                Grid.SetColumn(text, c);
                BomTable.Children.Add(text);
            }
        }
    }

    private IEnumerable<RadioButton> Tabs() => TabStrip.Children.OfType<RadioButton>();

    private void OnTabChecked(object sender, RoutedEventArgs e)
    {
        string tab = (string)((RadioButton)sender).Tag;
        MultimeterPage.Visibility = tab == "multimetro" ? Visibility.Visible : Visibility.Collapsed;
        OscilloscopePage.Visibility = tab == "osciloscopio" ? Visibility.Visible : Visibility.Collapsed;
        OscilloscopePage.Visible = tab == "osciloscopio";
        BomPage.Visibility = tab == "materiales" ? Visibility.Visible : Visibility.Collapsed;
        if (_services is not null)
        {
            _services.Settings.Current.BenchTab = tab;
            Refresh();
        }
    }

    private void OnModeChecked(object sender, RoutedEventArgs e)
    {
        _mode = (string)((RadioButton)sender).Tag switch { "amps" => MeterMode.Amps, "ohms" => MeterMode.Ohms, _ => MeterMode.Volts };
        Refresh();
    }

    private void OnActionClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string id })
        {
            _services?.Shell.Invoke(id);
        }
    }
}
