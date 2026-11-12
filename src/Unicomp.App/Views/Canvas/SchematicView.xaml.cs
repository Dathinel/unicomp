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
        foreach (var s in views.Schematic.Symbols)
        {
            var (a, b) = SymbolShapes.Of(views.Catalog.Get(views.Circuit.Component(s.Reference).DefinitionId)).Bounds(s);
            Include(a);
            Include(b);
        }
        foreach (var p in views.Schematic.Wires.SelectMany(w => w.Points)) Include(p);
        if (minX > maxX) (minX, minY, maxX, maxY) = (0, 0, 0, 0);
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

    public void Redraw()
    {
        if (Visibility != Visibility.Visible) return;
        Surface.Children.Clear();
        if (_session is null) return;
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
        var net = _services?.Session.HighlightedNet() ?? new HashSet<PinRef>();
        foreach (var s in views.Schematic.Symbols)
        {
            var c = views.Circuit.Component(s.Reference);
            var def = views.Catalog.Get(c.DefinitionId);
            var shape = SymbolShapes.Of(def);
            var placed = _session.Placed(s);
            var stroke = selection.Contains(s.Reference) ? accent : ink;
            foreach (var l in shape.Lines) AddLine(ToPx(placed.ToWorld(l.A)), ToPx(placed.ToWorld(l.B)), stroke, 1.5);
            if (showWarnings && Warned.Contains(s.Reference))
            {
                var (min, max) = shape.Bounds(placed);
                var (a, b) = (ToPx(min), ToPx(max));
                var box = new Rectangle { Width = b.X - a.X + 8, Height = b.Y - a.Y + 8, Stroke = ThemeResources.Brush("WarningErrorBrush"), StrokeThickness = 1.5 };
                XamlCanvas.SetLeft(box, a.X - 4);
                XamlCanvas.SetTop(box, a.Y - 4);
                Surface.Children.Add(box);
            }
            foreach (var p in shape.Pins)
            {
                var end = placed.ToWorld(p.End);
                var e = ToPx(end);
                var dot = new Ellipse { Width = 6, Height = 6, Fill = pinBrush };
                XamlCanvas.SetLeft(dot, e.X - 3);
                XamlCanvas.SetTop(dot, e.Y - 3);
                Surface.Children.Add(dot);
                if (showGuide && HighlightPins.Contains(new PinRef(s.Reference, p.Name)))
                {
                    var ring = new Ellipse { Width = 14, Height = 14, Stroke = guideBrush, StrokeThickness = 2 };
                    XamlCanvas.SetLeft(ring, e.X - 7);
                    XamlCanvas.SetTop(ring, e.Y - 7);
                    Surface.Children.Add(ring);
                }
                if (p.Label is not null)
                {
                    // El rótulo va hacia dentro del cuerpo (módulos) o hacia fuera (fuente).
                    var toRight = (end.X < placed.Position.X) != p.LabelOutside;
                    AddText(ToPx(new Point2(end.X + (toRight ? 0.6f : -0.6f), end.Y)), p.Label, micro, ink, toRight ? TextAlignment.Left : TextAlignment.Right);
                }
            }
            if (!showLabels) continue;
            var label = ToPx(_session.LabelPosition(placed, shape.LabelAnchor));
            var align = def.Symbol.Kind == Core.Catalog.SymbolKind.Source ? TextAlignment.Left : TextAlignment.Center;
            AddText(label, s.Reference, body, stroke, align, bold: true);
            var value = SymbolShapes.ValueText(def, c.Value);
            if (value.Length > 0) AddText(new Point(label.X, label.Y + 14), value, caption, ink, align);
        }
        // Conexiones del montaje sin cable dibujado (ratsnest): recta discontinua de pin a pin.
        foreach (var w in showWires ? views.PendingConnections() : [])
        {
            var (a, b) = (ToPx(_session.PinEnd(w.A)), ToPx(_session.PinEnd(w.B)));
            Surface.Children.Add(new Line { X1 = a.X, Y1 = a.Y, X2 = b.X, Y2 = b.Y, Stroke = net.Contains(w.A) ? netBrush : wireBrush, StrokeThickness = _strokeScale, StrokeDashArray = new DoubleCollection { 4, 3 } });
        }
        var logical = views.Circuit.Wires.ToDictionary(w => w.Id, w => w.A);
        foreach (var w in showWires ? views.Schematic.Wires : [])
        {
            var selected = w.WireId == _session.SelectedWire;
            // El cable seleccionado va en acento y los demás de su red en NetHighlight, igual que sus tubos en el 3D.
            var highlighted = !selected && logical.TryGetValue(w.WireId, out var pin) && net.Contains(pin);
            var line = new Polyline { Stroke = selected ? accent : highlighted ? netBrush : wireBrush, StrokeThickness = (highlighted ? 3 : 2) * _strokeScale };
            foreach (var p in _session.Points(w)) line.Points.Add(ToPx(p));
            Surface.Children.Add(line);
            if (!selected) continue;
            // Los vértices interiores del cable seleccionado se pueden arrastrar.
            for (var i = 1; i < w.Points.Count - 1; i++)
            {
                var v = ToPx(w.Points[i]);
                var handle = new Rectangle { Width = 7, Height = 7, Fill = accent };
                XamlCanvas.SetLeft(handle, v.X - 3.5);
                XamlCanvas.SetTop(handle, v.Y - 3.5);
                Surface.Children.Add(handle);
            }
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

    private void AddLine(Point a, Point b, Brush stroke, double width) =>
        Surface.Children.Add(new Line { X1 = a.X, Y1 = a.Y, X2 = b.X, Y2 = b.Y, Stroke = stroke, StrokeThickness = width * _strokeScale, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round });

    private void AddText(Point at, string text, double size, Brush brush, TextAlignment align, bool bold = false)
    {
        size += _textExtra;
        var block = new TextBlock { Text = text, FontSize = size, Foreground = brush, FontWeight = bold ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal, Width = 160, TextAlignment = align };
        XamlCanvas.SetLeft(block, align switch { TextAlignment.Left => at.X, TextAlignment.Right => at.X - 160, _ => at.X - 80 });
        XamlCanvas.SetTop(block, at.Y - size * 0.7);
        Surface.Children.Add(block);
    }

    private Point ToPx(Point2 p) => new(p.X * _zoom + _pan.X, p.Y * _zoom + _pan.Y);

    private Point2 ToGrid(Point px) => new((float)((px.X - _pan.X) / _zoom), (float)((px.Y - _pan.Y) / _zoom));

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
        _panning = point.Properties.IsMiddleButtonPressed;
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
        _panning = false;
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
        var at = ToPx(views.Schematic.SymbolOf(reference)!.LabelAt(SymbolShapes.Of(views.Catalog.Get(views.Circuit.Component(reference).DefinitionId)).LabelAnchor));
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
