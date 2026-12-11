// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using XamlCanvas = Microsoft.UI.Xaml.Controls.Canvas;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Shapes;
using Unicomp.App.Theme;
using Unicomp.App.Views.Timeline.Logic;
using Unicomp.Core.Animation;
using Windows.System;

namespace Unicomp.App.Views.Timeline;

/// <summary>El ratón del panel de animación: recorrer el tiempo en la regla, mover marcadores, elegir, arrastrar claves y manejadores, encuadrar y hacer zoom.</summary>
internal sealed partial class TimelineView
{
    private enum DragKind { None, Keys, Handle, Box, Pan, Scrub, Marker }

    private DragKind _drag;
    private Windows.Foundation.Point _dragStart, _panLast;
    private Hit? _dragHit;
    private long _dragDt;
    private double _dragDv;
    private bool _extend;
    private Rectangle? _box;
    private (long Time, long To) _markerDrag;

    private void WireKeyboard()
    {
        foreach (var surface in new[] { Ruler, KeyCanvas, CurveCanvas }) surface.KeyDown += OnSurfaceKeyDown;
    }

    /// <summary>Inicio: encuadra todo el tiempo y los valores (lo que las teclas globales no tienen).</summary>
    private void OnSurfaceKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Home) return;
        FitTime();
        _valuesFitted = false;
        Redraw(force: true);
        e.Handled = true;
    }

    private Hit? HitAt(Windows.Foundation.Point p)
    {
        Hit? best = null;
        double bestDistance = HitRadius * HitRadius;
        foreach (var hit in _hits)
        {
            double d = (hit.X - p.X) * (hit.X - p.X) + (hit.Y - p.Y) * (hit.Y - p.Y);
            // Entre un manejador y la clave que lo lleva, gana el manejador.
            if (d < bestDistance || (d == bestDistance && best is { Kind: 0 } && hit.Kind != 0))
            {
                best = hit;
                bestDistance = d;
            }
        }

        return best;
    }

    private static bool Extending(PointerRoutedEventArgs e) => e.KeyModifiers.HasFlag(VirtualKeyModifiers.Shift) || e.KeyModifiers.HasFlag(VirtualKeyModifiers.Control);

    // --- Hoja de claves y Curvas ---

    private void OnKeysPressed(object sender, PointerRoutedEventArgs e)
    {
        if (Anim is not { } anim || sender is not TimelineSurface surface) return;
        surface.Focus(FocusState.Pointer);
        var point = e.GetCurrentPoint(surface);
        _dragStart = _panLast = _lastPointer = point.Position;
        surface.CapturePointer(e.Pointer);
        e.Handled = true;
        if (point.Properties.IsMiddleButtonPressed || point.Properties.IsRightButtonPressed)
        {
            _drag = DragKind.Pan;
            return;
        }

        _extend = Extending(e);
        var hit = HitAt(point.Position);
        if (hit is null)
        {
            _drag = DragKind.Box;
            _box = new Rectangle { Stroke = ThemeResources.Brush("AccentBrush"), StrokeThickness = 1, Fill = ThemeResources.Brush("AccentSubtleBrush"), Opacity = 0.6, IsHitTestVisible = false };
            XamlCanvas.SetLeft(_box, point.Position.X);
            XamlCanvas.SetTop(_box, point.Position.Y);
            surface.Children.Add(_box);
            return;
        }

        _dragHit = hit;
        _dragDt = 0;
        _dragDv = 0;
        if (hit.Kind != 0)
        {
            _drag = DragKind.Handle;
            return;
        }

        _drag = DragKind.Keys;
        if (!hit.Keys.All(anim.Selection.Contains))
        {
            // Clic en una clave que no estaba elegida: pasa a ser la única (o se suma, con Mayús o Ctrl).
            anim.SelectKeys(hit.Keys, _extend);
            _drag = DragKind.None;
            Redraw(force: true);
            _drag = DragKind.Keys;
            Repaint?.Invoke();
        }
    }

    private void OnKeysMoved(object sender, PointerRoutedEventArgs e)
    {
        if (Anim is not { } anim || sender is not TimelineSurface surface) return;
        var p = e.GetCurrentPoint(surface).Position;
        _lastPointer = p;
        switch (_drag)
        {
            case DragKind.Keys:
                {
                    var rate = anim.Transport.Rate;
                    long a = TimeAxis.NearestFrameTicks(_axis.Ticks(_dragStart.X), rate), b = TimeAxis.NearestFrameTicks(_axis.Ticks(p.X), rate);
                    _dragDt = b - a;
                    _dragDv = anim.ShowCurves ? _values.Value(p.Y) - _values.Value(_dragStart.Y) : 0;
                    double dx = _dragDt / _axis.TicksPerPixel, dy = anim.ShowCurves ? -_dragDv / (_values.Max - _values.Min) * _values.Height : 0;
                    foreach (var hit in _hits)
                        if (hit.Kind == 0 && hit.Keys.Any(anim.Selection.Contains))
                        {
                            XamlCanvas.SetLeft(hit.Shape, hit.X - KeyRadius + dx);
                            XamlCanvas.SetTop(hit.Shape, hit.Y - KeyRadius + dy);
                        }

                    break;
                }
            case DragKind.Handle when _dragHit is { } handle:
                {
                    XamlCanvas.SetLeft(handle.Shape, p.X - 4);
                    XamlCanvas.SetTop(handle.Shape, p.Y - 4);
                    if (handle.Line is Line arm)
                    {
                        arm.X2 = p.X;
                        arm.Y2 = p.Y;
                    }

                    break;
                }
            case DragKind.Box when _box is { } box:
                {
                    XamlCanvas.SetLeft(box, Math.Min(p.X, _dragStart.X));
                    XamlCanvas.SetTop(box, Math.Min(p.Y, _dragStart.Y));
                    box.Width = Math.Abs(p.X - _dragStart.X);
                    box.Height = Math.Abs(p.Y - _dragStart.Y);
                    break;
                }
            case DragKind.Pan:
                {
                    _axis.Pan(-(p.X - _panLast.X));
                    if (anim.ShowCurves) _values.Pan(p.Y - _panLast.Y);
                    _panLast = p;
                    Redraw(force: true);
                    break;
                }
        }
    }

    private void OnKeysReleased(object sender, PointerRoutedEventArgs e)
    {
        if (Anim is not { } anim || sender is not TimelineSurface surface) return;
        var p = e.GetCurrentPoint(surface).Position;
        surface.ReleasePointerCapture(e.Pointer);
        var drag = _drag;
        _drag = DragKind.None;
        bool edited = false;
        switch (drag)
        {
            case DragKind.Keys:
                if (_dragDt != 0 || Math.Abs(_dragDv) > 1e-12)
                {
                    anim.MoveSelected(_dragDt, _dragDv);
                    edited = true;
                }
                else if (!_extend && _dragHit is { } clicked)
                {
                    anim.SelectKeys(clicked.Keys);
                }
                else if (_extend && _dragHit is { } toggled && toggled.Keys.All(anim.Selection.Contains) && anim.Selection.Count > toggled.Keys.Count)
                {
                    // Mayús o Ctrl sobre una clave ya elegida, sin arrastrar: la quita de la selección.
                    foreach (var key in toggled.Keys) anim.ToggleKey(key);
                }

                break;
            case DragKind.Handle when _dragHit is { } handle:
                {
                    long time = _axis.Ticks(p.X);
                    anim.SetHandle(handle.Keys[0], handle.Kind == 1, time, _values.Value(p.Y));
                    edited = true;
                    break;
                }
            case DragKind.Box:
                {
                    if (_box is { } box)
                    {
                        surface.Children.Remove(box);
                        double x0 = Math.Min(p.X, _dragStart.X), x1 = Math.Max(p.X, _dragStart.X), y0 = Math.Min(p.Y, _dragStart.Y), y1 = Math.Max(p.Y, _dragStart.Y);
                        if (x1 - x0 < 3 && y1 - y0 < 3)
                        {
                            if (!_extend) anim.ClearSelection();
                        }
                        else
                        {
                            var inside = _hits.Where(h => h.Kind == 0 && h.X >= x0 && h.X <= x1 && h.Y >= y0 && h.Y <= y1).SelectMany(h => h.Keys).ToList();
                            anim.SelectKeys(inside, _extend);
                        }
                    }

                    break;
                }
        }

        _box = null;
        _dragHit = null;
        _dragDt = 0;
        _dragDv = 0;
        if (edited) Changed(); else Navigated();
        Redraw(force: true);
    }

    private void OnKeysCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        if (_drag == DragKind.None) return;
        _drag = DragKind.None;
        if (_box is { } box && sender is TimelineSurface surface) surface.Children.Remove(box);
        _box = null;
        _dragHit = null;
        Redraw(force: true);
    }

    // --- Regla ---

    private void OnRulerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (Anim is not { } anim) return;
        Ruler.Focus(FocusState.Pointer);
        var point = e.GetCurrentPoint(Ruler);
        _lastPointer = point.Position;
        Ruler.CapturePointer(e.Pointer);
        e.Handled = true;
        var marker = _markerHits.Where(m => Math.Abs(m.X - point.Position.X) <= 7).OrderBy(m => Math.Abs(m.X - point.Position.X)).Cast<(long Time, double X)?>().FirstOrDefault();
        if (marker is { } found && point.Properties.IsRightButtonPressed)
        {
            ShowMarkerMenu(found.Time, point.Position);
            Ruler.ReleasePointerCapture(e.Pointer);
            return;
        }

        if (marker is { } grabbed && point.Position.Y > RulerHeight - 14)
        {
            _selectedMarker = grabbed.Time;
            _markerDrag = (grabbed.Time, grabbed.Time);
            _drag = DragKind.Marker;
            Redraw(force: true);
            return;
        }

        _drag = DragKind.Scrub;
        _selectedMarker = null;
        Scrub(anim, point.Position.X);
    }

    private void Scrub(AnimationSession anim, double x)
    {
        anim.Transport.Pause();
        anim.Seek(TimeAxis.NearestFrameTicks(_axis.Ticks(x), anim.Transport.Rate));
        Tick(force: true);
        Repaint?.Invoke();
    }

    private void OnRulerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (Anim is not { } anim) return;
        var p = e.GetCurrentPoint(Ruler).Position;
        _lastPointer = p;
        if (_drag == DragKind.Scrub) Scrub(anim, p.X);
        else if (_drag == DragKind.Marker)
        {
            // El marcador salta al soltar: en la regla solo se ve el cabezal siguiendo al ratón.
            _markerDrag = (_markerDrag.Time, TimeAxis.NearestFrameTicks(_axis.Ticks(p.X), anim.Transport.Rate));
        }
    }

    private void OnRulerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (Anim is not { } anim) return;
        Ruler.ReleasePointerCapture(e.Pointer);
        var drag = _drag;
        _drag = DragKind.None;
        if (drag == DragKind.Marker && _markerDrag.To != _markerDrag.Time)
        {
            anim.MoveMarker(_markerDrag.Time, _markerDrag.To);
            _selectedMarker = _markerDrag.To;
            Changed();
        }

        Redraw(force: true);
    }

    private void ShowMarkerMenu(long time, Windows.Foundation.Point at)
    {
        if (Anim is not { } anim || anim.Model?.Markers.Find(m => m.Time == time) is not { } marker) return;
        var name = new TextBox { Text = marker.Name, Width = 220, SelectionStart = 0, SelectionLength = marker.Name.Length };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(name, "Nombre del marcador");
        var flyout = new Flyout();
        void Apply()
        {
            if (!string.IsNullOrWhiteSpace(name.Text) && name.Text != marker.Name) anim.RenameMarker(time, name.Text.Trim());
            flyout.Hide();
            Changed();
        }

        name.KeyDown += (_, args) =>
        {
            if (args.Key == VirtualKey.Enter) { Apply(); args.Handled = true; }
        };
        var remove = new Button { Content = "Quitar el marcador" };
        remove.Click += (_, _) =>
        {
            anim.Seek(time);
            anim.ToggleMarker();
            flyout.Hide();
            Changed();
        };
        var panel = new StackPanel { Spacing = 6 };
        panel.Children.Add(name);
        panel.Children.Add(remove);
        flyout.Content = panel;
        flyout.Closed += (_, _) => Apply();
        flyout.ShowAt(Ruler, new FlyoutShowOptions { Position = at });
    }

    // --- Rueda ---

    private void OnWheel(object sender, PointerRoutedEventArgs e)
    {
        if (Anim is not { } anim || sender is not TimelineSurface surface) return;
        var point = e.GetCurrentPoint(surface);
        int delta = point.Properties.MouseWheelDelta;
        double factor = delta > 0 ? 1.18 : 1 / 1.18;
        bool shift = e.KeyModifiers.HasFlag(VirtualKeyModifiers.Shift), ctrl = e.KeyModifiers.HasFlag(VirtualKeyModifiers.Control);
        if (ctrl) _axis.Pan(-delta / 4.0);
        else if (shift && anim.ShowCurves) _values.ZoomAt(point.Position.Y, factor);
        else if (shift) RowsScroll.ChangeView(null, RowsScroll.VerticalOffset - delta / 2.0, null);
        else _axis.ZoomAt(point.Position.X, factor);
        e.Handled = true;
        Redraw(force: true);
    }
}
