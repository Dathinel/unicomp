// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Unicomp.App.Shell;
using Unicomp.App.Theme;
using Unicomp.App.Views.Bench.Logic;
using Unicomp.App.Views.Canvas;
using Unicomp.Core.Editor;
using Unicomp.Core.Layout3D;
using Unicomp.Core.Nets;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.System;

namespace Unicomp.App.Views.Bench;

/// <summary>
/// Osciloscopio de cuatro canales sobre <see cref="LiveSimulation.Scope"/>: cada canal con su color y su punta
/// (<see cref="EditorSession.ScopeProbes"/>, puesta con «Sonda» y un clic en el montaje o el esquema), disparo por flanco y
/// nivel, dos cursores con sus diferencias, tabla de medidas por canal y CSV. Se refresca con un temporizador propio (~10 fps).
/// </summary>
internal sealed partial class OscilloscopeView : UserControl
{
    private static readonly (string Label, double SecondsPerDiv)[] Timebases =
    [
        ("0,5 ms/div", 0.0005), ("1 ms/div", 0.001), ("2 ms/div", 0.002), ("5 ms/div", 0.005),
        ("10 ms/div", 0.01), ("20 ms/div", 0.02), ("50 ms/div", 0.05), ("100 ms/div", 0.1), ("200 ms/div", 0.2),
    ];
    private static readonly (string Label, double VoltsPerDiv)[] Volts =
    [
        ("Auto", -1), ("50 mV/div", 0.05), ("100 mV/div", 0.1), ("200 mV/div", 0.2), ("500 mV/div", 0.5),
        ("1 V/div", 1), ("2 V/div", 2), ("5 V/div", 5), ("10 V/div", 10),
    ];
    private const int HorizontalDivisions = 10;
    private const int VerticalDivisions = 8;
    private const int Channels = LiveSimulation.ScopeChannels;
    private static readonly int[] AllChannels = [0, 1, 2, 3];

    private readonly TextBlock[] _channelText = new TextBlock[Channels];
    private readonly Button[] _probeButtons = new Button[Channels];
    private readonly TextBlock[,] _cells = new TextBlock[Channels + 1, 11];
    private readonly ScopeMeasures?[] _measures = new ScopeMeasures?[Channels];
    private EditorServices? _services;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _timer;
    // Con Rebuilds: rearmar (Reiniciar, «Compilar y cargar», Depurar) suelta las sondas de la simulación aunque el montaje no cambie.
    private (Terminal? A, Terminal? B, Terminal? C, Terminal? D, int Version, object? Views, int Rebuilds) _probing;
    private bool[] _active = new bool[Channels];
    private double[][] _snap = [[], [], [], []];
    private int _start;
    private int _window;
    private double _mid;
    private double _voltsPerDiv = 1;
    private (double T, double V)? _cursor1;
    private (double T, double V)? _cursor2;
    private bool _visible;

    public OscilloscopeView()
    {
        InitializeComponent();
        foreach (var (label, seconds) in Timebases) TimebaseBox.Items.Add(new ComboBoxItem { Content = label, Tag = seconds });
        foreach (var (label, volts) in Volts) VoltsBox.Items.Add(new ComboBoxItem { Content = label, Tag = volts });
        TimebaseBox.SelectedIndex = 2;
        for (int ch = 0; ch < Channels; ch++)
        {
            int channel = ch;
            TriggerChannelBox.Items.Add(new ComboBoxItem { Content = $"CH{ch + 1}" });
            var row = new Grid { ColumnSpacing = 6 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(new Border { Width = 12, Height = 12, Background = ThemeResources.Brush(ChannelBrush(ch)), CornerRadius = new CornerRadius(6), VerticalAlignment = VerticalAlignment.Center });
            _channelText[ch] = new TextBlock { Style = ThemeResources.Style("LabelTextStyle"), VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(_channelText[ch], 1);
            row.Children.Add(_channelText[ch]);
            _probeButtons[ch] = new Button { Content = "Sonda", Padding = new Thickness(8, 2, 8, 2) };
            ToolTipService.SetToolTip(_probeButtons[ch], $"Poner la punta de CH{ch + 1}: clic en un pin o un hueco del montaje o del esquema");
            AutomationProperties.SetName(_probeButtons[ch], $"Poner la punta del canal {ch + 1}");
            _probeButtons[ch].Click += (_, _) => Arm(channel);
            Grid.SetColumn(_probeButtons[ch], 2);
            row.Children.Add(_probeButtons[ch]);
            var clear = new Button { Content = ThemeResources.Icon("CloseIcon"), Style = ThemeResources.Style("ToolButtonStyle") };
            ToolTipService.SetToolTip(clear, $"Quitar la punta de CH{ch + 1}");
            AutomationProperties.SetName(clear, $"Quitar la punta del canal {ch + 1}");
            clear.Click += (_, _) => Clear(channel);
            Grid.SetColumn(clear, 3);
            row.Children.Add(clear);
            ChannelRows.Children.Add(row);
        }

        BuildMeasureTable();
        VoltsBox.SelectedIndex = 0;
        TriggerChannelBox.SelectedIndex = 0;
        // Los eventos se enganchan aquí y no en el XAML: durante InitializeComponent saltarían antes de que exista la pantalla.
        foreach (var box in new[] { TimebaseBox, VoltsBox, TriggerChannelBox, TriggerEdgeBox }) box.SelectionChanged += (_, _) => Draw();
        TriggerLevelBox.ValueChanged += (_, _) => Draw();
        ScopeCanvas.SizeChanged += (_, _) => Draw();
    }

    private static string ChannelBrush(int channel) => $"Scope{channel + 1}Brush";

    public void Attach(EditorServices services)
    {
        _services = services;
        _timer?.Stop();
        _timer = Shell.UiTimers.Create(DispatcherQueue);
        _timer.Interval = TimeSpan.FromMilliseconds(100);
        _timer.IsRepeating = true;
        _timer.Tick += Shell.UiTimers.Guarded(() => Tick());
        _timer.Start();
    }

    /// <summary>Solo dibuja cuando la pestaña está a la vista (BenchView lo avisa al cambiar de pestaña).</summary>
    public bool Visible
    {
        get => _visible;
        set { _visible = value; if (value) Tick(); }
    }

    /// <summary>La pestaña con la frecuencia del primer canal que la tenga.</summary>
    public string TabText => ScopePanel.Tab([.. AllChannels.Where(c => _active[c]).Select(c => (c, _measures[c]))]);

    /// <summary>Medidas del canal (0..3) en el último refresco; null si no tiene sonda o traza.</summary>
    public ScopeMeasures? Measures(int channel) => _measures[channel];

    /// <summary>Base de tiempo por su texto («2 ms/div»), disparo y cursores (autoprueba y pruebas a mano).</summary>
    public void Configure(string timebase, int triggerChannel, ScopeEdge edge, double level)
    {
        TimebaseBox.SelectedIndex = Array.FindIndex(Timebases, t => t.Label == timebase);
        TriggerChannelBox.SelectedIndex = triggerChannel;
        TriggerEdgeBox.SelectedIndex = edge == ScopeEdge.Rising ? 0 : 1;
        TriggerLevelBox.Value = level;
    }

    /// <summary>Pone los dos cursores en esos instantes (s desde el borde izquierdo) y tensiones.</summary>
    public void SetCursors(double t1, double v1, double t2, double v2)
    {
        _cursor1 = (t1, v1);
        _cursor2 = (t2, v2);
        Draw();
    }

    /// <summary>Relee sondas y traza ahora (sin esperar al temporizador).</summary>
    public void Tick()
    {
        if (_services?.Session is not { } session) return;
        var live = session.Live;
        var probes = session.ScopeProbes;
        // Sin sonda propia, el canal 1 sigue a la punta + del multímetro, como en la versión de dos canales.
        Terminal?[] terminals = [probes[0] ?? session.ProbeA, probes[1], probes[2], probes[3]];
        var probing = (terminals[0], terminals[1], terminals[2], terminals[3], session.Views.ElectricalVersion, (object?)session.Views, live.Rebuilds);
        if (probing != _probing)
        {
            _probing = probing;
            live.SetScopeNodes([.. terminals.Select(t => NodeOf(session, t))]);
        }

        var active = live.ActiveScopeChannels;
        for (int ch = 0; ch < Channels; ch++)
        {
            _active[ch] = active.Contains(ch);
            _channelText[ch].Text = $"CH{ch + 1} " + (terminals[ch] is { } t ? Describe(t) : session.ScopeArm == ch ? "elige un punto…" : "sin sonda");
            _probeButtons[ch].Content = session.ScopeArm == ch ? "Eligiendo" : "Sonda";
        }

        if (!_visible && !session.Live.Running) return;
        if (PauseButton.IsChecked != true)
        {
            // Con el micro parado por el depurador, la traza acaba en el instante de la parada (el mundo calculó una corrida más).
            _snap = live.Scope.Snapshot(AllChannels, live.Halt?.SamplesAhead ?? 0);
            for (int ch = 0; ch < Channels; ch++) _measures[ch] = _active[ch] ? ScopePanel.Measure(_snap[ch], live.Step) : null;
        }

        if (!_visible) return;
        FillMeasureTable();
        Draw();
    }

    private static string Describe(Terminal t) => t.Pin?.ToString() ?? t.Hole!.Value.Describe();

    /// <summary>Pin del nodo grabable: el pin mismo, o el primer pin de la red del hueco.</summary>
    private static int? NodeOf(EditorSession session, Terminal? terminal)
    {
        if (terminal is not { } t) return null;
        if (t.Pin is { } pin) return session.Live.Node(pin);
        var first = AutoPlace3D.Nets(session.Views.Circuit, session.Views.Layout, session.Views.Catalog).PinsOf(t).FirstOrDefault();
        return first is { } p ? session.Live.Node(p) : null;
    }

    private void Arm(int channel)
    {
        if (_services?.Session is not { } session) return;
        session.ArmScope(session.ScopeArm == channel ? null : channel);
        _services.Shell.Refresh(session.ScopeArm is null ? "Sonda cancelada." : $"CH{channel + 1}: clic en el pin o el hueco que quieres ver (montaje o esquema). Esc cancela.");
        Tick();
    }

    private void Clear(int channel)
    {
        if (_services?.Session is not { } session) return;
        session.ScopeProbes[channel] = null;
        if (session.ScopeArm == channel) session.ArmScope(null);
        _services.Shell.Refresh($"CH{channel + 1} sin sonda.");
        Tick();
    }

    private double SecondsPerDiv => TimebaseBox.SelectedItem is ComboBoxItem { Tag: double s } ? s : 0.002;

    private double Step => _services?.Session.Live.Step ?? LiveSimulation.StepSeconds;

    private void Draw()
    {
        ScopeCanvas.Children.Clear();
        double w = ScopeCanvas.ActualWidth, h = ScopeCanvas.ActualHeight;
        if (w <= 0 || h <= 0) return;
        DrawGrid(w, h);
        int length = _snap[0].Length;
        _window = Math.Max(10, (int)Math.Round(SecondsPerDiv * HorizontalDivisions / Step));
        int trigger = Math.Clamp(TriggerChannelBox.SelectedIndex, 0, Channels - 1);
        var edge = TriggerEdgeBox.SelectedIndex == 1 ? ScopeEdge.Falling : ScopeEdge.Rising;
        double level = double.IsFinite(TriggerLevelBox.Value) ? TriggerLevelBox.Value : 0;
        _start = ScopePanel.WindowStart(_active[trigger] ? _snap[trigger] : null, edge, level, length, _window);
        int n = Math.Min(_window, length - _start);

        // Escala común a todos los canales: «Auto» encaja el rango combinado; centro en su punto medio.
        double min = double.MaxValue, max = double.MinValue;
        for (int ch = 0; ch < Channels; ch++)
        {
            if (!_active[ch] || n <= 0) continue;
            for (int i = _start; i < _start + n; i++) { min = Math.Min(min, _snap[ch][i]); max = Math.Max(max, _snap[ch][i]); }
        }

        bool any = min <= max;
        _mid = any ? (min + max) / 2 : 0;
        _voltsPerDiv = VoltsBox.SelectedItem is ComboBoxItem { Tag: double v } && v > 0 ? v : any ? ScopeTrace.VoltsPerDivision(min, max, VerticalDivisions - 1) : 1;
        AddText($"{Timebases[Math.Max(0, TimebaseBox.SelectedIndex)].Label} · {Measurement.Format(_voltsPerDiv, "V")}/div · centro {Measurement.Format(_mid, "V")}", 6, 2, "TextMutedBrush");
        if (!any)
        {
            AddText("Sin traza: pon una sonda (botón Sonda y clic en un pin) y simula (F5).", 6, h / 2 - 8, "TextMutedBrush");
            return;
        }

        for (int ch = 0; ch < Channels; ch++)
        {
            if (!_active[ch] || n <= 0) continue;
            var line = new Polyline { Stroke = ThemeResources.Brush(ChannelBrush(ch)), StrokeThickness = 1.5 };
            // Min/max por columna: diezmar por pasos convertiría un seno rápido en una recta.
            int stride = Math.Max(1, n / 1000);
            int columns = Math.Max(1, (n + stride - 1) / stride - 1), col = 0;
            foreach (var (lo, hi) in ScopeTrace.MinMax(_snap[ch], _start, n, stride))
            {
                double x = col++ / (double)columns * w;
                line.Points.Add(new Point(x, Y(lo, h)));
                if (hi > lo) line.Points.Add(new Point(x, Y(hi, h)));
            }

            ScopeCanvas.Children.Add(line);
        }

        // El nivel del disparo: una raya corta en el color de su canal en el borde izquierdo.
        double ty = Y(level, h);
        ScopeCanvas.Children.Add(new Line { X1 = 0, X2 = 14, Y1 = ty, Y2 = ty, Stroke = ThemeResources.Brush(ChannelBrush(trigger)), StrokeThickness = 3 });
        AddText(edge == ScopeEdge.Rising ? "T↑" : "T↓", 16, ty - 9, ChannelBrush(trigger));
        DrawCursors(w, h);
    }

    private double Y(double volts, double h) => Math.Clamp(h / 2 - (volts - _mid) / _voltsPerDiv * (h / VerticalDivisions), -h, h * 2);

    private void DrawGrid(double w, double h)
    {
        var grid = ThemeResources.Brush("StrokeBrush");
        for (int i = 0; i <= HorizontalDivisions; i++)
            ScopeCanvas.Children.Add(new Line { X1 = w * i / HorizontalDivisions, X2 = w * i / HorizontalDivisions, Y1 = 0, Y2 = h, Stroke = grid, StrokeThickness = i == HorizontalDivisions / 2 ? 1 : 0.5 });
        for (int j = 0; j <= VerticalDivisions; j++)
            ScopeCanvas.Children.Add(new Line { X1 = 0, X2 = w, Y1 = h * j / VerticalDivisions, Y2 = h * j / VerticalDivisions, Stroke = grid, StrokeThickness = j == VerticalDivisions / 2 ? 1 : 0.5 });
    }

    /// <summary>Los dos cursores (tiempo en vertical, tensión en horizontal) y su lectura con las diferencias.</summary>
    private void DrawCursors(double w, double h)
    {
        double span = _window * Step;
        var parts = new List<string>();
        foreach (var (cursor, index) in new[] { (_cursor1, 1), (_cursor2, 2) })
        {
            if (cursor is not { } c) continue;
            double x = c.T / span * w, y = Y(c.V, h);
            var brush = ThemeResources.Brush(index == 1 ? "TextBrush" : "AccentBrush");
            ScopeCanvas.Children.Add(new Line { X1 = x, X2 = x, Y1 = 0, Y2 = h, Stroke = brush, StrokeThickness = 1, StrokeDashArray = new DoubleCollection { 4, 3 } });
            ScopeCanvas.Children.Add(new Line { X1 = 0, X2 = w, Y1 = y, Y2 = y, Stroke = brush, StrokeThickness = 1, StrokeDashArray = new DoubleCollection { 4, 3 } });
            AddText($"C{index}", Math.Min(x + 3, w - 22), h - 18, index == 1 ? "TextBrush" : "AccentBrush");
            parts.Add(ScopePanel.Cursor(index, c.T, c.V));
        }

        if (_cursor1 is { } a && _cursor2 is { } b) parts.Add(ScopePanel.Cursors(new ScopeCursors(a.T, b.T, a.V, b.V)));
        CursorText.Text = parts.Count == 0 ? "Clic en la pantalla: cursor 1 · clic derecho: cursor 2 (tiempo y tensión)" : string.Join(" · ", parts);
    }

    private void AddText(string text, double x, double y, string brush)
    {
        var block = new TextBlock { Text = text, Style = ThemeResources.Style("CaptionTextStyle"), Foreground = ThemeResources.Brush(brush) };
        Microsoft.UI.Xaml.Controls.Canvas.SetLeft(block, x);
        Microsoft.UI.Xaml.Controls.Canvas.SetTop(block, y);
        ScopeCanvas.Children.Add(block);
    }

    /// <summary>La tabla de medidas: una columna de rótulos y una por canal; se crea una vez y se rellena en cada refresco.</summary>
    private void BuildMeasureTable()
    {
        for (int c = 0; c <= Channels; c++) MeasureTable.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        for (int r = 0; r <= ScopePanel.Rows.Count; r++) MeasureTable.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (int r = 0; r < ScopePanel.Rows.Count; r++) Place(new TextBlock { Text = ScopePanel.Rows[r], Style = ThemeResources.Style("CaptionTextStyle") }, r + 1, 0);
        for (int ch = 0; ch < Channels; ch++)
        {
            Place(new TextBlock { Text = $"CH{ch + 1}", Style = ThemeResources.Style("LabelTextStyle"), Foreground = ThemeResources.Brush(ChannelBrush(ch)), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Right }, 0, ch + 1);
            for (int r = 0; r < ScopePanel.Rows.Count; r++)
            {
                _cells[ch, r] = new TextBlock { Text = MeterReading.NoReading, Style = ThemeResources.Style("BodyTextStyle"), FontFamily = WinRT.CastExtensions.As<FontFamily>(Application.Current.Resources["MonoFontFamily"]), HorizontalAlignment = HorizontalAlignment.Right };
                Place(_cells[ch, r], r + 1, ch + 1);
            }
        }

        void Place(TextBlock block, int row, int column)
        {
            Grid.SetRow(block, row);
            Grid.SetColumn(block, column);
            MeasureTable.Children.Add(block);
        }
    }

    private void FillMeasureTable()
    {
        for (int ch = 0; ch < Channels; ch++)
        {
            var column = ScopePanel.Column(_measures[ch]);
            MeasureTable.ColumnDefinitions[ch + 1].Width = _active[ch] ? GridLength.Auto : new GridLength(0);
            for (int r = 0; r < column.Count; r++) _cells[ch, r].Text = column[r];
        }
    }

    private void OnCanvasPressed(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(ScopeCanvas);
        double w = Math.Max(1, ScopeCanvas.ActualWidth), h = Math.Max(1, ScopeCanvas.ActualHeight);
        var at = (Math.Clamp(point.Position.X / w, 0, 1) * _window * Step, _mid + (h / 2 - point.Position.Y) / (h / VerticalDivisions) * _voltsPerDiv);
        bool second = point.Properties.IsRightButtonPressed || e.KeyModifiers.HasFlag(VirtualKeyModifiers.Shift);
        if (second) _cursor2 = at; else _cursor1 = at;
        Draw();
    }

    private void OnCanvasMoved(object sender, PointerRoutedEventArgs e)
    {
        var props = e.GetCurrentPoint(ScopeCanvas).Properties;
        if (props.IsLeftButtonPressed || props.IsRightButtonPressed) OnCanvasPressed(sender, e);
    }

    private void OnExportCsv(object sender, RoutedEventArgs e) => _services?.Shell.Invoke("file.exportScopeCsv");

    /// <summary>Captura la zona del osciloscopio a PNG para el informe (D1); vacío si no hay traza.</summary>
    public async Task<IReadOnlyList<byte[]>> CapturePngAsync()
    {
        if (_services?.Session.Live.Scope.Count is not > 0 || ScopeArea.ActualWidth <= 0) return [];
        var bitmap = new Microsoft.UI.Xaml.Media.Imaging.RenderTargetBitmap();
        await bitmap.RenderAsync(ScopeArea);
        var pixels = await bitmap.GetPixelsAsync();
        using var reader = Windows.Storage.Streams.DataReader.FromBuffer(pixels);
        byte[] bgra = new byte[pixels.Length];
        reader.ReadBytes(bgra);
        return [await PngImage.EncodeAsync(bgra, bitmap.PixelWidth, bitmap.PixelHeight, BitmapAlphaMode.Premultiplied)];
    }
}
