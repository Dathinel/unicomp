using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Unicomp.Core.Circuit;
using Unicomp.Core.Geometry;
using Unicomp.Core.Schematic;
using Unicomp.Core.Sync;
using Windows.Foundation;

namespace Unicomp.App;

/// <summary>Pinta el Schematic de un CircuitViews y traduce el ratón y el teclado a ediciones de CircuitViews (D-001).</summary>
internal sealed partial class SchematicView : UserControl
{
    private enum Drag { None, Pan, Symbol, Wire, Vertex }

    private const float PinRadius = 0.35f;
    private CircuitViews? _views;
    private float _zoom = 24;
    private Point _pan = new(60, 60);
    private Drag _drag;
    private Point _lastPointer;
    private string? _dragReference;
    private Point2 _grab;
    private Point2 _dragOffset;
    private PinRef? _wireFrom;
    private Point2 _cursor;
    private string? _selectedReference;
    private string? _selectedWire;
    private int _dragVertex;
    private string? _editingReference;

    public SchematicView()
    {
        InitializeComponent();
    }

    /// <summary>Referencias con aviso: su símbolo lleva borde rojo.</summary>
    public HashSet<string> Warned { get; set; } = [];

    public event Action<string>? Status;

    /// <summary>Se editó el CircuitViews desde aquí: la ventana avisa al editor 3D.</summary>
    public event Action? Changed;

    public CircuitViews? Views
    {
        get => _views;
        set
        {
            _views = value;
            Redraw();
        }
    }

    /// <summary>Pines que la guía pide conectar: se rodean en magenta.</summary>
    public IReadOnlyList<PinRef> HighlightPins { get; set; } = [];

    public void Redraw()
    {
        Surface.Children.Clear();
        if (_views is null) return;
        var guideBrush = new SolidColorBrush(Microsoft.UI.Colors.Magenta);
        var ink = Brush("TextFillColorPrimaryBrush");
        var accent = Brush("AccentFillColorDefaultBrush");
        var pinBrush = new SolidColorBrush(Microsoft.UI.Colors.DodgerBlue);
        var wireBrush = new SolidColorBrush(Microsoft.UI.Colors.Firebrick);
        foreach (var s in _views.Schematic.Symbols)
        {
            var c = _views.Circuit.Component(s.Reference);
            var def = _views.Catalog.Get(c.DefinitionId);
            var shape = SymbolShapes.Of(def);
            var placed = Placed(s);
            var stroke = s.Reference == _selectedReference ? accent : ink;
            foreach (var l in shape.Lines) AddLine(ToPx(placed.ToWorld(l.A)), ToPx(placed.ToWorld(l.B)), stroke, 1.5);
            if (Warned.Contains(s.Reference))
            {
                var (min, max) = shape.Bounds(placed);
                var (a, b) = (ToPx(min), ToPx(max));
                var box = new Rectangle { Width = b.X - a.X + 8, Height = b.Y - a.Y + 8, Stroke = new SolidColorBrush(Microsoft.UI.Colors.Red), StrokeThickness = 1.5 };
                Canvas.SetLeft(box, a.X - 4);
                Canvas.SetTop(box, a.Y - 4);
                Surface.Children.Add(box);
            }
            foreach (var p in shape.Pins)
            {
                var end = placed.ToWorld(p.End);
                var e = ToPx(end);
                var dot = new Ellipse { Width = 6, Height = 6, Fill = pinBrush };
                Canvas.SetLeft(dot, e.X - 3);
                Canvas.SetTop(dot, e.Y - 3);
                Surface.Children.Add(dot);
                if (HighlightPins.Contains(new PinRef(s.Reference, p.Name)))
                {
                    var ring = new Ellipse { Width = 14, Height = 14, Stroke = guideBrush, StrokeThickness = 2 };
                    Canvas.SetLeft(ring, e.X - 7);
                    Canvas.SetTop(ring, e.Y - 7);
                    Surface.Children.Add(ring);
                }
                if (p.Label is not null)
                {
                    var left = end.X < placed.Position.X;
                    AddText(ToPx(new Point2(end.X + (left ? 0.6f : -0.6f), end.Y)), p.Label, 9, ink, left ? TextAlignment.Left : TextAlignment.Right);
                }
            }
            var label = ToPx(placed.ToWorld(shape.LabelAnchor));
            var align = def.Symbol.Kind == Core.Catalog.SymbolKind.Source ? TextAlignment.Left : TextAlignment.Center;
            AddText(label, s.Reference, 12, stroke, align, bold: true);
            var value = SymbolShapes.ValueText(def, c.Value);
            if (value.Length > 0) AddText(new Point(label.X, label.Y + 14), value, 11, ink, align);
        }
        foreach (var w in _views.Schematic.Wires)
        {
            var line = new Polyline { Stroke = w.WireId == _selectedWire ? accent : wireBrush, StrokeThickness = 2 };
            for (var i = 0; i < w.Points.Count; i++) line.Points.Add(ToPx(_drag == Drag.Vertex && w.WireId == _selectedWire && i == _dragVertex ? _cursor : w.Points[i]));
            Surface.Children.Add(line);
            if (w.WireId != _selectedWire) continue;
            // Los vértices interiores del cable seleccionado se pueden arrastrar.
            for (var i = 1; i < w.Points.Count - 1; i++)
            {
                var v = ToPx(w.Points[i]);
                var handle = new Rectangle { Width = 7, Height = 7, Fill = accent };
                Canvas.SetLeft(handle, v.X - 3.5);
                Canvas.SetTop(handle, v.Y - 3.5);
                Surface.Children.Add(handle);
            }
        }
        if (_drag == Drag.Wire && _wireFrom is { } from)
            AddLine(ToPx(PinEnd(from)), ToPx(_cursor), accent, 1.5);
    }

    /// <summary>R: gira el símbolo seleccionado un cuarto de vuelta.</summary>
    public void RotateSelected()
    {
        if (_views is null || _selectedReference is not { } reference) return;
        _views.RotateSymbol(reference);
        Changed?.Invoke();
    }

    /// <summary>V: voltea el símbolo seleccionado.</summary>
    public void FlipSelected()
    {
        if (_views is null || _selectedReference is not { } reference) return;
        _views.FlipSymbol(reference);
        Changed?.Invoke();
    }

    private static Brush Brush(string key) => (Brush)Application.Current.Resources[key];

    private void AddLine(Point a, Point b, Brush stroke, double width) =>
        Surface.Children.Add(new Line { X1 = a.X, Y1 = a.Y, X2 = b.X, Y2 = b.Y, Stroke = stroke, StrokeThickness = width, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round });

    private void AddText(Point at, string text, double size, Brush brush, TextAlignment align, bool bold = false)
    {
        var block = new TextBlock { Text = text, FontSize = size, Foreground = brush, FontWeight = bold ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal, Width = 160, TextAlignment = align };
        Canvas.SetLeft(block, align switch { TextAlignment.Left => at.X, TextAlignment.Right => at.X - 160, _ => at.X - 80 });
        Canvas.SetTop(block, at.Y - size * 0.7);
        Surface.Children.Add(block);
    }

    // El símbolo arrastrado se pinta desplazado sin tocar el modelo hasta soltar: así deshacer es un solo paso.
    private SymbolPlacement Placed(SymbolPlacement s) =>
        s.Reference == _dragReference ? s with { Position = new Point2(s.Position.X + _dragOffset.X, s.Position.Y + _dragOffset.Y) } : s;

    private Point ToPx(Point2 p) => new(p.X * _zoom + _pan.X, p.Y * _zoom + _pan.Y);

    private Point2 ToGrid(Point px) => new((float)((px.X - _pan.X) / _zoom), (float)((px.Y - _pan.Y) / _zoom));

    private Point2 PinEnd(PinRef pin) => AutoLayoutSchematic.PinPosition(pin, _views!.Circuit, _views.Schematic, _views.Catalog);

    private PinRef? PinAt(Point2 g)
    {
        foreach (var s in _views!.Schematic.Symbols)
        {
            var def = _views.Catalog.Get(_views.Circuit.Component(s.Reference).DefinitionId);
            foreach (var p in SymbolShapes.Of(def).Pins)
            {
                var end = s.ToWorld(p.End);
                var (dx, dy) = (end.X - g.X, end.Y - g.Y);
                if (dx * dx + dy * dy <= PinRadius * PinRadius) return new PinRef(s.Reference, p.Name);
            }
        }
        return null;
    }

    private string? SymbolAt(Point2 g)
    {
        foreach (var s in _views!.Schematic.Symbols)
        {
            var (min, max) = SymbolShapes.Of(_views.Catalog.Get(_views.Circuit.Component(s.Reference).DefinitionId)).Bounds(s);
            if (g.X >= min.X && g.X <= max.X && g.Y >= min.Y && g.Y <= max.Y) return s.Reference;
        }
        return null;
    }

    /// <summary>Vértice interior del cable seleccionado bajo el cursor, o -1.</summary>
    private int VertexAt(Point2 g)
    {
        var w = _views!.Schematic.Wires.FirstOrDefault(w => w.WireId == _selectedWire);
        if (w is null) return -1;
        for (var i = 1; i < w.Points.Count - 1; i++)
        {
            var (dx, dy) = (w.Points[i].X - g.X, w.Points[i].Y - g.Y);
            if (dx * dx + dy * dy <= PinRadius * PinRadius) return i;
        }
        return -1;
    }

    private string? WireAt(Point2 g)
    {
        foreach (var w in _views!.Schematic.Wires)
            for (var i = 1; i < w.Points.Count; i++)
                if (DistanceToSegment(g, w.Points[i - 1], w.Points[i]) < 0.3f) return w.WireId;
        return null;
    }

    private static float DistanceToSegment(Point2 p, Point2 a, Point2 b)
    {
        var (abx, aby) = (b.X - a.X, b.Y - a.Y);
        var len2 = abx * abx + aby * aby;
        var t = len2 == 0 ? 0 : Math.Clamp(((p.X - a.X) * abx + (p.Y - a.Y) * aby) / len2, 0, 1);
        var (dx, dy) = (a.X + t * abx - p.X, a.Y + t * aby - p.Y);
        return MathF.Sqrt(dx * dx + dy * dy);
    }

    private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (_editingReference is not null)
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
        if (_views is null) return;
        if (point.Properties.IsMiddleButtonPressed)
        {
            _drag = Drag.Pan;
            return;
        }
        if (!point.Properties.IsLeftButtonPressed) return;
        var g = ToGrid(point.Position);
        _cursor = g;
        if (VertexAt(g) is var vertex && vertex >= 0)
        {
            _dragVertex = vertex;
            _drag = Drag.Vertex;
        }
        else if (PinAt(g) is { } pin)
        {
            _wireFrom = pin;
            _drag = Drag.Wire;
            Status?.Invoke($"Cable desde {pin}: suelta sobre otro pin.");
        }
        else if (SymbolAt(g) is { } reference)
        {
            (_selectedReference, _selectedWire) = (reference, null);
            var position = _views.Schematic.SymbolOf(reference)!.Position;
            (_dragReference, _dragOffset, _grab) = (reference, default, new Point2(g.X - position.X, g.Y - position.Y));
            _drag = Drag.Symbol;
        }
        else
        {
            (_selectedReference, _selectedWire) = (null, WireAt(g));
            _drag = Drag.None;
        }
        Redraw();
    }

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        var position = e.GetCurrentPoint(Root).Position;
        var delta = new Point(position.X - _lastPointer.X, position.Y - _lastPointer.Y);
        _lastPointer = position;
        switch (_drag)
        {
            case Drag.Pan:
                _pan = new Point(_pan.X + delta.X, _pan.Y + delta.Y);
                break;
            case Drag.Symbol:
                var g = ToGrid(position);
                var start = _views!.Schematic.SymbolOf(_dragReference!)!.Position;
                _dragOffset = new Point2(MathF.Round(g.X - start.X - _grab.X), MathF.Round(g.Y - start.Y - _grab.Y));
                break;
            case Drag.Wire:
                _cursor = ToGrid(position);
                break;
            case Drag.Vertex:
                var v = ToGrid(position);
                _cursor = new Point2(MathF.Round(v.X), MathF.Round(v.Y));
                break;
            default:
                return;
        }
        Redraw();
    }

    private void OnPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        Root.ReleasePointerCapture(e.Pointer);
        var drag = _drag;
        _drag = Drag.None;
        if (_views is null) return;
        if (drag == Drag.Symbol && _dragReference is { } reference)
        {
            var s = _views.Schematic.SymbolOf(reference)!;
            if (_dragOffset != default)
            {
                _views.MoveSymbol(reference, new Point2(s.Position.X + _dragOffset.X, s.Position.Y + _dragOffset.Y));
                Changed?.Invoke();
            }
            _dragReference = null;
        }
        else if (drag == Drag.Vertex && _selectedWire is { } wireId)
        {
            var w = _views.Schematic.Wires.FirstOrDefault(x => x.WireId == wireId);
            if (w is not null && _dragVertex < w.Points.Count - 1 && w.Points[_dragVertex] != _cursor)
            {
                _views.MoveWireVertex(wireId, _dragVertex, _cursor);
                Changed?.Invoke();
            }
        }
        else if (drag == Drag.Wire && _wireFrom is { } from)
        {
            var to = PinAt(ToGrid(e.GetCurrentPoint(Root).Position));
            _wireFrom = null;
            if (to is { } b && b != from)
            {
                var wire = _views.Connect(from, b);
                Changed?.Invoke();
                Status?.Invoke($"Cable {wire.Id}: {from} → {b} (en el 3D se tiende solo).");
            }
        }
        Redraw();
    }

    private void OnPointerWheel(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(Root);
        var factor = MathF.Pow(1.1f, point.Properties.MouseWheelDelta / 120f);
        var zoom = Math.Clamp(_zoom * factor, 6, 120);
        var k = zoom / _zoom;
        _pan = new Point(point.Position.X - (point.Position.X - _pan.X) * k, point.Position.Y - (point.Position.Y - _pan.Y) * k);
        _zoom = zoom;
        Redraw();
    }

    /// <summary>Doble clic en un símbolo: cuadro de texto sobre su valor.</summary>
    private void OnDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (_views is null || SymbolAt(ToGrid(e.GetPosition(Root))) is not { } reference) return;
        var c = _views.Circuit.Component(reference);
        var def = _views.Catalog.Get(c.DefinitionId);
        var at = ToPx(_views.Schematic.SymbolOf(reference)!.ToWorld(SymbolShapes.Of(def).LabelAnchor));
        _editingReference = reference;
        ValueBox.Text = SymbolShapes.ValueText(def, c.Value);
        ValueBox.Margin = new Thickness(Math.Max(0, at.X - 45), Math.Max(0, at.Y + 4), 0, 0);
        ValueBox.Visibility = Visibility.Visible;
        ValueBox.Focus(FocusState.Programmatic);
        ValueBox.SelectAll();
        Status?.Invoke($"Valor de {reference}: escribe 4.7k, 100n, 12… y pulsa Intro (Esc cancela).");
    }

    private void OnValueKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Enter) { CommitValue(); e.Handled = true; }
        else if (e.Key == Windows.System.VirtualKey.Escape) { _editingReference = null; ValueBox.Visibility = Visibility.Collapsed; Focus(FocusState.Programmatic); e.Handled = true; }
    }

    private void OnValueLostFocus(object sender, RoutedEventArgs e) => CommitValue();

    private void CommitValue()
    {
        ValueBox.Visibility = Visibility.Collapsed;
        if (_views is null || _editingReference is not { } reference) return;
        _editingReference = null;
        var value = SymbolShapes.ParseValue(ValueBox.Text);
        if (value is null) { Status?.Invoke($"«{ValueBox.Text}» no es un valor; se deja el de antes."); return; }
        _views.SetValue(reference, value);
        Changed?.Invoke();
        Status?.Invoke($"{reference} = {SymbolShapes.ValueText(_views.Catalog.Get(_views.Circuit.Component(reference).DefinitionId), value)}.");
        Focus(FocusState.Programmatic);
    }

    /// <summary>Supr: borra el símbolo o el cable seleccionado. Devuelve si había algo que borrar.</summary>
    public bool DeleteSelected()
    {
        if (_views is null) return false;
        if (_selectedReference is { } reference) _views.RemoveComponent(reference);
        else if (_selectedWire is { } wire) _views.Disconnect(wire);
        else return false;
        (_selectedReference, _selectedWire) = (null, null);
        Changed?.Invoke();
        return true;
    }
}
