// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Unicomp.App.Services.Settings;
using Unicomp.App.Shell;
using Unicomp.App.Theme;
using Unicomp.App.Views.Canvas.Logic;
using Unicomp.Core.Circuit;
using Unicomp.Core.Editor;
using Unicomp.Core.Geometry;
using Unicomp.Core.Schematic;
using Windows.Foundation;
using XamlCanvas = Microsoft.UI.Xaml.Controls.Canvas;

namespace Unicomp.App.Views.Canvas;

/// <summary>Pinta el Schematic de la SchematicSession y traduce píxeles a rejilla; el estado de edición vive en Core (D-001).</summary>
internal sealed partial class SchematicView : UserControl, IEditorView
{
    private EditorServices? _services;
    private SchematicSession? _session;
    private float _zoom = SchematicFit.DefaultZoom;
    private Point _pan = new(60, 60);
    private bool _panning;
    public bool HandMode { get; set; }
    private bool _fitPending;
    private Point _lastPointer;
    private int _pressRevision;
    // Presentación (diseno.md §3.2): trazos ×2 y texto +2 pt.
    private double _strokeScale = 1;
    private double _textExtra;

    public SchematicView()
    {
        InitializeComponent();
        SizeChanged += (_, _) => { if (_fitPending) Fit(); };
    }

    /// <summary>Centra y encuadra el esquema en el visor (fallo 3 del repaso); si aún no tiene tamaño, al primer SizeChanged.</summary>
    public void Fit()
    {
        if (_session is null) return;
        if (ActualWidth <= 0 || ActualHeight <= 0) { _fitPending = true; return; }
        _fitPending = false;
        var views = _session.Views;
        float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
        void Include(Point2 p) => (minX, minY, maxX, maxY) = (MathF.Min(minX, p.X), MathF.Min(minY, p.Y), MathF.Max(maxX, p.X), MathF.Max(maxY, p.Y));
        // Todo lo que se pinta: símbolos, masas y alimentaciones, cables, etiquetas de red y rótulos.
        foreach (var item in SchematicDrawing.Build(views.Circuit, views.Schematic, views.Catalog))
        {
            switch (item)
            {
                case DrawLine l: Include(l.A); Include(l.B); break;
                case DrawDot d: Include(d.At); break;
                case DrawText t:
                    float width = SymbolShape.CharWidth * t.Text.Length;
                    Include(new Point2(t.At.X - (t.Align < 0 ? width : t.Align == 0 ? width / 2 : 0), t.At.Y - 0.5f));
                    Include(new Point2(t.At.X + (t.Align > 0 ? width : t.Align == 0 ? width / 2 : 0), t.At.Y));
                    break;
            }
        }
        if (minX > maxX) (minX, minY, maxX, maxY) = (0, 0, 0, 0);
        _content = (minX, minY, maxX, maxY);
        var (zoom, panX, panY) = SchematicFit.Compute(minX, minY, maxX, maxY, (float)ActualWidth, (float)ActualHeight);
        _zoom = zoom;
        _pan = new Point(panX, panY);
        Redraw();
    }

    /// <summary>Centra el símbolo en el visor sin cambiar el zoom («Ver en esquema», Ctrl+Inicio).</summary>
    public void CenterOn(string reference)
    {
        if (_session?.Views.Schematic.SymbolOf(reference) is not { } s) return;
        _fitPending = false;
        _pan = new Point(ActualWidth / 2 - s.Position.X * _zoom, ActualHeight / 2 - s.Position.Y * _zoom);
        Redraw();
    }

    /// <summary>Punto de pantalla (DIP, respecto al visor) del origen de un símbolo; la autoprueba comprueba el centrado.</summary>
    public Point? SymbolPixel(string reference) => _session?.Views.Schematic.SymbolOf(reference) is { } s ? ToPx(s.Position) : null;

    /// <summary>Referencias con aviso: su símbolo lleva borde rojo.</summary>
    public HashSet<string> Warned { get; set; } = [];

    public void Attach(EditorServices services)
    {
        _services = services;
        _session = services.Session.Schematic;
        Redraw();
    }

    private void Status(string text) => _services?.Shell.Hint(text);

    // Arrastre desde el catálogo (la sesión está colocando en 3D): soltar aquí añade el símbolo al esquema en su sitio automático.
    private void OnDragOver(object sender, DragEventArgs e)
    {
        if (_services?.Session is { Mode: EditorMode.Place }) e.AcceptedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Copy;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        if (_services?.Session is not { Mode: EditorMode.Place, Placing: { } id } session) return;
        session.Cancel();
        string reference = session.Views.AddComponent(id);
        session.ViewsChanged();
        _services.Shell.Refresh($"{reference} añadido al esquema; arrastra desde un pin a otro para cablear.");
    }

    /// <summary>Se editó desde aquí: la ventana repinta las dos vistas.</summary>
    private void Changed() => _services?.Shell.Refresh();

    /// <summary>Pines que la guía pide conectar: se rodean en magenta.</summary>
    public IReadOnlyList<PinRef> HighlightPins { get; set; } = [];

    private long _liveDrawn;
    private (float MinX, float MinY, float MaxX, float MaxY) _content;

    // Las tensiones y corrientes van en su propia capa: el repintado en vivo solo rehace estos textos, no el lienzo entero.
    private XamlCanvas? _liveLayer;

    /// <summary>Con la simulación en marcha y la capa de tensiones y corrientes visible, rehace sus rótulos unas diez veces por segundo.</summary>
    public void RedrawLive()
    {
        if (Visibility != Visibility.Visible || _services is not { } services || _session is null || !services.Session.Live.Running || !services.Settings.Current.LayerVisible(AppSettings.LayerLive)) return;
        if (Environment.TickCount64 - _liveDrawn < LiveReadout.Interval.TotalMilliseconds) return;
        if (_liveLayer is null) { Redraw(); return; }
        _liveDrawn = Environment.TickCount64;
        _liveLayer.Children.Clear();
        foreach (var t in SchematicDrawing.Build(_session.Views.Circuit, _session.Preview(), _session.Views.Catalog, services.Session.Live.Snapshot).OfType<DrawText>().Where(t => t.Ink == Ink.Live))
            AddLiveText(t);
    }

    private void AddLiveText(DrawText t)
    {
        double size = SchematicFit.TextSize(ThemeResources.Size("MicroFontSize") + _textExtra, _zoom);
        if (_liveLayer is null || size < SchematicFit.MinReadableText) return;
        AddText(_liveLayer, ToPx(t.At), t.Text, size, ThemeResources.Brush("AccentBrush"), Align(t));
    }

    private static TextAlignment Align(DrawText t) => t.Align > 0 ? TextAlignment.Left : t.Align < 0 ? TextAlignment.Right : TextAlignment.Center;

    /// <summary>PNG del esquema entero encuadrado en el visor, a <paramref name="scale"/> veces su tamaño en pantalla; null si el esquema no está a la vista.</summary>
    public async Task<byte[]?> CapturePngAsync(double scale)
    {
        if (_session is null || Visibility != Visibility.Visible || ActualWidth <= 0 || ActualHeight <= 0) return null;
        var (zoom, pan) = (_zoom, _pan);
        Fit();
        // Al menos a la escala de fábrica (la del SVG): un esquema grande, encuadrado a pocos píxeles por unidad, no sale con letra diminuta.
        scale = Math.Clamp(SchematicFit.DefaultZoom / _zoom, scale, 4);
        Root.UpdateLayout();
        var bitmap = new Microsoft.UI.Xaml.Media.Imaging.RenderTargetBitmap();
        await bitmap.RenderAsync(Root, (int)(ActualWidth * scale), (int)(ActualHeight * scale));
        var pixels = await bitmap.GetPixelsAsync();
        using var reader = Windows.Storage.Streams.DataReader.FromBuffer(pixels);
        byte[] bgra = new byte[pixels.Length];
        reader.ReadBytes(bgra);
        // Se recorta al circuito con una unidad de margen: un esquema pequeño no sale perdido en medio del lienzo.
        double k = bitmap.PixelWidth / ActualWidth;
        Point a = ToPx(new Point2(_content.MinX - 1, _content.MinY - 1)), b = ToPx(new Point2(_content.MaxX + 1, _content.MaxY + 1));
        int x0 = Math.Clamp((int)(a.X * k), 0, bitmap.PixelWidth - 1), y0 = Math.Clamp((int)(a.Y * k), 0, bitmap.PixelHeight - 1);
        int width = Math.Clamp((int)(b.X * k), x0 + 1, bitmap.PixelWidth) - x0, height = Math.Clamp((int)(b.Y * k), y0 + 1, bitmap.PixelHeight) - y0;
        byte[] cropped = new byte[width * height * 4];
        for (int y = 0; y < height; y++) Array.Copy(bgra, ((y0 + y) * bitmap.PixelWidth + x0) * 4, cropped, y * width * 4, width * 4);
        (_zoom, _pan) = (zoom, pan);
        Redraw();
        return await PngImage.EncodeAsync(cropped, width, height, Windows.Graphics.Imaging.BitmapAlphaMode.Premultiplied);
    }

    public void Redraw()
    {
        if (Visibility != Visibility.Visible) return;
        Surface.Children.Clear();
        _liveLayer = null;
        if (_session is null) return;
        _liveLayer = new XamlCanvas();
        XamlCanvas.SetZIndex(_liveLayer, 1);
        Surface.Children.Add(_liveLayer);
        _liveDrawn = Environment.TickCount64;
        var views = _session.Views;
        bool presentation = _services?.Settings.Current.Presentation == true;
        _strokeScale = presentation ? 2 : 1;
        _textExtra = presentation ? 2 : 0;
        var guideBrush = ThemeResources.Brush("GuideMarkerBrush");
        var ink = ThemeResources.Brush("TextBrush");
        var accent = ThemeResources.Brush("SelectionBrush");
        var pinBrush = ThemeResources.Brush("SchematicPinBrush");
        var wireBrush = ThemeResources.Brush("SchematicWireBrush");
        var netBrush = ThemeResources.Brush("NetHighlightBrush");
        double micro = ThemeResources.Size("MicroFontSize"), caption = ThemeResources.Size("CaptionFontSize"), body = ThemeResources.Size("BodyFontSize");
        var selection = _session.Selection;
        var settings = _services?.Settings.Current;
        bool showLabels = settings?.LayerVisible(AppSettings.LayerLabels) != false;
        bool showWires = settings?.LayerVisible(AppSettings.LayerWires) != false;
        bool showWarnings = settings?.LayerVisible(AppSettings.LayerWarnings) != false;
        bool showGuide = settings?.LayerVisible(AppSettings.LayerGuide) != false;
        bool showLive = settings?.LayerVisible(AppSettings.LayerLive) != false;
        var net = _services?.Session.HighlightedNet() ?? new HashSet<PinRef>();
        var logical = views.Circuit.Wires.ToDictionary(w => w.Id, w => w.A);
        // El esquema tal como queda con el arrastre en curso; lo mismo que exporta el SVG (símbolos, masas y alimentaciones, uniones, etiquetas de red) más, con la simulación, tensiones y corrientes.
        var preview = _session.Preview();
        foreach (var item in SchematicDrawing.Build(views.Circuit, preview, views.Catalog, showLive ? _services?.Session.Live.Snapshot : null))
        {
            bool selected = item.Owner is { } owner && selection.Contains(owner);
            switch (item)
            {
                case DrawLine { Ink: Ink.Wire } l:
                    if (!showWires) break;
                    bool chosen = l.Owner == _session.SelectedWire;
                    // El cable seleccionado va en acento y los demás de su red en NetHighlight, igual que sus tubos en el 3D.
                    bool highlighted = !chosen && l.Owner is { } id && logical.TryGetValue(id, out var pin) && net.Contains(pin);
                    var compared = Diff is { } diff && l.Owner is { } compareWire && diff.Marks.TryGetValue(compareWire, out var mark)
                        ? ThemeResources.Brush(mark == Unicomp.Core.Collab.ChangeKind.Added ? "BandGreenBrush" : mark == Unicomp.Core.Collab.ChangeKind.Removed ? "WarningErrorBrush" : "WarningBrush") : null;
                    AddLine(ToPx(l.A), ToPx(l.B), chosen ? accent : compared ?? (highlighted ? netBrush : wireBrush), highlighted || compared is not null ? 3 : 2);
                    break;
                case DrawLine l:
                    if (l.Ink == Ink.Flag && !showWires) break;
                    // El símbolo de masa o alimentación elegido se ve en acento: es lo que Supr va a soltar.
                    bool port = l.Pin is not null && _session.SelectedPort is { } sp && sp.Component == l.Owner && sp.Pin == l.Pin;
                    bool highlightedPin = l.Owner is { } component && l.Pin is { } pinName && net.Contains(new PinRef(component, pinName));
                    AddLine(ToPx(l.A), ToPx(l.B), l.Ink == Ink.Flag || highlightedPin ? netBrush : selected || port ? accent : ink, highlightedPin ? 3 : 1.5);
                    break;
                case DrawDot { Ink: Ink.Junction } d:
                    if (showWires) AddDot(ToPx(d.At), 7, wireBrush);
                    break;
                case DrawDot d:
                    var e = ToPx(d.At);
                    bool highlightedDot = d.Owner is { } pinOwner && d.Pin is { } dotPin && net.Contains(new PinRef(pinOwner, dotPin));
                    AddDot(e, highlightedDot ? 10 : 6, highlightedDot ? netBrush : pinBrush);
                    if (showGuide && d.Owner is not null && d.Pin is not null && HighlightPins.Contains(new PinRef(d.Owner, d.Pin)))
                    {
                        var ring = new Ellipse { Width = 14, Height = 14, Stroke = guideBrush, StrokeThickness = 2 };
                        XamlCanvas.SetLeft(ring, e.X - 7);
                        XamlCanvas.SetTop(ring, e.Y - 7);
                        Surface.Children.Add(ring);
                    }
                    break;
                case DrawText { Ink: Ink.Live } t:
                    AddLiveText(t);
                    break;
                case DrawText t:
                    if ((t.Ink is Ink.Reference or Ink.Value && !showLabels) || (t.Ink == Ink.Flag && !showWires)) break;
                    var (size, brush) = t.Ink switch
                    {
                        Ink.Reference => (body, selected ? accent : ink),
                        Ink.Value or Ink.PortLabel => (caption, ink),
                        Ink.Flag => (caption, netBrush),
                        _ => (micro, ink),
                    };
                    size = SchematicFit.TextSize(size + _textExtra, _zoom);
                    if (t.Ink == Ink.PinLabel && size < SchematicFit.MinReadableText) break;
                    AddText(Surface, ToPx(t.At), t.Text, size, brush, Align(t), bold: t.Ink == Ink.Reference);
                    break;
            }
        }
        if (showWarnings && Warned.Count > 0)
        {
            var nets = new SchematicNets(views.Circuit, views.Catalog);
            foreach (var s in preview.Symbols.Where(s => Warned.Contains(s.Reference)))
            {
                var (min, max) = nets.Shape(s).Bounds(s);
                var (a, b) = (ToPx(min), ToPx(max));
                var box = new Rectangle { Width = b.X - a.X + 8, Height = b.Y - a.Y + 8, Stroke = ThemeResources.Brush("WarningErrorBrush"), StrokeThickness = 1.5 };
                XamlCanvas.SetLeft(box, a.X - 4);
                XamlCanvas.SetTop(box, a.Y - 4);
                Surface.Children.Add(box);
            }
        }
        DrawTeam(views, preview);
        // Conexiones del montaje sin cable dibujado (ratsnest): recta discontinua de pin a pin.
        foreach (var w in showWires ? views.PendingConnections() : [])
        {
            var (a, b) = (ToPx(_session.PinEnd(w.A)), ToPx(_session.PinEnd(w.B)));
            Surface.Children.Add(new Line { X1 = a.X, Y1 = a.Y, X2 = b.X, Y2 = b.Y, Stroke = net.Contains(w.A) ? netBrush : wireBrush, StrokeThickness = _strokeScale, StrokeDashArray = new DoubleCollection { 4, 3 } });
        }
        // Los vértices interiores del cable seleccionado se pueden arrastrar.
        if (showWires && preview.Wires.FirstOrDefault(w => w.WireId == _session.SelectedWire) is { } wire)
            for (var i = 1; i < wire.Points.Count - 1; i++)
            {
                var v = ToPx(wire.Points[i]);
                var handle = new Rectangle { Width = 7, Height = 7, Fill = accent };
                XamlCanvas.SetLeft(handle, v.X - 3.5);
                XamlCanvas.SetTop(handle, v.Y - 3.5);
                Surface.Children.Add(handle);
            }
        // Puntas del multímetro puestas sobre un pin (desde aquí o desde el 3D).
        if (_services?.Session is { Mode: EditorMode.Measure } measuring)
            foreach (var (probe, key, sign) in new[] { (measuring.ProbeA, "ProbePlusBrush", "+"), (measuring.ProbeB, "ProbeMinusBrush", "−") })
            {
                if (probe?.Pin is not { } probed || views.Schematic.SymbolOf(probed.Component) is null) continue;
                var at = ToPx(_session.PinEnd(probed));
                var ring = new Ellipse { Width = 16, Height = 16, Stroke = ThemeResources.Brush(key), StrokeThickness = 3 };
                XamlCanvas.SetLeft(ring, at.X - 8);
                XamlCanvas.SetTop(ring, at.Y - 8);
                Surface.Children.Add(ring);
                AddText(Surface, new Point(at.X + 14, at.Y - 10), sign, body + _textExtra, accent, TextAlignment.Left, bold: true);
            }
        // Puntas del osciloscopio: anillo y «CH1» en el color de su canal, también fuera del modo Medir (siguen grabando).
        if (_services?.Session is { } scoped)
            for (int ch = 0; ch < scoped.ScopeProbes.Length; ch++)
            {
                if (scoped.ScopeProbes[ch]?.Pin is not { } probed || views.Schematic.SymbolOf(probed.Component) is null) continue;
                var at = ToPx(_session.PinEnd(probed));
                var brush = ThemeResources.Brush($"Scope{ch + 1}Brush");
                var ring = new Ellipse { Width = 20, Height = 20, Stroke = brush, StrokeThickness = 3 };
                XamlCanvas.SetLeft(ring, at.X - 10);
                XamlCanvas.SetTop(ring, at.Y - 10);
                Surface.Children.Add(ring);
                AddText(Surface, new Point(at.X + 14, at.Y + 4), $"CH{ch + 1}", body + _textExtra, brush, TextAlignment.Left, bold: true);
            }
        if (_session.Drag == SchematicDrag.Wire && _session.WireFrom is { } from && views.Schematic.SymbolOf(from.Component) is not null)
            AddLine(ToPx(_session.PinEnd(from)), ToPx(_session.Cursor), accent, 1.5);
        if (_session.Rectangle is { } rect)
        {
            var (a, b) = (ToPx(rect.Min), ToPx(rect.Max));
            var box = new Rectangle { Width = b.X - a.X, Height = b.Y - a.Y, Stroke = accent, StrokeThickness = 1, StrokeDashArray = new DoubleCollection { 3, 3 } };
            XamlCanvas.SetLeft(box, a.X);
            XamlCanvas.SetTop(box, a.Y);
            Surface.Children.Add(box);
        }
    }

    private void AddDot(Point at, double size, Brush fill)
    {
        var dot = new Ellipse { Width = size, Height = size, Fill = fill };
        XamlCanvas.SetLeft(dot, at.X - size / 2);
        XamlCanvas.SetTop(dot, at.Y - size / 2);
        Surface.Children.Add(dot);
    }

    private void AddLine(Point a, Point b, Brush stroke, double width) =>
        Surface.Children.Add(new Line { X1 = a.X, Y1 = a.Y, X2 = b.X, Y2 = b.Y, Stroke = stroke, StrokeThickness = width * _strokeScale, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round });

    /// <summary>Texto con la línea base en <paramref name="at"/>, como lo coloca el esquema (y el SVG).</summary>
    private static void AddText(Panel layer, Point at, string text, double size, Brush brush, TextAlignment align, bool bold = false)
    {
        // Recortado a la línea base, el alto medido es justo lo que hay sobre ella, sea cual sea la fuente.
        var block = new TextBlock { Text = text, FontSize = size, Foreground = brush, FontWeight = bold ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal, Width = 160, TextAlignment = align, TextLineBounds = TextLineBounds.TrimToBaseline };
        XamlCanvas.SetLeft(block, align switch { TextAlignment.Left => at.X, TextAlignment.Right => at.X - 160, _ => at.X - 80 });
        layer.Children.Add(block);
        block.Measure(new Size(160, double.PositiveInfinity));
        XamlCanvas.SetTop(block, at.Y - block.DesiredSize.Height);
    }

    private Point ToPx(Point2 p) => new(p.X * _zoom + _pan.X, p.Y * _zoom + _pan.Y);

    private Point2 ToGrid(Point px) => new((float)((px.X - _pan.X) / _zoom), (float)((px.Y - _pan.Y) / _zoom));

    /// <summary>
    /// Modo caos: pulsar en el primer punto, pasar por los demás y soltar (o un clic derecho en el último), por el mismo camino que
    /// los manejadores del ratón, que no se pueden llamar sin un evento de puntero de verdad.
    /// </summary>
    internal bool ChaosDrag(IReadOnlyList<Point> path, bool right, bool ctrl)
    {
        if (_session is null || path.Count == 0) return false;
        if (_session.EditingReference is not null) CommitValue();
        _lastPointer = path[^1];
        if (right)
        {
            _session.Select(ToGrid(path[^1]));
            Changed();
            _services!.Shell.ShowContextMenu(_session.SelectedWire is not null ? ContextTarget.Wire : _session.SelectedReference is not null ? ContextTarget.Component : ContextTarget.Empty, Root, path[^1]);
            return true;
        }

        _pressRevision = _services!.Session.Revision;
        if (_session.Press(ToGrid(path[0]), ctrl) is { } pressed) Status(pressed);
        for (int i = 1; i < path.Count; i++) _session.Move(ToGrid(path[i]));
        var version = (_session.Views.ElectricalVersion, _session.Views.VisualVersion);
        if (_session.Release(ToGrid(path[^1])) is { } status) Status(status);
        if ((_session.Views.ElectricalVersion, _session.Views.VisualVersion) != version || _services.Session.Revision != _pressRevision) Changed();
        Redraw();
        return true;
    }

    private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (_session?.EditingReference is not null)
        {
            // Un clic dentro del cuadro del valor es suyo; fuera, se da por terminado.
            var inBox = e.GetCurrentPoint(ValueBox).Position;
            if (inBox.X >= 0 && inBox.Y >= 0 && inBox.X <= ValueBox.ActualWidth && inBox.Y <= ValueBox.ActualHeight) return;
            CommitValue();
        }
        Focus(FocusState.Programmatic);
        var point = e.GetCurrentPoint(Root);
        _lastPointer = point.Position;
        Root.CapturePointer(e.Pointer);
        if (_session is null) return;
        _panning = point.Properties.IsMiddleButtonPressed || (HandMode && point.Properties.IsLeftButtonPressed);
        _pressRevision = _services!.Session.Revision;
        if (_panning || !point.Properties.IsLeftButtonPressed) return;
        if (_session.Press(ToGrid(point.Position), e.KeyModifiers.HasFlag(Windows.System.VirtualKeyModifiers.Control)) is { } status) Status(status);
        Redraw();
    }

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        var position = e.GetCurrentPoint(Root).Position;
        var delta = new Point(position.X - _lastPointer.X, position.Y - _lastPointer.Y);
        _lastPointer = position;
        if (_panning) _pan = new Point(_pan.X + delta.X, _pan.Y + delta.Y);
        else if (_session is null || !_session.Move(ToGrid(position))) return;
        Redraw();
    }

    private void OnPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        Root.ReleasePointerCapture(e.Pointer);
        if (_panning) { _panning = false; return; }
        if (_session is null) return;
        var point = e.GetCurrentPoint(Root);
        if (point.Properties.PointerUpdateKind == PointerUpdateKind.RightButtonReleased)
        {
            // Clic derecho: selecciona lo que haya debajo y abre su menú (los mismos ids que el teclado); el 3D tiñe la red del cable elegido.
            _session.Select(ToGrid(point.Position));
            Changed();
            _services!.Shell.ShowContextMenu(_session.SelectedWire is not null ? ContextTarget.Wire : _session.SelectedReference is not null ? ContextTarget.Component : ContextTarget.Empty, Root, point.Position);
            return;
        }
        var version = (_session.Views.ElectricalVersion, _session.Views.VisualVersion);
        if (_session.Release(ToGrid(point.Position)) is { } status) Status(status);
        // Cambió el montaje, o solo el cable elegido (desde Press): las dos vistas se repintan.
        if ((_session.Views.ElectricalVersion, _session.Views.VisualVersion) != version || _services!.Session.Revision != _pressRevision) Changed();
        Redraw();
    }

    private void OnPointerWheel(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(Root);
        ZoomAt(point.Position, MathF.Pow(1.1f, point.Properties.MouseWheelDelta / 120f));
    }

    public float Zoom => _zoom;

    /// <summary>+/− del teclado: pasos de rueda (10 %) sobre el centro del visor.</summary>
    public void ZoomBy(float steps) => ZoomAt(new Point(ActualWidth / 2, ActualHeight / 2), MathF.Pow(1.1f, steps));

    /// <summary>Ctrl+0: vuelve al zoom de fábrica (100 %) sin mover el centro del visor.</summary>
    public void ZoomDefault() => ZoomAt(new Point(ActualWidth / 2, ActualHeight / 2), SchematicFit.DefaultZoom / _zoom);

    private void ZoomAt(Point at, float factor)
    {
        _fitPending = false;
        (_zoom, float panX, float panY) = SchematicFit.ZoomAt(_zoom, (float)_pan.X, (float)_pan.Y, factor, (float)at.X, (float)at.Y);
        _pan = new Point(panX, panY);
        Redraw();
    }

    /// <summary>Doble clic en un símbolo: cuadro de texto sobre su valor.</summary>
    private void OnDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (_session is null || _session.BeginEditValue(ToGrid(e.GetPosition(Root))) is not { } text) return;
        var views = _session.Views;
        var reference = _session.EditingReference!;
        var at = ToPx(_session.LabelPosition(views.Schematic.SymbolOf(reference)!));
        ValueBox.Text = text;
        ValueBox.Margin = new Thickness(Math.Max(0, at.X - 45), Math.Max(0, at.Y + 4), 0, 0);
        ValueBox.Visibility = Visibility.Visible;
        ValueBox.Focus(FocusState.Programmatic);
        ValueBox.SelectAll();
        Status($"Valor de {reference}: escribe 4.7k, 100n, 12… y pulsa Intro (Esc cancela).");
    }

    private void OnValueKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Enter) { CommitValue(); e.Handled = true; }
    }

    /// <summary>Esc llega por el router como <c>mode.cancel</c>: cierra el cuadro del valor sin aplicarlo.</summary>
    public void CancelEditing()
    {
        if (_session?.EditingReference is null) return;
        _session.CancelEditValue();
        ValueBox.Visibility = Visibility.Collapsed;
        Focus(FocusState.Programmatic);
    }

    private void OnValueLostFocus(object sender, RoutedEventArgs e) => CommitValue();

    private void CommitValue()
    {
        ValueBox.Visibility = Visibility.Collapsed;
        if (_session is null || _session.EditingReference is null) return;
        var version = (_session.Views.ElectricalVersion, _session.Views.VisualVersion);
        if (_session.CommitValue(ValueBox.Text) is { } status) Status(status);
        if ((_session.Views.ElectricalVersion, _session.Views.VisualVersion) != version) Changed();
        Focus(FocusState.Programmatic);
    }
}
