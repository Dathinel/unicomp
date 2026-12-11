// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using XamlCanvas = Microsoft.UI.Xaml.Controls.Canvas;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Rodaje.Core.Timing;
using Unicomp.App.Theme;
using Unicomp.App.Views.Timeline.Logic;
using Unicomp.Core.Animation;
using Windows.Foundation;

namespace Unicomp.App.Views.Timeline;

/// <summary>El dibujo del panel de animación: la regla con sus marcadores, las filas de la hoja de claves y las curvas con sus manejadores.</summary>
internal sealed partial class TimelineView
{
    /// <summary>Un elemento tocable: una clave (o las de una fila resumen en ese tick) o uno de sus manejadores (Kind 1 izquierdo, 2 derecho).</summary>
    private sealed record Hit(IReadOnlyList<KeyRef> Keys, double X, double Y, int Kind, Shape Shape, Shape? Line = null);

    private readonly List<Hit> _hits = [];

    /// <summary>Lo que hay dibujado y se puede tocar (la autoprueba lo cuenta): rombos o puntos de clave y manejadores.</summary>
    internal int HitCount => _hits.Count;

    /// <summary>Marcadores dibujados en la regla.</summary>
    internal int MarkerCount => _markerHits.Count;

    private readonly List<(long Time, double X)> _markerHits = [];
    private readonly HashSet<(string Target, string Property, int Index)> _hidden = [];
    private Line? _headKeys, _headCurves, _headRuler;
    private long? _selectedMarker;
    private Windows.Foundation.Point _lastPointer;

    private static string Number(double value) => value.ToString("0.###", CultureInfo.InvariantCulture).Replace('.', ',');

    private static Brush Paint(string key) => ThemeResources.Brush(key);

    private static TextBlock Text(string text, double x, double y, string style, Brush? foreground = null, double width = 0)
    {
        var block = new TextBlock { Text = text, Style = ThemeResources.Style(style), IsHitTestVisible = false, TextTrimming = TextTrimming.CharacterEllipsis };
        if (foreground is not null) block.Foreground = foreground;
        if (width > 0) block.Width = width;
        XamlCanvas.SetLeft(block, x);
        XamlCanvas.SetTop(block, y);
        return block;
    }

    private static Rectangle Box(double x, double y, double w, double h, Brush fill, double opacity = 1)
    {
        var r = new Rectangle { Width = Math.Max(0, w), Height = Math.Max(0, h), Fill = fill, Opacity = opacity, IsHitTestVisible = false };
        XamlCanvas.SetLeft(r, x);
        XamlCanvas.SetTop(r, y);
        return r;
    }

    private static Line Stroke(double x1, double y1, double x2, double y2, Brush stroke, double thickness = 1)
        => new() { X1 = x1, Y1 = y1, X2 = x2, Y2 = y2, Stroke = stroke, StrokeThickness = thickness, IsHitTestVisible = false };

    private static Polygon Diamond(double cx, double cy, double r, Brush fill, Brush stroke)
    {
        var d = new Polygon { Fill = fill, Stroke = stroke, StrokeThickness = 1, IsHitTestVisible = false };
        d.Points.Add(new Windows.Foundation.Point(r, 0));
        d.Points.Add(new Windows.Foundation.Point(2 * r, r));
        d.Points.Add(new Windows.Foundation.Point(r, 2 * r));
        d.Points.Add(new Windows.Foundation.Point(0, r));
        XamlCanvas.SetLeft(d, cx - r);
        XamlCanvas.SetTop(d, cy - r);
        return d;
    }

    private static Brush ChannelBrush(string property, int index) => property == AnimProperties.Visible ? Paint("WireYellowBrush")
        : property == AnimProperties.Rotation && index == 0 ? Paint("TextMutedBrush")
        : index switch { 0 => Paint("WireRedBrush"), 1 => Paint("WireGreenBrush"), 2 => Paint("WireBlueBrush"), _ => Paint("WirePurpleBrush") };

    private static (string, string, int) ChannelKey(TimelineRow row) => (row.Target, row.Property, row.Index);

    private void Redraw(bool force = false)
    {
        if (_services is null || Anim is not { } anim || !anim.Open || !IsLoaded || (_drag != DragKind.None && !force)) return;
        bool curves = anim.ShowCurves;
        var surface = curves ? CurveCanvas : KeyCanvas;
        double w = surface.ActualWidth;
        if (w <= 0 || Ruler.ActualWidth <= 0) return;
        var rows = anim.Rows();
        double content = Math.Max(rows.Count * RowHeight, RowsScroll.ViewportHeight);
        double h = curves ? surface.ActualHeight : content;
        if (!curves && Math.Abs(KeyCanvas.Height - content) > 0.5)
        {
            KeyCanvas.Height = content;
            LabelCanvas.Height = content;
        }

        _values.Height = Math.Max(20, h);
        if (curves && !_valuesFitted) FitValues(anim, rows);
        var signature = (anim.Version, anim.SelectionVersion, curves, w, h, _axis.StartTicks, _axis.TicksPerPixel, _values.Min, _values.Max, _hidden.Count, _selectedMarker);
        if (!force && _drawn == signature) return;
        _drawn = signature;

        _hits.Clear();
        DrawRuler(anim, w);
        if (curves) DrawCurves(anim, rows, w, h);
        else DrawRows(anim, rows, w, h);
        UpdatePlayhead();
    }

    private void FitValues(AnimationSession anim, IReadOnlyList<TimelineRow> rows)
    {
        var values = new List<double>();
        if (anim.Model is { } model)
            foreach (var row in rows)
                if (row.Kind == TimelineRowKind.Channel && !_hidden.Contains(ChannelKey(row)) && AnimationEdit.Channel(model, row.Target, row.Property, row.Index) is { } channel)
                    values.AddRange(channel.Keys.Select(k => k.Value));
        _values.Fit(values);
        _valuesFitted = true;
    }

    // --- Regla y marcadores ---

    private void DrawRuler(AnimationSession anim, double w)
    {
        Ruler.Children.Clear();
        var t = anim.Transport;
        double h = RulerHeight;
        double startX = _axis.X(t.Range.Start), endX = _axis.X(t.Range.End);
        Brush muted = Paint("TextMutedBrush");
        Ruler.Children.Add(Box(Math.Max(0, endX), 0, Math.Max(0, w - endX), h, Paint("BackgroundBrush"), 0.7));
        Ruler.Children.Add(Box(0, 0, Math.Clamp(startX, 0, w), h, Paint("BackgroundBrush"), 0.7));
        // Marcas de cuadro cuando caben (al menos 6 px entre ellas).
        double perFrame = TimeAxis.TicksPerFrame(t.Rate);
        if (perFrame / _axis.TicksPerPixel >= 6)
        {
            long first = (long)Math.Floor(_axis.StartTicks / perFrame);
            for (long f = Math.Max(0, first); ; f++)
            {
                double x = _axis.X(Time.FromFrames(f, t.Rate).Ticks);
                if (x > w) break;
                Ruler.Children.Add(Stroke(x, h - 5, x, h, Paint("StrokeBrush")));
            }
        }

        foreach (var (ticks, label) in _axis.RulerMarks(w))
        {
            double x = _axis.X(ticks);
            Ruler.Children.Add(Stroke(x, h - 12, x, h, muted));
            Ruler.Children.Add(Text(label, x + 3, 1, "CaptionTextStyle", muted));
        }

        _markerHits.Clear();
        if (anim.Model is { } model)
            foreach (var marker in model.Markers)
            {
                double x = _axis.X(marker.Time);
                if (x < -40 || x > w + 40) continue;
                bool bound = marker.CameraId is not null;
                var flag = new Polygon { Fill = Paint(bound ? "AccentBrush" : "GuideMarkerBrush"), Stroke = _selectedMarker == marker.Time ? Paint("TextBrush") : Paint("StrokeBrush"), StrokeThickness = _selectedMarker == marker.Time ? 2 : 1, IsHitTestVisible = false };
                flag.Points.Add(new Windows.Foundation.Point(0, 0));
                flag.Points.Add(new Windows.Foundation.Point(10, 0));
                flag.Points.Add(new Windows.Foundation.Point(5, 10));
                XamlCanvas.SetLeft(flag, x - 5);
                XamlCanvas.SetTop(flag, h - 11);
                Ruler.Children.Add(flag);
                Ruler.Children.Add(Stroke(x, h - 1, x, h, Paint("GuideMarkerBrush")));
                string name = bound && model.Cameras.Find(c => c.Id == marker.CameraId) is { } camera && camera.Name != marker.Name ? $"{marker.Name} ({camera.Name})" : marker.Name;
                Ruler.Children.Add(Text(name, x + 7, 12, "MicroTextStyle", Paint(bound ? "AccentBrush" : "GuideMarkerBrush")));
                _markerHits.Add((marker.Time, x));
            }

        var head = new Line { StrokeThickness = 2, Stroke = Paint("AccentBrush"), Y1 = 0, Y2 = h, IsHitTestVisible = false };
        Ruler.Children.Add(head);
        _headRuler = head;
    }

    /// <summary>Mueve el cabezal sin rehacer nada (cada cuadro de la reproducción).</summary>
    private void UpdatePlayhead()
    {
        if (Anim is not { } anim) return;
        double x = _axis.X(anim.EvaluatedTicks);
        foreach (var (line, canvas) in new (Line? Line, XamlCanvas Canvas)[] { (_headRuler, Ruler), (_headKeys, KeyCanvas), (_headCurves, CurveCanvas) })
        {
            if (line is null) continue;
            line.X1 = line.X2 = x;
            if (!ReferenceEquals(canvas, Ruler)) line.Y2 = Math.Max(canvas.ActualHeight, 1);
        }
    }

    // --- Hoja de claves ---

    private void DrawRows(AnimationSession anim, IReadOnlyList<TimelineRow> rows, double w, double h)
    {
        KeyCanvas.Children.Clear();
        LabelCanvas.Children.Clear();
        var t = anim.Transport;
        var model = anim.Model;
        var commentPins = CommentPins?.Invoke();
        CommentBadges = 0;
        Brush stroke = Paint("StrokeBrush");
        double startX = _axis.X(t.Range.Start), endX = _axis.X(t.Range.End);
        for (int i = 0; i < rows.Count; i++)
        {
            double y = i * RowHeight;
            bool summary = rows[i].Kind == TimelineRowKind.Summary;
            KeyCanvas.Children.Add(Box(0, y, w, RowHeight, Paint(summary ? "ControlBrush" : i % 2 == 0 ? "CanvasBrush" : "PanelBrush"), summary ? 1 : 0.6));
        }

        // Fuera del rango de la animación todo va más apagado.
        KeyCanvas.Children.Add(Box(Math.Max(0, endX), 0, Math.Max(0, w - endX), h, Paint("BackgroundBrush"), 0.5));
        KeyCanvas.Children.Add(Box(0, 0, Math.Clamp(startX, 0, w), h, Paint("BackgroundBrush"), 0.5));
        foreach (var (ticks, _) in _axis.RulerMarks(w))
            KeyCanvas.Children.Add(Stroke(_axis.X(ticks), 0, _axis.X(ticks), h, stroke));
        if (model is { } m)
            foreach (var marker in m.Markers)
                KeyCanvas.Children.Add(Stroke(_axis.X(marker.Time), 0, _axis.X(marker.Time), h, Paint("GuideMarkerBrush")));

        for (int i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            double y = i * RowHeight, cy = y + RowHeight / 2;
            bool summary = row.Kind == TimelineRowKind.Summary;
            var label = Text(row.Label, summary ? 8 : 24, y + 3, summary ? "LabelTextStyle" : "CaptionTextStyle", row.Missing ? Paint("WarningErrorBrush") : null, 184 - (summary ? 8 : 24));
            label.IsHitTestVisible = true;
            var current = row;
            label.Tapped += (_, _) => PickRow(current);
            LabelCanvas.Children.Add(label);
            // La chincheta de los comentarios de la animación de este objeto (§8.2), con cuántos hilos tiene.
            if (summary && model is not null && commentPins is { Count: > 0 }
                && model.Actions.Where(a => a.Target == row.Target).Sum(a => commentPins.GetValueOrDefault(a.Id)) is > 0 and var threads)
            {
                var badge = new Border
                {
                    Width = 16, Height = 16, CornerRadius = new CornerRadius(8, 8, 8, 0), Background = Paint("AccentBrush"),
                    Child = new TextBlock { Text = threads.ToString(System.Globalization.CultureInfo.CurrentCulture), FontSize = ThemeResources.Size("MicroFontSize"),
                        Foreground = Paint("AccentForegroundBrush"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
                };
                ToolTipService.SetToolTip(badge, threads == 1 ? "1 comentario abierto" : $"{threads} comentarios abiertos");
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(badge, $"Comentarios de la animación de {row.Label}");
                Microsoft.UI.Xaml.Controls.Canvas.SetLeft(badge, 166);
                Microsoft.UI.Xaml.Controls.Canvas.SetTop(badge, y + 2);
                LabelCanvas.Children.Add(badge);
                CommentBadges++;
            }
            if (model is null) continue;

            var keys = summary
                ? AnimationEdit.Keys(model, new HashSet<string> { row.Target }).GroupBy(k => k.Time).Select(g => (Time: g.Key, Refs: (IReadOnlyList<KeyRef>)[.. g])).ToList()
                : (AnimationEdit.Channel(model, row.Target, row.Property, row.Index)?.Keys.Select(k => (Time: k.Time, Refs: (IReadOnlyList<KeyRef>)[new KeyRef(row.Target, row.Property, row.Index, k.Time)])).ToList() ?? []);
            foreach (var (time, refs) in keys)
            {
                double x = _axis.X(time);
                if (x < -KeyRadius || x > w + KeyRadius) continue;
                bool selected = refs.All(anim.Selection.Contains);
                var shape = Diamond(x, cy, KeyRadius, selected ? Paint("AccentBrush") : Paint(summary ? "TextBrush" : "TextMutedBrush"), row.Missing ? Paint("WarningErrorBrush") : stroke);
                KeyCanvas.Children.Add(shape);
                _hits.Add(new Hit(refs, x, cy, 0, shape));
            }
        }

        var head = new Line { StrokeThickness = 2, Stroke = Paint("AccentBrush"), Y1 = 0, Y2 = h, IsHitTestVisible = false };
        KeyCanvas.Children.Add(head);
        _headKeys = head;
    }

    /// <summary>Clic en el nombre de una fila: elige todas sus claves (o, en Curvas, muestra u oculta el canal).</summary>
    private void PickRow(TimelineRow row)
    {
        if (Anim is not { Model: { } model } anim) return;
        if (anim.ShowCurves)
        {
            if (row.Kind == TimelineRowKind.Channel && !_hidden.Remove(ChannelKey(row))) _hidden.Add(ChannelKey(row));
            _valuesFitted = false;
            Redraw(force: true);
            return;
        }

        var keys = row.Kind == TimelineRowKind.Summary
            ? AnimationEdit.Keys(model, new HashSet<string> { row.Target })
            : AnimationEdit.Channel(model, row.Target, row.Property, row.Index)?.Keys.Select(k => new KeyRef(row.Target, row.Property, row.Index, k.Time)) ?? [];
        anim.SelectKeys(keys.ToList());
        Navigated();
    }

    // --- Curvas ---

    private void DrawCurves(AnimationSession anim, IReadOnlyList<TimelineRow> rows, double w, double h)
    {
        CurveCanvas.Children.Clear();
        CurveLabels.Children.Clear();
        var t = anim.Transport;
        var model = anim.Model;
        Brush stroke = Paint("StrokeBrush"), muted = Paint("TextMutedBrush");
        double startX = _axis.X(t.Range.Start), endX = _axis.X(t.Range.End);
        CurveCanvas.Children.Add(Box(Math.Max(0, endX), 0, Math.Max(0, w - endX), h, Paint("BackgroundBrush"), 0.5));
        CurveCanvas.Children.Add(Box(0, 0, Math.Clamp(startX, 0, w), h, Paint("BackgroundBrush"), 0.5));
        foreach (var (ticks, _) in _axis.RulerMarks(w))
            CurveCanvas.Children.Add(Stroke(_axis.X(ticks), 0, _axis.X(ticks), h, stroke));
        double step = _values.GridStep();
        for (double v = Math.Ceiling(_values.Min / step) * step; v <= _values.Max; v += step)
        {
            double y = _values.Y(v);
            CurveCanvas.Children.Add(Stroke(0, y, w, y, Math.Abs(v) < step / 1000 ? muted : stroke));
            CurveCanvas.Children.Add(Text(Number(v), 2, y - 14, "MicroTextStyle", muted));
        }

        if (model is { } m)
            foreach (var marker in m.Markers)
                CurveCanvas.Children.Add(Stroke(_axis.X(marker.Time), 0, _axis.X(marker.Time), h, Paint("GuideMarkerBrush")));

        double labelY = 0;
        foreach (var row in rows)
        {
            if (row.Kind == TimelineRowKind.Summary)
            {
                CurveLabels.Children.Add(Text(row.Label, 8, labelY + 3, "LabelTextStyle", row.Missing ? Paint("WarningErrorBrush") : null, 184));
                labelY += RowHeight;
                continue;
            }

            bool hidden = _hidden.Contains(ChannelKey(row));
            var brush = ChannelBrush(row.Property, row.Index);
            var chip = Box(10, labelY + 6, 10, 10, hidden ? Paint("StrokeBrush") : brush);
            CurveLabels.Children.Add(chip);
            var label = Text(row.Label, 26, labelY + 3, "CaptionTextStyle", hidden ? Paint("TextDisabledBrush") : row.Missing ? Paint("WarningErrorBrush") : null, 160);
            label.IsHitTestVisible = true;
            var current = row;
            label.Tapped += (_, _) => PickRow(current);
            CurveLabels.Children.Add(label);
            labelY += RowHeight;
            if (hidden || model is null || AnimationEdit.Channel(model, row.Target, row.Property, row.Index) is not { } channel) continue;
            DrawChannel(anim, channel, row, brush, w, h);
        }

        var head = new Line { StrokeThickness = 2, Stroke = Paint("AccentBrush"), Y1 = 0, Y2 = h, IsHitTestVisible = false };
        CurveCanvas.Children.Add(head);
        _headCurves = head;
    }

    private void DrawChannel(AnimationSession anim, AnimChannel channel, TimelineRow row, Brush brush, double w, double h)
    {
        var prepared = FCurveEvaluator.Prepare(channel, anim.Transport.Rate, channel.Property == AnimProperties.Visible);
        var line = new Polyline { Stroke = brush, StrokeThickness = 1.5, IsHitTestVisible = false };
        for (double x = 0; x <= w; x += 3)
            line.Points.Add(new Windows.Foundation.Point(x, Math.Clamp(_values.Y(prepared.Evaluate(_axis.Ticks(x))), -1e4, 1e4)));
        CurveCanvas.Children.Add(line);
        foreach (var key in channel.Keys)
        {
            double x = _axis.X(key.Time), y = _values.Y(key.Value);
            if (x < -20 || x > w + 20) continue;
            var reference = new KeyRef(row.Target, row.Property, row.Index, key.Time);
            bool selected = anim.Selection.Contains(reference);
            if (selected && key.Interp == KeyInterpolation.Bezier)
            {
                foreach (var (handle, kind) in new[] { (key.HandleL, 1), (key.HandleR, 2) })
                {
                    double hx = _axis.X((long)handle.Time), hy = _values.Y(handle.Value);
                    var arm = Stroke(x, y, hx, hy, brush);
                    CurveCanvas.Children.Add(arm);
                    var knob = new Ellipse { Width = 8, Height = 8, Fill = Paint("CanvasBrush"), Stroke = brush, StrokeThickness = 1.5, IsHitTestVisible = false };
                    XamlCanvas.SetLeft(knob, hx - 4);
                    XamlCanvas.SetTop(knob, hy - 4);
                    CurveCanvas.Children.Add(knob);
                    _hits.Add(new Hit([reference], hx, hy, kind, knob, arm));
                }
            }

            var dot = new Ellipse { Width = 10, Height = 10, Fill = selected ? Paint("AccentBrush") : brush, Stroke = Paint("TextBrush"), StrokeThickness = selected ? 2 : 0.5, IsHitTestVisible = false };
            XamlCanvas.SetLeft(dot, x - 5);
            XamlCanvas.SetTop(dot, y - 5);
            CurveCanvas.Children.Add(dot);
            _hits.Add(new Hit([reference], x, y, 0, dot));
        }
    }
}
