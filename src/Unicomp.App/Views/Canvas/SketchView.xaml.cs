// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Unicomp.App.Shell;
using Unicomp.App.Theme;
using Unicomp.App.Views.Canvas.Logic;
using Unicomp.Core.Cad;
using Windows.Foundation;
using Windows.System;
using XamlCanvas = Microsoft.UI.Xaml.Controls.Canvas;

namespace Unicomp.App.Views.Canvas;

/// <summary>
/// Pinta el boceto activo de la <see cref="SketchSession"/> y traduce el ratón a mm; el estado de edición vive en Core.
/// Colores (diseno-cad.md §3.2): azul subdefinido, color del texto totalmente definido, rojo sobredefinido o en conflicto y
/// gris a trazos la construcción.
/// </summary>
internal sealed partial class SketchView : UserControl, IEditorView
{
    /// <summary>Radio de enganche y de elección, en píxeles.</summary>
    private const double PickPixels = 7;

    private EditorServices? _services;
    private readonly SketchViewport _view = new();
    private bool _panning;
    private bool _fitPending = true;
    private Point _lastPointer;
    private (object? Assembly, int Version, string? Sketch) _sideKey;
    private string? _editing;
    private string? _labelDrag;
    private Point _labelAt;
    // Rótulos de cota y glifos de restricción pintados en el último Redraw, para elegirlos con el ratón.
    private readonly List<(Rect Box, string Constraint, bool Dimension)> _hits = [];

    public SketchView()
    {
        InitializeComponent();
        SizeChanged += (_, _) => { if (_fitPending) Fit(); else Redraw(); };
    }

    public void Attach(EditorServices services)
    {
        _services = services;
        _fitPending = true;
        Redraw();
    }

    private SketchSession? Session => _services?.Session.Sketch;

    /// <summary>Los botones de la barra (para que la ventana les ponga la pista con su tecla).</summary>
    public IEnumerable<FrameworkElement> ToolButtons =>
        DrawTools.Children.Concat(ConstraintTools.Children).OfType<FrameworkElement>().Where(e => e.Tag is string);

    private void OnActionClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string id }) _services?.Shell.Invoke(id);
        Focus(FocusState.Programmatic);
    }

    private void OnSketchChosen(object sender, SelectionChangedEventArgs e)
    {
        if (Session is not { } s || SketchBox.SelectedIndex < 0 || SketchBox.SelectedIndex >= s.Sketches.Count) return;
        var id = s.Sketches[SketchBox.SelectedIndex].Id;
        if (id == s.Sketch?.Id) return;
        s.Activate(id);
        _fitPending = true;
        Changed();
    }

    /// <summary>Encuadra el boceto (F); vacío, el origen al centro a 4 px/mm.</summary>
    public void Fit()
    {
        if (ActualWidth <= 0 || Root.ActualWidth <= 0) { _fitPending = true; return; }
        _fitPending = false;
        _view.Fit(Bounds(), Root.ActualWidth, Root.ActualHeight);
        Redraw();
    }

    private (double MinX, double MinY, double MaxX, double MaxY)? Bounds()
    {
        if (Session?.Sketch is not { } s || s.Entities.Count == 0) return null;
        double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
        void Include(double x, double y) => (minX, minY, maxX, maxY) = (Math.Min(minX, x), Math.Min(minY, y), Math.Max(maxX, x), Math.Max(maxY, y));
        foreach (var e in s.Entities)
        {
            if (e.Kind == SketchEntityKind.Point) Include(e.X, e.Y);
            else if (e.Kind == SketchEntityKind.Circle) { var (cx, cy) = s.PointOf(e.A!); Include(cx - e.Radius, cy - e.Radius); Include(cx + e.Radius, cy + e.Radius); }
        }
        foreach (var c in s.Constraints.Where(c => c.IsDimension)) Include(c.X, c.Y);
        return (minX, minY, maxX, maxY);
    }

    public void ZoomBy(double steps) => ZoomAt(new Point(Root.ActualWidth / 2, Root.ActualHeight / 2), Math.Pow(1.1, steps));

    private void ZoomAt(Point at, double factor)
    {
        _fitPending = false;
        _view.ZoomAt(at.X, at.Y, factor);
        Redraw();
    }

    private Point Px(double x, double y) { var (px, py) = _view.ToPx(x, y); return new Point(px, py); }

    private (double X, double Y) Mm(Point p) => _view.ToMm(p.X, p.Y);

    private double Pick => PickPixels / _view.Zoom;

    private void Changed(string? hint = null) => _services?.Shell.Refresh(hint ?? Session?.Notice ?? Session?.Status);

    // --- Ratón ---

    private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (_editing is not null)
        {
            var inBox = e.GetCurrentPoint(DimensionBox).Position;
            if (inBox.X >= 0 && inBox.Y >= 0 && inBox.X <= DimensionBox.ActualWidth && inBox.Y <= DimensionBox.ActualHeight) return;
            CommitDimension();
        }
        Focus(FocusState.Programmatic);
        var point = e.GetCurrentPoint(Root);
        _lastPointer = point.Position;
        Root.CapturePointer(e.Pointer);
        if (Session is not { } s) return;
        _panning = point.Properties.IsMiddleButtonPressed;
        if (_panning) return;
        if (point.Properties.IsRightButtonPressed)
        {
            // Clic derecho termina la polilínea o el trazo en curso, como en los CAD comerciales.
            s.Cancel();
            Changed();
            return;
        }
        if (!point.Properties.IsLeftButtonPressed) return;
        bool ctrl = e.KeyModifiers.HasFlag(VirtualKeyModifiers.Control), shift = e.KeyModifiers.HasFlag(VirtualKeyModifiers.Shift);
        if (s.Tool == SketchTool.Select && HitConstraint(point.Position) is { } hit)
        {
            if (ctrl || shift)
            {
                var list = s.Selection.ToList();
                if (!list.Remove(hit.Constraint)) list.Add(hit.Constraint);
                s.SelectOnly([.. list]);
            }
            else s.SelectOnly(hit.Constraint);
            if (hit.Dimension) { _labelDrag = hit.Constraint; _labelAt = point.Position; }
            Changed();
            return;
        }
        var (x, y) = Mm(point.Position);
        s.Press(x, y, Pick, noInference: ctrl, extend: ctrl || shift);
        if (s.EditingDimension is { } dim) { s.EditingDimension = null; BeginEdit(dim); }
        Changed();
    }

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(Root);
        var position = point.Position;
        var delta = new Point(position.X - _lastPointer.X, position.Y - _lastPointer.Y);
        _lastPointer = position;
        if (Session is not { } s) return;
        var (x, y) = Mm(position);
        _services?.Shell.ShowHole($"x {Format(x)} · y {Format(y)} mm");
        if (_panning) { _view.Pan(delta.X, delta.Y); Redraw(); return; }
        if (_labelDrag is not null) { _labelAt = position; Redraw(); return; }
        if (s.Dragging)
        {
            var result = s.DragTo(x, y);
            if (result is { Converged: false }) _services?.Shell.Hint("Ahí no llega: las restricciones no lo permiten.");
            Redraw();
            return;
        }
        s.Hover(x, y, Pick, e.KeyModifiers.HasFlag(VirtualKeyModifiers.Control));
        Redraw();
    }

    private void OnPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        Root.ReleasePointerCapture(e.Pointer);
        _panning = false;
        if (Session is not { } s) return;
        if (_labelDrag is { } label)
        {
            _labelDrag = null;
            var (x, y) = Mm(e.GetCurrentPoint(Root).Position);
            if (s.Sketch?.Constraints.FirstOrDefault(c => c.Id == label) is { } con && (Math.Abs(con.X - x) > Pick || Math.Abs(con.Y - y) > Pick)) s.MoveLabel(label, x, y);
            Changed();
            return;
        }
        if (!s.Dragging) return;
        s.Release();
        Changed();
    }

    private void OnPointerExited(object sender, PointerRoutedEventArgs e) => _services?.Shell.ShowHole("");

    private void OnPointerWheel(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(Root);
        ZoomAt(point.Position, Math.Pow(1.1, point.Properties.MouseWheelDelta / 120.0));
    }

    private (Rect Box, string Constraint, bool Dimension)? HitConstraint(Point p)
    {
        foreach (var hit in _hits)
            if (hit.Box.Contains(p)) return hit;
        return null;
    }

    // --- Cotas en el lienzo ---

    private void OnDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (HitConstraint(e.GetPosition(Root)) is { Dimension: true } hit) BeginEdit(hit.Constraint);
    }

    /// <summary>Intro con una cota elegida: su cuadro de edición.</summary>
    public bool EditSelectedDimension()
    {
        if (Session?.Sketch is not { } s || Session.Selection.Count != 1 || s.Constraints.FirstOrDefault(c => c.Id == Session.Selection[0]) is not { IsDimension: true } con) return false;
        BeginEdit(con.Id);
        return true;
    }

    private void BeginEdit(string constraintId)
    {
        if (Session?.Sketch?.Constraints.FirstOrDefault(c => c.Id == constraintId) is not { } con) return;
        _editing = constraintId;
        var at = Px(con.X, con.Y);
        DimensionBox.Text = con.Reference && Session.Result.Measured.TryGetValue(con.Id, out var m) ? SketchSession.Format(Math.Abs(m)) : con.Expr ?? "";
        DimensionBox.Margin = new Thickness(Math.Max(0, at.X - 60), Math.Max(0, at.Y - 16), 0, 0);
        DimensionBox.Visibility = Visibility.Visible;
        DimensionBox.Focus(FocusState.Programmatic);
        DimensionBox.SelectAll();
        _services?.Shell.Hint($"Cota {con.Name}: un número (40), con unidad (1.5 in) o una expresión con variables (espesor*2 + kerf). Intro acepta, Esc cancela.");
    }

    private void OnDimensionKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter) { CommitDimension(); e.Handled = true; }
    }

    private void OnDimensionLostFocus(object sender, RoutedEventArgs e) => CommitDimension();

    private void CommitDimension()
    {
        if (_editing is not { } id || Session is not { } s) return;
        string text = DimensionBox.Text;
        if (s.Sketch?.Constraints.FirstOrDefault(c => c.Id == id) is { } con && text.Trim() != (con.Expr ?? "").Trim() && !s.SetExpression(id, text))
        {
            // Expresión mala: el cuadro sigue abierto con el motivo en la barra de estado.
            _services?.Shell.Hint(s.Notice ?? "La cota no es válida.");
            DimensionBox.Focus(FocusState.Programmatic);
            return;
        }
        _editing = null;
        DimensionBox.Visibility = Visibility.Collapsed;
        Focus(FocusState.Programmatic);
        Changed();
    }

    /// <summary>Esc: cierra el cuadro de la cota sin aplicarla; devuelve si estaba abierto.</summary>
    public bool CancelEditing()
    {
        if (_editing is null) return false;
        _editing = null;
        DimensionBox.Visibility = Visibility.Collapsed;
        Focus(FocusState.Programmatic);
        return true;
    }

    // --- Pintar ---

    public void Redraw()
    {
        if (Visibility != Visibility.Visible || Session is not { } s) return;
        if (_fitPending && Root.ActualWidth > 0) { Fit(); return; }
        Surface.Children.Clear();
        _hits.Clear();
        SyncTools(s);
        DrawGrid();
        var sketch = s.Sketch;
        var result = s.Result;
        var selected = s.Selection.ToHashSet(StringComparer.Ordinal);
        var under = ThemeResources.Brush("InfoBrush");
        var full = ThemeResources.Brush("TextBrush");
        var over = ThemeResources.Brush("WarningErrorBrush");
        var muted = ThemeResources.Brush("TextMutedBrush");
        var pick = ThemeResources.Brush("SelectionBrush");
        Brush BrushOf(SketchEntity e) => selected.Contains(e.Id) ? pick : result.StateOf(e.Id) switch
        {
            EntityState.OverConstrained => over,
            EntityState.FullyConstrained => e.Construction ? muted : full,
            _ => e.Construction ? muted : under,
        };
        if (sketch is not null)
        {
            foreach (var e in sketch.Entities.Where(e => e.Kind != SketchEntityKind.Point))
                DrawEntity(sketch, e, BrushOf(e), selected.Contains(e.Id) ? 3 : 2, e.Construction);
            foreach (var e in sketch.Entities.Where(e => e.Kind == SketchEntityKind.Point))
            {
                var owner = e.Owner is { } o ? sketch.Find(o) : null;
                bool center = owner is not null && owner.A == e.Id && owner.Kind is SketchEntityKind.Circle or SketchEntityKind.Arc;
                var brush = selected.Contains(e.Id) ? pick : result.StateOf(e.Id) switch
                {
                    EntityState.OverConstrained => over,
                    EntityState.FullyConstrained => full,
                    _ => under,
                };
                DrawPoint(Px(e.X, e.Y), brush, center, selected.Contains(e.Id) || e.Id == s.SnapPoint);
            }
            DrawConstraints(sketch, result, selected, over, muted, pick);
            DrawDimensions(sketch, result, selected, over, full, muted, pick);
        }
        var ghost = ThemeResources.Brush("GhostBrush");
        if (s.Preview.Count > 0)
        {
            var probe = new Sketch { Entities = [.. s.Preview] };
            foreach (var e in s.Preview.Where(e => e.Kind != SketchEntityKind.Point)) DrawEntity(probe, e, ghost, 1.5, dashed: true);
        }
        var accent = ThemeResources.Brush("AccentBrush");
        foreach (var icon in s.Inferred)
        {
            var at = Px(icon.X, icon.Y);
            AddText(new Point(at.X + 10, at.Y - 18), Glyph(icon.Kind), ThemeResources.Size("CaptionFontSize"), accent, bold: true);
        }
        if (s.SnapPoint is null && s.SnapCurve is { } curve && sketch?.Find(curve) is { } c) DrawEntity(sketch, c, ThemeResources.Brush("NetHighlightBrush"), 3, false);
        RefreshSide(s);
    }

    private void SyncTools(SketchSession s)
    {
        string tool = s.Tool switch
        {
            SketchTool.Point => "sketch.point",
            SketchTool.Line => "sketch.line",
            SketchTool.Arc => "sketch.arc",
            SketchTool.Circle => "sketch.circle",
            SketchTool.Rectangle => "sketch.rectangle",
            SketchTool.Slot => "sketch.slot",
            SketchTool.Dimension => "sketch.dimension",
            _ => "sketch.select",
        };
        foreach (var toggle in DrawTools.Children.OfType<ToggleButton>())
            toggle.IsChecked = Equals(toggle.Tag, tool) || Equals(toggle.Tag, "sketch.construction") && s.ConstructionMode;
        foreach (var toggle in ConstraintTools.Children.OfType<ToggleButton>()) toggle.IsChecked = false;
        string name = s.Sketch?.Name ?? "Boceto 1";
        Breadcrumb.Text = s.Part is { } part ? $"Montaje › Mecánica › {part.Name} › {name}" : $"Montaje › Mecánica › {name}";
    }

    private void DrawGrid()
    {
        var stroke = ThemeResources.Brush("StrokeBrush");
        double step = _view.GridStep();
        var (x0, y1) = _view.ToMm(0, 0);
        var (x1, y0) = _view.ToMm(Root.ActualWidth, Root.ActualHeight);
        for (double x = Math.Floor(x0 / step) * step; x <= x1; x += step)
        {
            var a = Px(x, y0);
            Surface.Children.Add(new Line { X1 = a.X, Y1 = 0, X2 = a.X, Y2 = Root.ActualHeight, Stroke = stroke, StrokeThickness = Math.Abs(x) < step / 2 ? 1.5 : 0.5 });
        }
        for (double y = Math.Floor(y0 / step) * step; y <= y1; y += step)
        {
            var a = Px(x0, y);
            Surface.Children.Add(new Line { X1 = 0, Y1 = a.Y, X2 = Root.ActualWidth, Y2 = a.Y, Stroke = stroke, StrokeThickness = Math.Abs(y) < step / 2 ? 1.5 : 0.5 });
        }
        // El origen del boceto.
        var o = Px(0, 0);
        var axis = ThemeResources.Brush("TextMutedBrush");
        Surface.Children.Add(new Line { X1 = o.X, Y1 = o.Y, X2 = o.X + 24, Y2 = o.Y, Stroke = axis, StrokeThickness = 1.5 });
        Surface.Children.Add(new Line { X1 = o.X, Y1 = o.Y, X2 = o.X, Y2 = o.Y - 24, Stroke = axis, StrokeThickness = 1.5 });
    }

    private void DrawEntity(Sketch sketch, SketchEntity e, Brush brush, double width, bool dashed)
    {
        DoubleCollection? dash = dashed ? [6, 4] : null;
        switch (e.Kind)
        {
            case SketchEntityKind.Line:
                {
                    var (a, b) = (sketch.PointOf(e.A!), sketch.PointOf(e.B!));
                    var (pa, pb) = (Px(a.X, a.Y), Px(b.X, b.Y));
                    Surface.Children.Add(new Line { X1 = pa.X, Y1 = pa.Y, X2 = pb.X, Y2 = pb.Y, Stroke = brush, StrokeThickness = width, StrokeDashArray = dash, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round });
                    break;
                }
            case SketchEntityKind.Circle:
                {
                    var (cx, cy) = sketch.PointOf(e.A!);
                    var c = Px(cx, cy);
                    double r = e.Radius * _view.Zoom;
                    var ellipse = new Ellipse { Width = 2 * r, Height = 2 * r, Stroke = brush, StrokeThickness = width, StrokeDashArray = dash };
                    XamlCanvas.SetLeft(ellipse, c.X - r);
                    XamlCanvas.SetTop(ellipse, c.Y - r);
                    Surface.Children.Add(ellipse);
                    break;
                }
            case SketchEntityKind.Arc:
                {
                    var (cx, cy) = sketch.PointOf(e.A!);
                    var (sx, sy) = sketch.PointOf(e.B!);
                    var (ex, ey) = sketch.PointOf(e.C!);
                    double r = Math.Sqrt((sx - cx) * (sx - cx) + (sy - cy) * (sy - cy));
                    double a0 = Math.Atan2(sy - cy, sx - cx), a1 = Math.Atan2(ey - cy, ex - cx);
                    double sweep = a1 - a0;
                    while (sweep <= 0) sweep += 2 * Math.PI;
                    // El fin se recalcula sobre la circunferencia: mientras se arrastra puede no estar exactamente en ella.
                    var start = Px(sx, sy);
                    var end = Px(cx + r * Math.Cos(a1), cy + r * Math.Sin(a1));
                    var figure = new PathFigure { StartPoint = start, IsClosed = false };
                    // Con la y del boceto hacia arriba, el antihorario del boceto se ve antihorario en pantalla.
                    figure.Segments.Add(new ArcSegment { Point = end, Size = new Size(r * _view.Zoom, r * _view.Zoom), IsLargeArc = sweep > Math.PI, SweepDirection = SweepDirection.Counterclockwise });
                    var geometry = new PathGeometry();
                    geometry.Figures.Add(figure);
                    Surface.Children.Add(new Microsoft.UI.Xaml.Shapes.Path { Data = geometry, Stroke = brush, StrokeThickness = width, StrokeDashArray = dash });
                    break;
                }
        }
    }

    private void DrawPoint(Point at, Brush brush, bool center, bool big)
    {
        double size = big ? 8 : 5;
        if (center)
        {
            Surface.Children.Add(new Line { X1 = at.X - size, Y1 = at.Y, X2 = at.X + size, Y2 = at.Y, Stroke = brush, StrokeThickness = 1 });
            Surface.Children.Add(new Line { X1 = at.X, Y1 = at.Y - size, X2 = at.X, Y2 = at.Y + size, Stroke = brush, StrokeThickness = 1 });
            return;
        }
        var dot = new Rectangle { Width = size, Height = size, Fill = brush };
        XamlCanvas.SetLeft(dot, at.X - size / 2);
        XamlCanvas.SetTop(dot, at.Y - size / 2);
        Surface.Children.Add(dot);
    }

    /// <summary>Glifo de cada restricción, como los de SolidWorks y Fusion.</summary>
    private static string Glyph(ConstraintKind kind) => kind switch
    {
        ConstraintKind.Coincident => "●",
        ConstraintKind.Horizontal => "H",
        ConstraintKind.Vertical => "V",
        ConstraintKind.Parallel => "∥",
        ConstraintKind.Perpendicular => "⊥",
        ConstraintKind.Tangent => "T",
        ConstraintKind.Equal => "=",
        ConstraintKind.Symmetric => "⇹",
        ConstraintKind.Fixed => "⚓",
        ConstraintKind.PointOnCurve => "⌒",
        ConstraintKind.Midpoint => "M",
        ConstraintKind.Concentric => "◎",
        ConstraintKind.Collinear => "≡",
        _ => "?",
    };

    /// <summary>Dónde va el glifo: el centro de lo restringido, en mm.</summary>
    private static (double X, double Y) Anchor(Sketch s, SketchConstraint c)
    {
        var pts = new List<(double X, double Y)>();
        foreach (var id in c.Refs)
        {
            if (s.Find(id) is not { } e) continue;
            if (e.Kind == SketchEntityKind.Point) pts.Add((e.X, e.Y));
            else if (e.Kind == SketchEntityKind.Line) { var (a, b) = (s.PointOf(e.A!), s.PointOf(e.B!)); pts.Add(((a.X + b.X) / 2, (a.Y + b.Y) / 2)); }
            else
            {
                var (cx, cy) = s.PointOf(e.A!);
                double r = s.RadiusOf(e);
                pts.Add((cx, cy + r));
            }
        }
        return pts.Count == 0 ? (0, 0) : (pts.Average(p => p.X), pts.Average(p => p.Y));
    }

    private void DrawConstraints(Sketch sketch, SolveResult result, HashSet<string> selected, Brush over, Brush muted, Brush pick)
    {
        double size = ThemeResources.Size("CaptionFontSize");
        var used = new Dictionary<(int, int), int>();
        foreach (var c in sketch.Constraints.Where(c => !c.IsDimension))
        {
            var (x, y) = Anchor(sketch, c);
            var at = Px(x, y);
            // Los coincidentes de las esquinas no llevan glifo (saturan): se ven en el punto; sí si están en conflicto o elegidos.
            if (c.Kind == ConstraintKind.Coincident && !result.OverConstrained.Contains(c.Id) && !selected.Contains(c.Id)) continue;
            var cell = ((int)(at.X / 14), (int)(at.Y / 14));
            int n = used.GetValueOrDefault(cell);
            used[cell] = n + 1;
            var box = new Rect(at.X + 6 + n * 14, at.Y + 4, 14, 16);
            var brush = selected.Contains(c.Id) ? pick : result.OverConstrained.Contains(c.Id) || result.Errors.ContainsKey(c.Id) ? over : muted;
            AddText(new Point(box.X, box.Y), Glyph(c.Kind), size, brush, bold: true);
            _hits.Add((box, c.Id, false));
        }
    }

    private void DrawDimensions(Sketch sketch, SolveResult result, HashSet<string> selected, Brush over, Brush full, Brush muted, Brush pick)
    {
        double size = ThemeResources.Size("BodyFontSize");
        foreach (var c in sketch.Constraints.Where(c => c.IsDimension))
        {
            var brush = selected.Contains(c.Id) ? pick : result.OverConstrained.Contains(c.Id) || result.Errors.ContainsKey(c.Id) ? over : c.Reference ? muted : full;
            var label = c.Id == _labelDrag ? _labelAt : Px(c.X, c.Y);
            string text = DimensionText(c, result);
            // Líneas de cota: del rótulo a lo acotado (extensión y flecha simplificada).
            var (ax, ay) = Anchor(sketch, c);
            var anchor = Px(ax, ay);
            if (c.Kind is ConstraintKind.Distance or ConstraintKind.HorizontalDistance or ConstraintKind.VerticalDistance && Ends(sketch, c) is { } ends)
            {
                var (p, q) = (Px(ends.A.X, ends.A.Y), Px(ends.B.X, ends.B.Y));
                // La cota corre paralela a lo medido, a la altura del rótulo.
                double dx = q.X - p.X, dy = q.Y - p.Y, len = Math.Sqrt(dx * dx + dy * dy);
                if (c.Kind == ConstraintKind.HorizontalDistance) (dx, dy, len) = (q.X - p.X, 0, Math.Abs(q.X - p.X));
                if (c.Kind == ConstraintKind.VerticalDistance) (dx, dy, len) = (0, q.Y - p.Y, Math.Abs(q.Y - p.Y));
                if (len > 1)
                {
                    double nx = -dy / len, ny = dx / len;
                    double offset = (label.X - p.X) * nx + (label.Y - p.Y) * ny;
                    var p2 = new Point(p.X + nx * offset, p.Y + ny * offset);
                    var q2 = new Point(p.X + dx + nx * offset, p.Y + dy + ny * offset);
                    var extQ = c.Kind is ConstraintKind.HorizontalDistance or ConstraintKind.VerticalDistance ? q : new Point(p.X + dx, p.Y + dy);
                    Surface.Children.Add(new Line { X1 = p.X, Y1 = p.Y, X2 = p2.X, Y2 = p2.Y, Stroke = brush, StrokeThickness = 0.75 });
                    Surface.Children.Add(new Line { X1 = extQ.X, Y1 = extQ.Y, X2 = q2.X, Y2 = q2.Y, Stroke = brush, StrokeThickness = 0.75 });
                    Surface.Children.Add(new Line { X1 = p2.X, Y1 = p2.Y, X2 = q2.X, Y2 = q2.Y, Stroke = brush, StrokeThickness = 1 });
                    Arrow(p2, q2, brush);
                    Arrow(q2, p2, brush);
                }
            }
            else Surface.Children.Add(new Line { X1 = anchor.X, Y1 = anchor.Y, X2 = label.X, Y2 = label.Y, Stroke = brush, StrokeThickness = 0.75, StrokeDashArray = [3, 3] });
            var block = AddText(new Point(label.X, label.Y - 9), text, size, brush, bold: !c.Reference, center: true, backdrop: true);
            _hits.Add((new Rect(label.X - block.Width / 2, label.Y - 11, block.Width, 20), c.Id, true));
        }
    }

    private static (( double X, double Y) A, (double X, double Y) B)? Ends(Sketch s, SketchConstraint c)
    {
        var refs = c.Refs.Select(s.Find).ToList();
        if (refs.Any(r => r is null)) return null;
        if (refs is [{ Kind: SketchEntityKind.Line } l]) return (s.PointOf(l.A!), s.PointOf(l.B!));
        if (refs is [{ Kind: SketchEntityKind.Point } p, { Kind: SketchEntityKind.Point } q]) return ((p.X, p.Y), (q.X, q.Y));
        if (refs.Count == 2 && refs.FirstOrDefault(r => r!.Kind == SketchEntityKind.Point) is { } point && refs.FirstOrDefault(r => r!.Kind == SketchEntityKind.Line) is { } line)
        {
            // Pie de la perpendicular del punto a la recta.
            var (a, b) = (s.PointOf(line.A!), s.PointOf(line.B!));
            double dx = b.X - a.X, dy = b.Y - a.Y, t = ((point.X - a.X) * dx + (point.Y - a.Y) * dy) / Math.Max(dx * dx + dy * dy, 1e-12);
            return ((point.X, point.Y), (a.X + t * dx, a.Y + t * dy));
        }
        return null;
    }

    private void Arrow(Point from, Point to, Brush brush)
    {
        double dx = to.X - from.X, dy = to.Y - from.Y, len = Math.Sqrt(dx * dx + dy * dy);
        if (len < 12) return;
        (dx, dy) = (dx / len, dy / len);
        var tip = from;
        var l = new Point(tip.X + dx * 8 - dy * 3, tip.Y + dy * 8 + dx * 3);
        var r = new Point(tip.X + dx * 8 + dy * 3, tip.Y + dy * 8 - dx * 3);
        var figure = new PathFigure { StartPoint = tip, IsClosed = true, IsFilled = true };
        figure.Segments.Add(new LineSegment { Point = l });
        figure.Segments.Add(new LineSegment { Point = r });
        var geometry = new PathGeometry();
        geometry.Figures.Add(figure);
        Surface.Children.Add(new Microsoft.UI.Xaml.Shapes.Path { Data = geometry, Fill = brush });
    }

    /// <summary>«D1 = 40», «D2 = espesor*2 + kerf (6,2)», «R6», «⌀10», «(35,4)» si es de referencia.</summary>
    private static string DimensionText(SketchConstraint c, SolveResult result)
    {
        bool angle = c.Kind == ConstraintKind.Angle;
        string unit = angle ? "°" : "";
        string prefix = c.Kind switch { ConstraintKind.Radius => "R", ConstraintKind.Diameter => "⌀", _ => "" };
        double? measured = result.Measured.TryGetValue(c.Id, out var m) ? Math.Abs(m) : null;
        if (c.Reference) return $"({prefix}{(measured is { } v ? Format(v) : "?")}{unit})";
        if (result.Errors.ContainsKey(c.Id)) return $"{c.Name} = {c.Expr} ⚠";
        string expr = c.Expr ?? "";
        bool plain = double.TryParse(expr, NumberStyles.Float, CultureInfo.InvariantCulture, out _);
        string value = measured is { } mv ? Format(mv) : "?";
        return plain ? $"{c.Name} = {prefix}{value}{unit}" : $"{c.Name} = {expr} ({prefix}{value}{unit})";
    }

    private static string Format(double v) => Math.Round(v, 2).ToString("0.##", CultureInfo.CurrentCulture);

    private TextBlock AddText(Point at, string text, double size, Brush brush, bool bold = false, bool center = false, bool backdrop = false)
    {
        var block = new TextBlock { Text = text, FontSize = size, Foreground = brush, FontWeight = bold ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal };
        block.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        block.Width = block.DesiredSize.Width;
        double left = center ? at.X - block.Width / 2 : at.X;
        if (backdrop)
        {
            // Fondo del lienzo bajo el rótulo para que se lea sobre las líneas.
            var back = new Rectangle { Width = block.Width + 6, Height = block.DesiredSize.Height + 2, Fill = ThemeResources.Brush("CanvasBrush") };
            XamlCanvas.SetLeft(back, left - 3);
            XamlCanvas.SetTop(back, at.Y - 1);
            Surface.Children.Add(back);
        }
        XamlCanvas.SetLeft(block, left);
        XamlCanvas.SetTop(block, at.Y);
        Surface.Children.Add(block);
        return block;
    }

    // --- Panel ---

    private void RefreshSide(SketchSession s)
    {
        var key = ((object?)_services!.Session.Views.Assembly, _services.Session.Views.VisualVersion, s.Sketch?.Id);
        if (Equals(key, _sideKey) && Side.Children.Count > 0) return;
        _sideKey = key;
        Side.Children.Clear();
        var sketches = s.Sketches.ToList();
        SketchBox.SelectionChanged -= OnSketchChosen;
        SketchBox.Items.Clear();
        foreach (var sk in sketches) SketchBox.Items.Add(sk.Name);
        SketchBox.SelectedIndex = sketches.FindIndex(k => k.Id == s.Sketch?.Id);
        SketchBox.SelectionChanged += OnSketchChosen;

        var result = s.Result;
        Side.Children.Add(new TextBlock { Text = s.Sketch?.Name ?? "Boceto vacío", Style = ThemeResources.Style("TitleTextStyle") });
        Side.Children.Add(new TextBlock
        {
            Text = s.Sketch is null ? "Dibuje con Línea (L), Rectángulo (R), Circunferencia (C) o Arco (A). Ctrl al dibujar no pone restricciones." : result.Summary,
            TextWrapping = TextWrapping.Wrap,
            Style = ThemeResources.Style("BodyTextStyle"),
            Foreground = ThemeResources.Brush(result.Problems.Count > 0 || !result.Converged ? "WarningErrorBrush" : result.Dof == 0 ? "AccentBrush" : "InfoBrush"),
        });
        if (s.Sketch is { } sketch)
        {
            Side.Children.Add(Caption("Azul: le quedan grados de libertad · claro: definido · rojo: sobra o choca · gris a trazos: construcción."));
            foreach (var problem in result.Problems)
            {
                var row = new StackPanel { Spacing = 4 };
                row.Children.Add(new TextBlock { Text = problem.Message, TextWrapping = TextWrapping.Wrap, Foreground = ThemeResources.Brush("WarningErrorBrush"), Style = ThemeResources.Style("CaptionTextStyle") });
                // La salida de SolidWorks: convertir en referencia la última cota del grupo, o quitar la última restricción.
                var last = sketch.Constraints.LastOrDefault(c => problem.Constraints.Contains(c.Id) && c.IsDimension) ?? sketch.Constraints.LastOrDefault(c => problem.Constraints.Contains(c.Id));
                if (last is not null)
                {
                    var fix = new Button { Content = last.IsDimension ? $"Pasar {last.Name} a referencia" : $"Quitar {SketchSolver.Label(last)}" };
                    fix.Click += (_, _) => { if (last.IsDimension) s.ToggleReference(last.Id); else s.RemoveConstraint(last.Id); Changed(); };
                    row.Children.Add(fix);
                }
                Side.Children.Add(row);
            }
            foreach (var (id, error) in result.Errors)
                Side.Children.Add(new TextBlock { Text = error, TextWrapping = TextWrapping.Wrap, Foreground = ThemeResources.Brush("WarningErrorBrush"), Style = ThemeResources.Style("CaptionTextStyle") });

            Side.Children.Add(Header("Restricciones y cotas"));
            if (sketch.Constraints.Count == 0) Side.Children.Add(Caption("Ninguna todavía: elija entidades y pulse una restricción o Cota (D)."));
            foreach (var c in sketch.Constraints)
            {
                var row = new Grid { ColumnSpacing = 4 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var red = result.OverConstrained.Contains(c.Id) || result.Errors.ContainsKey(c.Id);
                var text = new TextBlock
                {
                    Text = c.IsDimension ? DimensionText(c, result) : $"{Glyph(c.Kind)}  {SketchSession.Describe(c.Kind)} · {string.Join(", ", c.Refs)}",
                    Style = ThemeResources.Style("CaptionTextStyle"),
                    Foreground = ThemeResources.Brush(red ? "WarningErrorBrush" : s.Selection.Contains(c.Id) ? "SelectionBrush" : "TextBrush"),
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                row.Children.Add(text);
                var remove = new Button { Content = ThemeResources.Icon("DeleteIcon"), Style = ThemeResources.Style("ToolButtonStyle") };
                ToolTipService.SetToolTip(remove, "Quitar");
                AutomationPropertiesName(remove, $"Quitar {SketchSolver.Label(c)}");
                remove.Click += (_, _) => { s.RemoveConstraint(c.Id); Changed(); };
                Grid.SetColumn(remove, 1);
                row.Children.Add(remove);
                row.Tapped += (_, _) => { s.SelectOnly(c.Id); Changed(); };
                Side.Children.Add(row);
            }
        }

        Side.Children.Add(Header("Variables del montaje"));
        Side.Children.Add(Caption("Úselas en las cotas: espesor*2 + kerf. Un número sin unidad va en mm."));
        var values = s.Variables;
        foreach (var v in s.Mechanics.Variables)
        {
            var row = new Grid { ColumnSpacing = 4 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(80) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(new TextBlock { Text = v.Name, VerticalAlignment = VerticalAlignment.Center, Style = ThemeResources.Style("BodyTextStyle") });
            var box = new TextBox { Text = v.Expr };
            AutomationPropertiesName(box, $"Expresión de {v.Name}");
            string shown = values.Values.TryGetValue(v.Name, out var q) ? $"= {Format(q.Value)} {q.Unit}" : values.Errors.GetValueOrDefault(v.Name, "");
            ToolTipService.SetToolTip(box, shown);
            box.KeyDown += (_, e) =>
            {
                if (e.Key != VirtualKey.Enter) return;
                e.Handled = true;
                if (box.Text != v.Expr && !s.SetVariable(v.Name, box.Text, v.Unit, v.Comment)) _services?.Shell.Hint(s.Notice ?? "");
                else Changed();
            };
            Grid.SetColumn(box, 1);
            row.Children.Add(box);
            var remove = new Button { Content = ThemeResources.Icon("DeleteIcon"), Style = ThemeResources.Style("ToolButtonStyle") };
            AutomationPropertiesName(remove, $"Quitar {v.Name}");
            remove.Click += (_, _) => { s.RemoveVariable(v.Name); Changed(); };
            Grid.SetColumn(remove, 2);
            row.Children.Add(remove);
            Side.Children.Add(row);
            Side.Children.Add(Caption(shown + (s.UsesOf(v.Name).ToList() is { Count: > 0 } uses ? " · se usa en " + string.Join(", ", uses) : "")));
        }
        var add = new Grid { ColumnSpacing = 4 };
        add.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(80) });
        add.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        add.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var name = new TextBox { PlaceholderText = "nombre" };
        var expr = new TextBox { PlaceholderText = "3 mm" };
        AutomationPropertiesName(name, "Nombre de la variable nueva");
        AutomationPropertiesName(expr, "Expresión de la variable nueva");
        var ok = new Button { Content = "Añadir" };
        ok.Click += (_, _) =>
        {
            if (s.SetVariable(name.Text.Trim(), expr.Text.Trim())) Changed();
            else _services?.Shell.Hint(s.Notice ?? "");
        };
        Grid.SetColumn(expr, 1);
        Grid.SetColumn(ok, 2);
        add.Children.Add(name);
        add.Children.Add(expr);
        add.Children.Add(ok);
        Side.Children.Add(add);
    }

    private static void AutomationPropertiesName(DependencyObject element, string name) => Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(element, name);

    private static TextBlock Header(string text) => new() { Text = text, Style = ThemeResources.Style("TitleTextStyle"), Margin = new Thickness(0, 10, 0, 0) };

    private static TextBlock Caption(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, Style = ThemeResources.Style("CaptionTextStyle"), Foreground = ThemeResources.Brush("TextMutedBrush") };

    /// <summary>PNG del boceto tal como se ve (la autoprueba lo guarda); null si no está a la vista.</summary>
    public async Task<byte[]?> CapturePngAsync()
    {
        if (Visibility != Visibility.Visible || ActualWidth <= 0 || ActualHeight <= 0) return null;
        var bitmap = new Microsoft.UI.Xaml.Media.Imaging.RenderTargetBitmap();
        await bitmap.RenderAsync(this);
        var pixels = await bitmap.GetPixelsAsync();
        using var reader = Windows.Storage.Streams.DataReader.FromBuffer(pixels);
        byte[] bgra = new byte[pixels.Length];
        reader.ReadBytes(bgra);
        return await PngImage.EncodeAsync(bgra, bitmap.PixelWidth, bitmap.PixelHeight, Windows.Graphics.Imaging.BitmapAlphaMode.Premultiplied);
    }
}
