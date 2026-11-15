using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Unicomp.App.Shell;
using Unicomp.App.Theme;
using Unicomp.App.Views.Bench.Logic;
using Unicomp.Core.Bom;
using Unicomp.Core.Editor;
using Unicomp.Core.Nets;
using Unicomp.Core.Serialization;
using Unicomp.Core.Sync;

namespace Unicomp.App.Views.Bench;

internal sealed partial class BenchView : UserControl, IEditorView
{
    private EditorServices? _services;
    private MeterFunction _function = MeterFunction.VoltsDc;
    private MeterReading? _reading;
    private string? _expected;
    private string? _autoNote;
    private CircuitViews? _bomViews;
    private (int Electrical, int Visual)? _bomVersion;

    public BenchView()
    {
        InitializeComponent();
        var functions = MultimeterReadout.Functions;
        for (int i = 0; i < functions.Count; i++)
        {
            var (function, symbol, label, name, _) = functions[i];
            var content = new StackPanel { Spacing = 0 };
            content.Children.Add(new TextBlock { Text = symbol, Style = ThemeResources.Style("SubtitleTextStyle"), HorizontalAlignment = HorizontalAlignment.Center });
            content.Children.Add(new TextBlock { Text = label, Style = ThemeResources.Style("MicroTextStyle"), HorizontalAlignment = HorizontalAlignment.Center });
            var key = new RadioButton { Content = content, GroupName = "MeterFunction", Style = ThemeResources.Style("SelectorKeyStyle"), Tag = i, IsChecked = function == _function };
            ToolTipService.SetToolTip(key, $"{symbol}: {name}");
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(key, name);
            key.Checked += (_, _) => SetFunction(function);
            Grid.SetColumn(key, i % 3);
            Grid.SetRow(key, i / 3);
            FunctionKeys.Children.Add(key);
        }

        ShowFunction();
    }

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
        GeneratorPage.Attach(services);
    }

    /// <summary>La función del selector del multímetro.</summary>
    public MeterFunction Function => _function;

    /// <summary>Lo último que marcó la pantalla del multímetro (null sin puntas).</summary>
    public MeterReading? Reading => _reading;

    /// <summary>La continuidad está pitando: la ventana lo suena con el beeper si el sonido está activado.</summary>
    public bool Beeping => _reading?.Beep == true;

    public OscilloscopeView Scope => OscilloscopePage;

    public GeneratorView Generator => GeneratorPage;

    /// <summary>Captura PNG del osciloscopio para el informe; vacío si no hay traza.</summary>
    public Task<IReadOnlyList<byte[]>> ScopeCapturesAsync() => OscilloscopePage.CapturePngAsync();

    /// <summary>Gira el selector (teclas o autoprueba).</summary>
    public void SetFunction(MeterFunction function)
    {
        _function = function;
        foreach (var key in FunctionKeys.Children.OfType<RadioButton>())
        {
            key.IsChecked = MultimeterReadout.Functions[(int)key.Tag].Function == function;
        }

        ShowFunction();
        Refresh();
    }

    /// <summary>Lo que pide un paso de guía: la pantalla enseña lo esperado y «Anotar medida» lo guarda junto a la lectura; null lo quita.</summary>
    public void Expect(string? expected, string? note = null, MeterFunction? function = null)
    {
        _expected = string.IsNullOrWhiteSpace(expected) ? null : expected.Trim();
        ExpectedText.Text = _expected is null ? "" : $"Esperado: {_expected}";
        ExpectedText.Visibility = _expected is null ? Visibility.Collapsed : Visibility.Visible;
        NoteBox.Text = MultimeterReadout.NoteText(NoteBox.Text, _autoNote, note);
        _autoNote = note;
        if (function is { } f) SetFunction(f);
    }

    /// <summary>Lectura del multímetro, puntas, pestañas con lo que mide cada instrumento y tabla de materiales; la ventana la llama en cada cuadro.</summary>
    public void Refresh()
    {
        if (_services?.Session is not { } session)
        {
            return;
        }

        bool probed = session.ProbeA is not null || session.ProbeWire is not null;
        _reading = probed ? session.Meter(_function) : null;
        ReadingText.Text = MultimeterReadout.Display(_reading, probed && (session.ProbeB is not null || session.ProbeWire is not null || _function == MeterFunction.Amps));
        BeepText.Visibility = Beeping ? Visibility.Visible : Visibility.Collapsed;
        ProbeAText.Text = session.ProbeWire is { } wire ? $"en serie con el cable {wire}" : MultimeterReadout.Probe("+", session.ProbeA);
        ProbeBText.Text = MultimeterReadout.Probe("−", session.ProbeB);
        NoteButton.IsEnabled = _reading?.Value is not null;
        NotedText.Text = MultimeterReadout.Count(session.Views.Assembly.Measurements.Count);
        MeterTab.Content = MultimeterReadout.Tab(_reading);
        ScopeTab.Content = OscilloscopePage.TabText;
        GeneratorTab.Content = GeneratorPage.TabText;
        if (BomPage.Visibility == Visibility.Visible)
        {
            RefreshBom(session);
        }

        if (GeneratorPage.Visibility == Visibility.Visible)
        {
            GeneratorPage.Refresh();
        }
    }

    /// <summary>Abre una pestaña por su id («multimetro», «osciloscopio», «generador», «materiales»).</summary>
    public void ShowTab(string tab)
    {
        foreach (var button in Tabs())
        {
            if ((string)button.Tag == tab) button.IsChecked = true;
        }
    }

    /// <summary>
    /// «Anotar medida»: guarda lo que marca la pantalla con la etiqueta (<paramref name="note"/> o la del cuadro), la hora y lo esperado
    /// (<paramref name="expected"/> o lo que puso <see cref="Expect"/>). Devuelve la pista para la barra de estado.
    /// </summary>
    public string NoteMeasurement(string? note = null, string? expected = null)
    {
        if (_services?.Session is not { } session || _reading is not { Value: not null } reading)
        {
            return "Pon las puntas (M y clic en un pin, hueco o cable) y espera a que haya lectura antes de anotar.";
        }

        Terminal? a = session.ProbeA ?? (session.ProbeWire is { } wire ? session.Views.Layout.Wires.FirstOrDefault(w => w.Id == wire)?.A : null);
        if (a is not { } plus)
        {
            return "Pon las puntas antes de anotar.";
        }

        note = (note ?? NoteBox.Text).Trim();
        expected ??= _expected;
        session.Views.AddMeasurement(new NotedMeasurement(plus, session.ProbeB ?? plus, MultimeterReadout.ToMeasurement(reading), note, DateTime.Now, reading.Text, expected, reading.Function));
        NoteBox.Text = "";
        Expect(null);
        return MultimeterReadout.Noted(reading.Text, note, session.Views.Assembly.Measurements.Count, expected);
    }

    private void ShowFunction()
    {
        FunctionText.Text = MultimeterReadout.Name(_function);
        FunctionHint.Text = MultimeterReadout.Hint(_function);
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
        GeneratorPage.Visibility = tab == "generador" ? Visibility.Visible : Visibility.Collapsed;
        BomPage.Visibility = tab == "materiales" ? Visibility.Visible : Visibility.Collapsed;
        if (_services is not null)
        {
            _services.Settings.Current.BenchTab = tab;
            Refresh();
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
