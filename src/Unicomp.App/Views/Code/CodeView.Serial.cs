// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Unicomp.App.Services.Micros;
using Unicomp.App.Shell;
using Unicomp.App.Theme;
using Unicomp.App.Views.Code.Logic;
using Unicomp.Core.Code;
using Unicomp.Core.Cosim;

namespace Unicomp.App.Views.Code;

/// <summary>
/// El monitor y el trazador serie de la pestaña Código (diseno-micros-fisica.md §3.5, ronda F2.7), uno por micro (el que se ve):
/// velocidad, fin de línea, marcas de tiempo virtuales, filtro, guardar, enviar texto o hexadecimal y el puerto TCP de su UART;
/// el trazador con el formato del Arduino IDE 2 (y el CSV con encabezado de la estación), hasta 8 series, pausa y CSV.
/// </summary>
internal sealed partial class CodeView
{
    private const double PlotWindowDefault = 30;

    private readonly RadioButton _monitorTab = new() { Content = "Monitor serie", GroupName = "codigo-abajo" };
    private readonly RadioButton _plotterTab = new() { Content = "Trazador", GroupName = "codigo-abajo" };
    private readonly Grid _monitor = new() { Visibility = Visibility.Collapsed, RowSpacing = 4 };
    private readonly Grid _plotter = new() { Visibility = Visibility.Collapsed };
    private readonly ComboBox _baudBox = new() { MinWidth = 120 };
    private readonly ComboBox _endingBox = new() { MinWidth = 150 };
    private readonly ToggleButton _stampToggle = new() { Content = "Marcas de tiempo" };
    private readonly ToggleButton _scrollToggle = new() { Content = "Seguir", IsChecked = true };
    private readonly TextBox _filterBox = new() { PlaceholderText = "Filtrar líneas", MinWidth = 140 };
    private readonly TextBlock _tcpText = new() { VerticalAlignment = VerticalAlignment.Center, IsTextSelectionEnabled = true };
    private readonly TextBlock _baudWarning = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _baudFix = new();
    private readonly StackPanel _baudBar = new() { Orientation = Orientation.Horizontal, Spacing = 8, Visibility = Visibility.Collapsed, Padding = new Thickness(8, 2, 8, 2) };
    private readonly ScrollViewer _serialScroll = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(8, 2, 8, 2) };
    private readonly TextBlock _serialText = new() { IsTextSelectionEnabled = true, TextWrapping = TextWrapping.NoWrap, FontFamily = new FontFamily("Cascadia Mono, Consolas") };
    private readonly TextBox _sendBox = new() { PlaceholderText = "Mensaje para el micro (Intro para enviar)" };
    private readonly ToggleButton _hexToggle = new() { Content = "Hex" };
    private readonly Button _sendButton = new() { Content = "Enviar" };
    private readonly ToggleButton _pauseToggle = new() { Content = "Pausa" };
    private readonly ComboBox _windowBox = new() { MinWidth = 110 };
    private readonly StackPanel _legend = new() { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center };
    private readonly Microsoft.UI.Xaml.Controls.Canvas _plotCanvas = new();
    private readonly Dictionary<string, (SerialPlot Plot, long Fed)> _plots = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _monitorFrom = new(StringComparer.Ordinal);
    private long _serialVersionShown = -1;
    private string? _serialFor;
    private string _serialFilter = "";
    private long _plotVersionShown = -1;

    /// <summary>Los puertos TCP de las UART (los abre la ventana; aquí solo se enseña cuál es).</summary>
    public SerialSocketBridge? Bridge { get; set; }

    /// <summary>Lo que enseña el monitor ahora (la autoprueba lo lee).</summary>
    public string MonitorText => _serialText.Text;

    /// <summary>El trazador del micro que se ve (la autoprueba mira sus series).</summary>
    public SerialPlot? CurrentPlot => _current is { } c && _plots.TryGetValue(c.Reference, out var p) ? p.Plot : null;

    /// <summary>Cuántas líneas tiene dibujadas el trazador ahora mismo (las polilíneas del lienzo).</summary>
    public int PlottedLines => _plotCanvas.Children.OfType<Polyline>().Count(p => p.Points.Count > 1);

    private void BuildSerial(StackPanel bottomTabs, Grid bottom)
    {
        bottomTabs.Children.Add(_monitorTab);
        bottomTabs.Children.Add(_plotterTab);
        _monitorTab.Checked += (_, _) => ShowBottomPanel(2);
        _plotterTab.Checked += (_, _) => ShowBottomPanel(3);

        foreach (int b in SerialConsole.Bauds) _baudBox.Items.Add(b.ToString("N0", Unicomp.Core.Mechanics.SpanishNumbers.Culture) + " baudios");
        _baudBox.SelectedIndex = SerialConsole.Bauds.ToList().IndexOf(115200);
        foreach (var (_, label) in SerialConsole.Endings) _endingBox.Items.Add(label);
        _endingBox.SelectedIndex = 1;
        _baudBox.SelectionChanged += (_, _) => RefreshSerial(force: true);
        _stampToggle.Click += (_, _) => RefreshSerial(force: true);
        _filterBox.TextChanged += (_, _) => { _serialFilter = _filterBox.Text; RefreshSerial(force: true); };
        ToolTipService.SetToolTip(_stampToggle, "La hora de cada línea en tiempo simulado (no la del reloj)");
        ToolTipService.SetToolTip(_scrollToggle, "Bajar sola a la última línea");
        ToolTipService.SetToolTip(_tcpText, "Ábrelo desde el PC: pyserial serial_for_url(\"socket://127.0.0.1:puerto\"), Thonny o PuTTY en modo Raw");
        AutomationName(_baudBox, "Velocidad del monitor");
        AutomationName(_endingBox, "Fin de línea al enviar");
        AutomationName(_serialText, "Monitor serie");
        AutomationName(_sendBox, "Mensaje para el micro");
        var clear = new Button { Content = "Limpiar" };
        clear.Click += (_, _) => ClearSerial();
        var save = new Button { Content = "Guardar…" };
        save.Click += (_, _) => SaveSerial();
        var top = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Padding = new Thickness(8, 2, 8, 0) };
        foreach (var e in new FrameworkElement[] { _baudBox, _endingBox, _stampToggle, _scrollToggle, _filterBox, clear, save, _tcpText }) top.Children.Add(e);
        BuildRepl(top);
        _baudWarning.Foreground = ThemeResources.Brush("WarningBrush");
        _baudFix.Click += (_, _) =>
        {
            if (_current is { } c && _services?.Session.Live.SerialBaud(c.Reference) is { } b && b > 0)
                _baudBox.SelectedIndex = SerialConsole.Bauds.ToList().IndexOf(SerialConsole.Nearest(b));
        };
        _baudBar.Children.Add(_baudWarning);
        _baudBar.Children.Add(_baudFix);
        _serialScroll.Content = _serialText;
        var send = new Grid { ColumnSpacing = 6, Padding = new Thickness(8, 0, 8, 2) };
        send.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        send.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        send.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        send.Children.Add(_sendBox);
        Grid.SetColumn(_hexToggle, 1);
        send.Children.Add(_hexToggle);
        Grid.SetColumn(_sendButton, 2);
        send.Children.Add(_sendButton);
        ToolTipService.SetToolTip(_hexToggle, "Enviar bytes en hexadecimal (01 A0 FF), sin fin de línea");
        _sendButton.Click += (_, _) => SendSerial();
        _sendBox.KeyDown += (_, e) =>
        {
            if (e.Key != Windows.System.VirtualKey.Enter) return;
            e.Handled = true;
            SendSerial();
        };
        foreach (var h in new[] { GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto })
            _monitor.RowDefinitions.Add(new RowDefinition { Height = h });
        _monitor.Children.Add(top);
        Grid.SetRow(_baudBar, 1);
        _monitor.Children.Add(_baudBar);
        Grid.SetRow(_serialScroll, 2);
        _monitor.Children.Add(_serialScroll);
        Grid.SetRow(send, 3);
        _monitor.Children.Add(send);

        foreach (string w in new[] { "5 s", "10 s", "30 s", "60 s", "Todo" }) _windowBox.Items.Add(w);
        _windowBox.SelectedIndex = 2;
        _windowBox.SelectionChanged += (_, _) => DrawPlot(force: true);
        AutomationName(_windowBox, "Ventana de tiempo del trazador");
        _pauseToggle.Click += (_, _) => { if (CurrentPlot is { } p) p.Paused = _pauseToggle.IsChecked == true; };
        var plotClear = new Button { Content = "Limpiar" };
        plotClear.Click += (_, _) => { CurrentPlot?.Clear(); DrawPlot(force: true); };
        var csv = new Button { Content = "Exportar CSV…" };
        csv.Click += (_, _) => ExportPlot();
        // La leyenda puede tener muchas series (la estación da 13): se desplaza en horizontal sin empujar los botones.
        var plotTop = new Grid { ColumnSpacing = 6, Padding = new Thickness(8, 2, 8, 2) };
        FrameworkElement[] tools = [_pauseToggle, plotClear, csv, _windowBox, new ScrollViewer { Content = _legend, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, HorizontalScrollMode = ScrollMode.Enabled, VerticalScrollMode = ScrollMode.Disabled }];
        for (int i = 0; i < tools.Length; i++)
        {
            plotTop.ColumnDefinitions.Add(new ColumnDefinition { Width = i == tools.Length - 1 ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
            Grid.SetColumn(tools[i], i);
            plotTop.Children.Add(tools[i]);
        }
        _plotter.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _plotter.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _plotter.Children.Add(plotTop);
        var plotHost = new Border { Child = _plotCanvas, Margin = new Thickness(8, 0, 8, 4) };
        Grid.SetRow(plotHost, 1);
        _plotter.Children.Add(plotHost);
        _plotCanvas.SizeChanged += (_, _) => DrawPlot(force: true);
        AutomationName(_plotCanvas, "Trazador serie");

        Grid.SetRow(_monitor, 1);
        Grid.SetRow(_plotter, 1);
        bottom.Children.Add(_monitor);
        bottom.Children.Add(_plotter);
    }

    /// <summary>0 problemas, 1 salida, 2 monitor, 3 trazador; 4–8, los del depurador (<see cref="ShowDebugPanel"/>).</summary>
    private void ShowBottomPanel(int panel)
    {
        _problems.Visibility = panel == 0 ? Visibility.Visible : Visibility.Collapsed;
        _output.Visibility = panel == 1 ? Visibility.Visible : Visibility.Collapsed;
        _monitor.Visibility = panel == 2 ? Visibility.Visible : Visibility.Collapsed;
        _plotter.Visibility = panel == 3 ? Visibility.Visible : Visibility.Collapsed;
        ShowDebugPanel(panel);
        if (panel >= 2) RefreshSerial(force: true);
    }

    /// <summary>Abre el monitor o el trazador (la autoprueba y el menú Ver).</summary>
    public void ShowSerial(bool plotter)
    {
        if (plotter) _plotterTab.IsChecked = true;
        else _monitorTab.IsChecked = true;
    }

    private int Baud => _baudBox.SelectedIndex >= 0 ? SerialConsole.Bauds[_baudBox.SelectedIndex] : 115200;

    /// <summary>Con la simulación en marcha (la ventana lo llama en cada lectura en vivo): lo nuevo del serie al monitor y al trazador.</summary>
    public void RefreshSerial(bool force = false)
    {
        if (_services is not { } s || _current is not { } c) return;
        var live = s.Session.Live;
        _tcpText.Text = Bridge?.PortOf(c.Reference) is { } port
            ? $"TCP 127.0.0.1:{port}" + (Bridge.ClientsOf(c.Reference) is > 0 and var n ? $" · {n} conectado{(n == 1 ? "" : "s")}" : "")
            : "";
        long version = live.SerialVersion;
        if (!force && version == _serialVersionShown && _serialFor == c.Reference) return;
        (_serialVersionShown, _serialFor) = (version, c.Reference);
        var text = live.SerialLines(c.Reference);
        FeedPlot(c.Reference, text);

        string? warning = SerialConsole.BaudWarning(live.SerialBaud(c.Reference), Baud);
        _baudBar.Visibility = warning is null ? Visibility.Collapsed : Visibility.Visible;
        _baudWarning.Text = warning ?? "";
        _baudFix.Content = $"Cambiar a {SerialConsole.Nearest(live.SerialBaud(c.Reference)).ToString("N0", Unicomp.Core.Mechanics.SpanishNumbers.Culture)}";
        if (_monitor.Visibility == Visibility.Visible)
        {
            // Con otra velocidad, como en la placa real, no se lee nada útil: el aviso dice a cuál cambiar.
            _serialText.Text = warning is null ? SerialConsole.Format(text, _stampToggle.IsChecked == true, _serialFilter, MonitorFrom(c.Reference, text)) : "";
            if (_scrollToggle.IsChecked == true)
            {
                _serialScroll.UpdateLayout();
                _serialScroll.ChangeView(null, _serialScroll.ScrollableHeight, null, disableAnimation: true);
            }
        }

        if (_plotter.Visibility == Visibility.Visible) DrawPlot(force);
    }

    /// <summary>Las líneas completas que el trazador aún no vio (cuenta por su número absoluto, así que el recorte no repite ni pierde).</summary>
    private void FeedPlot(string reference, SerialText text)
    {
        if (!_plots.TryGetValue(reference, out var entry)) entry = (new SerialPlot(), -1);
        // Rearmado de la simulación: el serie vuelve a empezar.
        if (text.FirstLine + text.LineTimes.Count - 1 < entry.Fed)
        {
            entry.Fed = -1;
            entry.Plot.Clear();
        }

        long fed = entry.Fed;
        foreach (var (index, time, line) in text.Lines(complete: true))
        {
            if (index <= fed) continue;
            entry.Plot.AddLine(line, time * 1e-9);
            fed = index;
        }

        _plots[reference] = (entry.Plot, fed);
    }

    private void ClearSerial()
    {
        // El serie sigue guardado en la simulación: limpiar es enseñar desde la línea que llegue ahora, como en el Arduino IDE.
        if (_services is not { } s || _current is not { } c) return;
        var text = s.Session.Live.SerialLines(c.Reference);
        _monitorFrom[c.Reference] = text.FirstLine + text.LineTimes.Count;
        RefreshSerial(force: true);
    }

    private long MonitorFrom(string reference, SerialText text)
    {
        long from = _monitorFrom.GetValueOrDefault(reference);
        // Si la simulación se rearmó, el serie vuelve a empezar y lo limpiado ya no vale.
        if (from > text.FirstLine + text.LineTimes.Count) _monitorFrom[reference] = from = 0;
        return from;
    }

    private void SaveSerial()
    {
        if (_services is not { } s || _current is not { } c) return;
        if (FileDialogs.Save(WindowHandle, "Guardar lo del monitor serie", $"serie-{c.Reference}", ".txt", s.Settings.Current.LastExportFolder, ("Texto", "*.txt")) is not { } path) return;
        try
        {
            var lines = s.Session.Live.SerialLines(c.Reference);
            File.WriteAllText(path, SerialConsole.Format(lines, _stampToggle.IsChecked == true, _serialFilter, MonitorFrom(c.Reference, lines)));
            s.Shell.Hint($"Monitor serie guardado en «{path}».");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            s.Shell.Hint($"No se pudo guardar: {Services.Notifications.ErrorText.Of(e)}");
        }
    }

    private void SendSerial()
    {
        if (_services is not { } s || _current is not { } c) return;
        if (TrySendReplLine()) return;
        var ending = SerialConsole.Endings[Math.Max(0, _endingBox.SelectedIndex)].Ending;
        if (SerialConsole.Encode(_sendBox.Text, ending, _hexToggle.IsChecked == true, out string? error) is not { } bytes)
        {
            s.Shell.Hint(error ?? "Nada que enviar");
            return;
        }

        if (!s.Session.Live.SendSerial(c.Reference, bytes))
        {
            s.Shell.Hint($"{c.Reference} no está simulando: pulsa Simular (o Compilar y cargar) para hablar con él.");
            return;
        }

        _sendBox.Text = "";
    }

    private void ExportPlot()
    {
        if (_services is not { } s || _current is not { } c || CurrentPlot is not { Series.Count: > 0 } plot) return;
        if (FileDialogs.Save(WindowHandle, "Exportar el trazador a CSV", $"trazador-{c.Reference}", ".csv", s.Settings.Current.LastExportFolder, ("CSV", "*.csv")) is not { } path) return;
        try
        {
            File.WriteAllText(path, plot.ToCsv());
            s.Shell.Hint($"{plot.Series.Count} series exportadas a «{path}».");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            s.Shell.Hint($"No se pudo exportar: {Services.Notifications.ErrorText.Of(e)}");
        }
    }

    private static readonly string[] SeriesBrushes = ["Scope1Brush", "Scope2Brush", "Scope3Brush", "Scope4Brush", "AccentBrush", "WarningBrush", "InfoBrush", "WarningErrorBrush"];

    /// <summary>Dibuja las series visibles en la ventana de tiempo: escala automática, rejilla de cinco divisiones y la leyenda.</summary>
    private void DrawPlot(bool force = false)
    {
        if (CurrentPlot is not { } plot)
        {
            _plotCanvas.Children.Clear();
            _legend.Children.Clear();
            return;
        }

        if (!force && plot.Version == _plotVersionShown) return;
        _plotVersionShown = plot.Version;
        RebuildLegend(plot);
        _plotCanvas.Children.Clear();
        double w = _plotCanvas.ActualWidth, h = _plotCanvas.ActualHeight;
        if (w < 20 || h < 20) return;
        double span = _windowBox.SelectedIndex switch { 0 => 5, 1 => 10, 2 => 30, 3 => 60, _ => double.PositiveInfinity };
        // Hasta llenar la ventana, los datos empiezan a la izquierda (no se quedan apretados a la derecha).
        double first = plot.Series.Where(x => x.Points.Count > 0).Select(x => x.Points[0].X).DefaultIfEmpty(0).Min();
        double right = plot.LastX, left = double.IsInfinity(span) ? first : Math.Max(first, right - span);
        if (right - left < 1e-9) left = right - 1;
        var (min, max) = plot.YRange(left, right);
        var grid = ThemeResources.Brush("StrokeBrush");
        var muted = ThemeResources.Brush("TextMutedBrush");
        for (int i = 0; i <= 4; i++)
        {
            double y = h * i / 4;
            _plotCanvas.Children.Add(new Line { X1 = 0, X2 = w, Y1 = y, Y2 = y, Stroke = grid, StrokeThickness = 0.5 });
            var label = new TextBlock { Text = (max - (max - min) * i / 4).ToString("G4", Unicomp.Core.Mechanics.SpanishNumbers.Culture), FontSize = 10, Foreground = muted };
            Microsoft.UI.Xaml.Controls.Canvas.SetLeft(label, 2);
            Microsoft.UI.Xaml.Controls.Canvas.SetTop(label, Math.Clamp(y - 7, 0, h - 14));
            _plotCanvas.Children.Add(label);
        }

        var time = new TextBlock { Text = string.Create(Unicomp.Core.Mechanics.SpanishNumbers.Culture, $"{left:0.0} s … {right:0.0} s"), FontSize = 10, Foreground = muted };
        Microsoft.UI.Xaml.Controls.Canvas.SetLeft(time, w - 120);
        Microsoft.UI.Xaml.Controls.Canvas.SetTop(time, h - 14);
        _plotCanvas.Children.Add(time);
        int colour = 0;
        foreach (var series in plot.Series)
        {
            string brush = SeriesBrushes[colour++ % SeriesBrushes.Length];
            if (!series.Visible) continue;
            var line = new Polyline { Stroke = ThemeResources.Brush(brush), StrokeThickness = 1.5 };
            foreach (var (x, yv) in series.Points)
            {
                if (x < left || x > right || !double.IsFinite(yv)) continue;
                line.Points.Add(new Windows.Foundation.Point((x - left) / (right - left) * w, h - (yv - min) / (max - min) * h));
            }

            _plotCanvas.Children.Add(line);
        }
    }

    private void RebuildLegend(SerialPlot plot)
    {
        if (_legend.Children.Count == plot.Series.Count && _legend.Children.OfType<CheckBox>().Select(b => b.Content as string).SequenceEqual(plot.Series.Select(s => s.Name))) return;
        _legend.Children.Clear();
        for (int i = 0; i < plot.Series.Count; i++)
        {
            int index = i;
            var s = plot.Series[i];
            var box = new CheckBox { Content = s.Name, IsChecked = s.Visible, MinWidth = 0, Foreground = ThemeResources.Brush(SeriesBrushes[i % SeriesBrushes.Length]) };
            box.Click += (_, _) =>
            {
                if (!plot.SetVisible(index, box.IsChecked == true))
                {
                    box.IsChecked = false;
                    _services?.Shell.Hint($"El trazador enseña {SerialPlot.MaxVisible} series a la vez: oculta otra para ver «{s.Name}».");
                }

                DrawPlot(force: true);
            };
            _legend.Children.Add(box);
        }
    }
}
