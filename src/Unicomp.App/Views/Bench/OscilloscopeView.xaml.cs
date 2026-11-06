using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Unicomp.App.Shell;
using Unicomp.App.Theme;
using Unicomp.App.Views.Canvas;
using Unicomp.Core.Editor;
using Unicomp.Core.Layout3D;
using Unicomp.Core.Nets;
using Windows.Foundation;
using Windows.Graphics.Imaging;

namespace Unicomp.App.Views.Bench;

/// <summary>
/// Osciloscopio (D2): dos canales tomados de las sondas del multímetro (modo Medir), trazados sobre un Canvas con
/// Polyline desde <see cref="LiveSimulation.Scope"/>; base de tiempo y V/div ajustables, autoescala, pausa, cursor y CSV.
/// Se refresca con un temporizador propio (~10 fps), no con los cuadros del 3D.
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

    private EditorServices? _services;
    private DispatcherQueueTimer? _timer;
    private Terminal? _termA;
    private Terminal? _termB;
    private (Terminal? A, Terminal? B, int Version) _probing;
    private double? _cursorRatio;
    private Line? _cursorLine;
    private bool _visible;
    // Lo último fotografiado del búfer (D2, revisión de bloque): la pausa dibuja el cursor sobre esta copia congelada.
    private double[] _snapA = [];
    private double[] _snapB = [];
    private int _window;

    public OscilloscopeView()
    {
        InitializeComponent();
        foreach (var (label, seconds) in Timebases) TimebaseBox.Items.Add(new ComboBoxItem { Content = label, Tag = seconds });
        foreach (var (label, volts) in Volts) VoltsBox.Items.Add(new ComboBoxItem { Content = label, Tag = volts });
        ScopeCanvas.SizeChanged += (_, _) => DrawGrid();
    }

    public void Attach(EditorServices services)
    {
        _services = services;
        _timer?.Stop();
        _timer = DispatcherQueue.CreateTimer();
        _timer.Interval = TimeSpan.FromMilliseconds(100);
        _timer.IsRepeating = true;
        _timer.Tick += (_, _) => Tick();
        _timer.Start();
    }

    /// <summary>Solo dibuja cuando la pestaña está a la vista (BenchView lo avisa al cambiar de pestaña).</summary>
    public bool Visible
    {
        get => _visible;
        set { _visible = value; if (value) Tick(); }
    }

    public void Detach() { _timer?.Stop(); _services?.Session.Live.SetScopeNodes(null, null); }

    private void Tick()
    {
        if (!_visible || _services?.Session is not { } session) return;
        var live = session.Live;
        // Las sondas del multímetro se copian al osciloscopio: siguen grabando aunque se salga del modo Medir.
        if (session.ProbeA is { } a) _termA = a;
        if (session.ProbeB is { } b) _termB = b;
        var probing = (_termA, _termB, session.Views.ElectricalVersion);
        if (probing != _probing)
        {
            _probing = probing;
            live.SetScopeNodes(NodeOf(session, _termA), NodeOf(session, _termB));
        }

        ProbeAText.Text = "CH1 " + (_termA is { } ta ? ta.ToString() : "—");
        ProbeBText.Text = "CH2 " + (_termB is { } tb ? tb.ToString() : "—");
        // En pausa no se relee el búfer: la traza queda congelada, pero el cursor y las escalas siguen respondiendo sobre la copia.
        if (PauseButton.IsChecked == true)
        {
            DrawCursor(session);
            return;
        }

        Draw(session);
    }

    /// <summary>Pin del nodo grabable: el pin mismo, o el primer pin de la red del hueco.</summary>
    private static int? NodeOf(EditorSession session, Terminal? terminal)
    {
        if (terminal is not { } t) return null;
        if (t.Pin is { } pin) return session.Live.Node(pin);
        var nets = AutoPlace3D.Nets(session.Views.Circuit, session.Views.Layout, session.Views.Catalog);
        var first = nets.PinsOf(t).FirstOrDefault();
        return first is { } p ? session.Live.Node(p) : null;
    }

    private double TimebasePerDiv => TimebaseBox.SelectedItem is ComboBoxItem { Tag: double s } ? s : 0.01;

    private double EffectiveVoltsPerDiv(int window)
    {
        if (VoltsBox.SelectedItem is ComboBoxItem { Tag: double v } && v > 0) return v;
        // «Auto»: el rango combinado de los dos canales en la ventana visible.
        double min = double.MaxValue, max = double.MinValue;
        foreach (var r in new[] { ScopeTrace.Range(_snapA, window), ScopeTrace.Range(_snapB, window) })
        {
            if (r is { } range) { min = Math.Min(min, range.Min); max = Math.Max(max, range.Max); }
        }

        return min > max ? 1 : ScopeTrace.VoltsPerDivision(min, max, VerticalDivisions);
    }

    private void Draw(EditorSession session)
    {
        var scope = session.Live.Scope;
        double w = ScopeCanvas.ActualWidth, h = ScopeCanvas.ActualHeight;
        if (w <= 0 || h <= 0) return;
        _snapA = scope.Snapshot(0);
        _snapB = scope.Snapshot(1);
        _window = Math.Max(10, (int)Math.Round(TimebasePerDiv * HorizontalDivisions / session.Live.Step));
        int n = Math.Min(_window, _snapA.Length);
        double voltsPerDiv = EffectiveVoltsPerDiv(n);
        // Los dos canales comparten escala y centro (la media del rango combinado).
        double mid = 0;
        var ra = ScopeTrace.Range(_snapA, n);
        var rb = ScopeTrace.Range(_snapB, n);
        if (ra is { } a && rb is { } b) mid = (Math.Min(a.Min, b.Min) + Math.Max(a.Max, b.Max)) / 2;
        else if (ra is { } only) mid = (only.Min + only.Max) / 2;

        var traces = ScopeCanvas.Children.OfType<Polyline>().ToList();
        var channels = new[] { _snapA, _snapB };
        for (int ch = 0; ch < 2; ch++)
        {
            var line = ch < traces.Count ? traces[ch] : new Polyline { Stroke = ch == 0 ? ThemeResources.Brush("AccentBrush") : ThemeResources.Brush("WarningBrush"), StrokeThickness = 1.5 };
            line.Points.Clear();
            // Min/max por columna (revisión de bloque): sin él, un seno rápido se dibujaba como recta al diezmar.
            int stride = Math.Max(1, n / 1000);
            int col = 0;
            foreach (var (lo, hi) in ScopeTrace.MinMax(channels[ch], channels[ch].Length - n, n, stride))
            {
                double x = col / (double)Math.Max(1, n / stride - 1) * w;
                col++;
                line.Points.Add(new Point(x, Math.Clamp(h / 2 - (lo - mid) / voltsPerDiv * (h / VerticalDivisions), -h, h * 2)));
                if (hi > lo)
                {
                    line.Points.Add(new Point(x, Math.Clamp(h / 2 - (hi - mid) / voltsPerDiv * (h / VerticalDivisions), -h, h * 2)));
                }
            }

            if (ch >= traces.Count) ScopeCanvas.Children.Add(line);
        }

        DrawCursor(session);
        double? hz = ScopeTrace.FrequencyHz(_snapA, session.Live.Step);
        FreqText.Text = hz is { } f ? $"CH1 ≈ {(f >= 1000 ? $"{f / 1000:0.##} kHz" : $"{f:0.#} Hz")}" : "";
    }

    /// <summary>Cursor vertical con lectura de t y de los dos canales sobre la última instantánea (también en pausa).</summary>
    private void DrawCursor(EditorSession session)
    {
        double w = ScopeCanvas.ActualWidth, h = ScopeCanvas.ActualHeight;
        if (w <= 0 || h <= 0) return;
        int n = Math.Min(_window, _snapA.Length);
        if (_cursorRatio is { } ratio && n > 0)
        {
            double cx = ratio * w;
            if (_cursorLine is null)
            {
                _cursorLine = new Line { Stroke = ThemeResources.Brush("TextMutedBrush"), StrokeThickness = 1, StrokeDashArray = new DoubleCollection { 4, 2 } };
                ScopeCanvas.Children.Add(_cursorLine);
            }

            (_cursorLine.X1, _cursorLine.X2, _cursorLine.Y1, _cursorLine.Y2) = (cx, cx, 0, h);
            int idx = _snapA.Length - n + (int)Math.Round(ratio * (n - 1));
            double t = idx * session.Live.Step;
            string ch2 = _snapB.Length > 0 ? $"{_snapB[Math.Min(idx, _snapB.Length - 1)]:0.###} V" : "—";
            CursorText.Text = $"t = {t * 1000:0.##} ms · CH1 = {_snapA[idx]:0.###} V · CH2 = {ch2}";
        }
        else if (_cursorLine is not null)
        {
            ScopeCanvas.Children.Remove(_cursorLine);
            _cursorLine = null;
            CursorText.Text = "";
        }
    }

    private void DrawGrid()
    {
        ScopeCanvas.Children.Clear();
        _cursorLine = null;
        double w = ScopeCanvas.ActualWidth, h = ScopeCanvas.ActualHeight;
        if (w <= 0 || h <= 0) return;
        var grid = ThemeResources.Brush("StrokeBrush");
        for (int i = 0; i <= HorizontalDivisions; i++)
            ScopeCanvas.Children.Add(new Line { X1 = w * i / HorizontalDivisions, X2 = w * i / HorizontalDivisions, Y1 = 0, Y2 = h, Stroke = grid, StrokeThickness = i == HorizontalDivisions / 2 ? 1 : 0.5 });
        for (int j = 0; j <= VerticalDivisions; j++)
            ScopeCanvas.Children.Add(new Line { X1 = 0, X2 = w, Y1 = h * j / VerticalDivisions, Y2 = h * j / VerticalDivisions, Stroke = grid, StrokeThickness = j == VerticalDivisions / 2 ? 1 : 0.5 });
    }

    private void OnScaleChanged(object sender, SelectionChangedEventArgs e) => Tick();

    private void OnAutoscale(object sender, RoutedEventArgs e) => VoltsBox.SelectedIndex = 0; // «Auto» ya calcula en cada trazo

    private void OnCanvasPressed(object sender, PointerRoutedEventArgs e)
    {
        var p = e.GetCurrentPoint(ScopeCanvas).Position;
        _cursorRatio = Math.Clamp(p.X / Math.Max(1, ScopeCanvas.ActualWidth), 0, 1);
        Tick();
    }

    private void OnCanvasMoved(object sender, PointerRoutedEventArgs e)
    {
        if (e.GetCurrentPoint(ScopeCanvas).Properties.IsLeftButtonPressed) OnCanvasPressed(sender, e);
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
