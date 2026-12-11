// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Unicomp.App.Services.Micros;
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
    private MicroBench? _micros;
    private string? _chosenMicro;
    private long _serialShown = -1;
    private string? _serialFor;
    private bool _fillingMicros;
    private int _uart;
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

        if (MicroPage.Visibility == Visibility.Visible)
        {
            RefreshMicro(session);
        }
    }

    /// <summary>Los micros emulados de la ventana (los da al abrir la simulación en vivo).</summary>
    public void AttachMicros(MicroBench micros) => _micros = micros;

    /// <summary>El micro de la pestaña Micro: el elegido, el seleccionado si es un ESP32, o el primero del montaje.</summary>
    public string? MicroTarget => _services?.Session is { } s ? MicroBench.Target(s.Views.Circuit, s.Views.Catalog, _chosenMicro, s.Selected) : null;

    /// <summary>Lo que enseña el monitor ahora mismo.</summary>
    public string SerialText => SerialBox.Text;

    private void RefreshMicro(EditorSession session)
    {
        var micros = MicroBench.Micros(session.Views.Circuit, session.Views.Catalog);
        string? target = MicroTarget;
        _fillingMicros = true;
        if (MicroBox.Items.Count != micros.Count || micros.Where((m, i) => !Equals(MicroBox.Items[i], m.Reference)).Any())
        {
            MicroBox.Items.Clear();
            foreach (var m in micros) MicroBox.Items.Add(m.Reference);
        }

        MicroBox.SelectedItem = target;
        var micro = micros.FirstOrDefault(m => m.Reference == target);
        // Las UART del chip (la Mega lleva cuatro: Serial3 también se ve aquí).
        int uarts = micro is not null && session.Views.Catalog.Find(micro.DefinitionId) is { } board && Core.Cosim.McuFamily.Of(board) is { } family ? family.Uarts : 1;
        if (UartBox.Items.Count != uarts)
        {
            UartBox.Items.Clear();
            for (int u = 0; u < uarts; u++) UartBox.Items.Add(u == 0 ? "Serial" : $"Serial{u}");
        }
        _uart = Math.Min(_uart, uarts - 1);
        UartBox.SelectedIndex = _uart;
        UartBox.Visibility = uarts > 1 ? Visibility.Visible : Visibility.Collapsed;
        _fillingMicros = false;
        ProgramText.Text = SerialMonitorText.Program(micro?.Firmware, micros.Count);
        CompileButton.IsEnabled = micro is not null && _micros?.Busy != true;
        var module = target is null ? null : _micros?.Host.Micro(target);
        TcpText.Text = (module is null ? null : SerialMonitorText.Silent(target!, module.Silence))
            ?? SerialMonitorText.Status(_micros?.Status, module?.ForwardedPort, session.Live.Running);
        KillButton.IsEnabled = session.Live.Running && module is { Fault: null };
        string serial = target is null ? "" : session.Live.Serial(target, _uart);
        MicroTab.Content = SerialMonitorText.Tab(target, serial);
        long version = session.Live.SerialVersion;
        string shownFor = $"{target}:{_uart}";
        if (version != _serialShown || shownFor != _serialFor)
        {
            (_serialShown, _serialFor) = (version, shownFor);
            // Como el monitor del Arduino IDE: sigue la última línea si ya se estaba al final.
            bool atEnd = SerialScroll.VerticalOffset >= SerialScroll.ScrollableHeight - 4;
            SerialBox.Text = SerialMonitorText.Shown(serial);
            if (atEnd)
            {
                SerialScroll.UpdateLayout();
                SerialScroll.ChangeView(null, SerialScroll.ScrollableHeight, null, disableAnimation: true);
            }
        }
    }

    private void OnMicroChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_fillingMicros) return;
        _chosenMicro = MicroBox.SelectedItem as string;
        Refresh();
    }

    private void OnUartChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_fillingMicros || UartBox.SelectedIndex < 0) return;
        _uart = UartBox.SelectedIndex;
        Refresh();
    }

    private void OnSendKeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        if (e.Key != Windows.System.VirtualKey.Enter) return;
        e.Handled = true;
        Send();
    }

    private void OnSendClick(object sender, RoutedEventArgs e) => Send();

    /// <summary>«Cerrarlo»: mata el proceso del micro sin esperar a la simulación (la barrera ve su salida y lo deja en rojo).</summary>
    private void OnKillClick(object sender, RoutedEventArgs e)
    {
        if (MicroTarget is { } target) _micros?.Host.Micro(target)?.Kill();
    }

    /// <summary>Manda lo escrito (con salto de línea, como el monitor del Arduino IDE) al micro de la pestaña.</summary>
    public bool Send(string? text = null)
    {
        text ??= SendBox.Text;
        if (_services?.Session is not { } session || MicroTarget is not { } target) return false;
        if (!session.Live.SendSerial(target, text + "\n", _uart))
        {
            _services.Shell.Hint($"{target} no está corriendo: compílalo y simula (F5) para hablarle por serie.");
            return false;
        }

        SendBox.Text = "";
        return true;
    }

    /// <summary>Abre una pestaña por su id («multimetro», «osciloscopio», «generador», «micro», «materiales»).</summary>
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
        MicroPage.Visibility = tab == "micro" ? Visibility.Visible : Visibility.Collapsed;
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
