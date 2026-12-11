// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using Unicomp.Core.Fabrication;
using Unicomp.Core.Mechanics;

namespace Unicomp.Core.Drawings;

/// <summary>
/// Compone el plano de una pieza (diseno-mecanica.md §7): vistas en primer diedro alineadas (la planta debajo del alzado y la lateral
/// izquierda a su derecha), la isométrica si cabe, la escala de ISO 5455 (NTC 1580) y el formato más pequeños que caben, las cotas
/// automáticas y las del alumno colocadas fuera de la pieza en filas de 7 mm, los ejes de los agujeros, las notas y el cajetín.
/// </summary>
public static class DrawingBuilder
{
    /// <summary>Escalas de ISO 5455, de mayor a menor.</summary>
    public static readonly double[] Scales = [10, 5, 2, 1, 0.5, 0.2, 0.1, 0.05, 0.02, 0.01];

    public const double FirstRow = 10, RowStep = 7, TextHeight = 3.5, Gap = 14;

    private static readonly CultureInfo Es = SpanishNumbers.Culture;

    public static DrawingPage Build(DrawingContext ctx, DrawingSheet sheet, CancellationToken cancel = default)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(sheet);
        if (sheet.PartId is null) return AssemblyDrawing.Build(ctx, sheet);
        var part = ctx.Model.Parts.FirstOrDefault(p => p.Id == sheet.PartId)
            ?? throw new InvalidOperationException($"El plano {sheet.Id} es de la pieza {sheet.PartId}, que ya no está en el montaje.");
        var views = PartViews.Build(ctx, part, sheet, cancel);
        cancel.ThrowIfCancellationRequested();
        var design = part.Kind == PartKind.Modeled && ctx.Model.FindDefinition(part.DefinitionId) is { } def && ctx.Modeled?.Invoke(part) is { } res
            ? PartViews.DesignDimensions(def, res, ctx.Model, part) : [];
        var names = PartViews.RoundNames(ctx, part, sheet, views);
        var features = views.ToDictionary(v => v.Key, v => ViewFeatures.Of(v.Value, design, names.GetValueOrDefault(v.Key)), StringComparer.Ordinal);

        var used = new HashSet<string>(StringComparer.Ordinal);
        var auto = new List<DrawingDimension>();
        bool round = part.Kind == PartKind.Stock && views.ContainsKey("section") && features["section"].Circles.Count > 0;
        // Las profundidades se acotan una sola vez: primero en la planta, si no en la lateral.
        foreach (string v in new[] { "front", "top", "left", "section", "iso" })
            if (features.TryGetValue(v, out var f)) auto.AddRange(AutoDimensions.For(v, f, views.ContainsKey("top"), used, part.Kind == PartKind.Stock, round));
        var dims = AutoDimensions.Resolve(sheet, features, auto);

        var title = Title(ctx, part, sheet);
        var notes = Notes(ctx, part, sheet);
        // Las notas se parten igual que se dibujan: lo que ocupan encima del cajetín (A4, o si no caben a su lado) se quita a las vistas.
        var (paper, scale, placed) = Layout(sheet, views, dims, p => NoteStrip(Notes(p, notes, sheet, part)));
        title = title with { Scale = DrawingPage.ScaleText(scale) };

        var content = SheetFormat.Border(paper);
        content.Add(TitleBlock.Draw(paper, title));
        var errors = new Drawing2D();
        var boxes = new Dictionary<string, (Pt, Pt)>(StringComparer.Ordinal);
        foreach (var pv in placed)
        {
            var view = views[pv.Name];
            content.Add(Scaled(view.Lines.Transformed(pv.ToPaper, 0), view.Lines, pv));
            if (pv.Name is not ("iso" or "section")) CenterMarks(content, view.Lines, pv);
            string label = (view.Title ?? ViewAxes.Label(pv.Name)) + (pv.Name == "section" ? " A–A" : "") + (Math.Abs(pv.Scale - scale) > 1e-12 ? $" ({DrawingPage.ScaleText(pv.Scale)})" : "");
            Pen.Text(content, Layer.Thin, (pv.Min.X + pv.Max.X) / 2, pv.Max.Y + 4, 2.5, label, 0.5);
        }
        if (placed.Any(p => p.Name == "section") && placed.FirstOrDefault(p => p.Name == "front") is { } elevation) CuttingPlane(content, elevation);
        // Las lineales primero: las de agujero (con línea de referencia) buscan luego un hueco que no pise la pieza ni otro texto.
        var taken = placed.Select(pv => (new Pt(pv.Min.X + (pv.Max.X - pv.Min.X) / 2 - 15, pv.Max.Y + 2), new Pt(pv.Min.X + (pv.Max.X - pv.Min.X) / 2 + 15, pv.Max.Y + 6))).ToList();
        foreach (var d in dims.OrderBy(d => d.Kind is DimensionKind.Diameter or DimensionKind.Radius))
        {
            var pv = placed.FirstOrDefault(p => p.Name == d.View);
            if (pv is null) continue;
            var target = d.Orphan ? errors : content;
            var box = d.Kind is DimensionKind.Diameter or DimensionKind.Radius
                ? DrawCallout(target, d, pv, Obstacles(views[pv.Name].Lines, pv), Segments(target.Polylines.Where(p => p.Layer == Layer.Thin), p => p), taken, placed)
                : DrawDimension(target, d, pv, Row(dims, d));
            boxes[d.Id] = box;
            taken.Add(box);
        }
        NotesAndSymbols(content, Notes(paper, notes, sheet, part));
        var orphans = dims.Where(d => d.Orphan).Select(d => $"La cota {d.Text()} de la vista «{ViewAxes.Label(d.View)}» medía algo que ya no está en la pieza: bórrela o vuelva a acotar.").ToList();
        return new DrawingPage
        {
            Paper = paper, Scale = scale, Content = content, Errors = errors, Dimensions = dims, DimensionBoxes = boxes, Views = placed, Orphans = orphans, Title = title,
        };
    }

    // Transformed no cambia los radios: aquí se escalan (y el abultamiento, que no depende de la escala, se conserva).
    private static Drawing2D Scaled(Drawing2D moved, Drawing2D original, PlacedView pv)
    {
        for (int i = 0; i < moved.Circles.Count; i++) moved.Circles[i] = moved.Circles[i] with { R = original.Circles[i].R * pv.Scale };
        return moved;
    }

    private static void CenterMarks(Drawing2D d, Drawing2D lines, PlacedView pv)
    {
        foreach (var c in lines.Circles.Where(c => c.Layer is Layer.Visible or Layer.Hidden))
        {
            var p = pv.ToPaper(c.Center);
            double r = c.R * pv.Scale + 2;
            Pen.Line(d, Layer.Center, p.X - r, p.Y, p.X + r, p.Y);
            Pen.Line(d, Layer.Center, p.X, p.Y - r, p.X, p.Y + r);
        }
    }

    /// <summary>Fila de la cota en su lado: las más cortas cerca de la pieza, para que no se crucen.</summary>
    private static int Row(IReadOnlyList<ResolvedDimension> dims, ResolvedDimension d)
    {
        if (d.Kind is DimensionKind.Diameter or DimensionKind.Radius) return 0;
        var same = dims.Where(o => o.View == d.View && o.Side == d.Side && o.Kind == d.Kind && o.Offset == 0)
            .OrderBy(o => o.Value).ThenBy(o => o.Id, StringComparer.Ordinal).ToList();
        return Math.Max(0, same.IndexOf(d));
    }

    private static (int Below, int Above, int Left, int Right, bool Leaders) Rows(IReadOnlyList<ResolvedDimension> dims, string view)
    {
        var mine = dims.Where(d => d.View == view).ToList();
        int Count(string side) => mine.Count(d => d.Side == side && d.Kind is DimensionKind.Horizontal or DimensionKind.Vertical);
        return (Count("below"), Count("above"), Count("left"), Count("right"), mine.Any(d => d.Kind is DimensionKind.Diameter or DimensionKind.Radius));
    }

    private static double Room(int rows) => rows == 0 ? 3 : FirstRow + RowStep * (rows - 1) + TextHeight + 3;

    /// <summary>Elige formato y escala y coloca las vistas. Prueba de A4 a A1 y de 10:1 a 1:2; si nada cabe, A1 a la escala que quepa.</summary>
    private static (PaperSize, double, List<PlacedView>) Layout(DrawingSheet sheet, Dictionary<string, ProjectedView> views, IReadOnlyList<ResolvedDimension> dims, Func<PaperSize, double> noteStrip)
    {
        var papers = sheet.Paper is { } p ? [p] : Enum.GetValues<PaperSize>();
        var scales = sheet.Scale is { } s ? [s] : Scales;
        foreach (bool iso in new[] { true, false })
        {
            if (iso && !views.ContainsKey("iso")) continue;
            foreach (var paper in papers)
                foreach (double scale in scales.Where(x => sheet.Scale is not null || x >= 0.5))
                {
                    if (TryPlace(paper, scale, views, dims, noteStrip(paper), iso) is { } placed) return (paper, scale, placed);
                    // La isométrica es de referencia: puede ir a la mitad (lo dice su rótulo) antes que reducir las vistas acotadas.
                    if (iso && TryPlace(paper, scale, views, dims, noteStrip(paper), iso, isoScale: scale / 2) is { } half) return (paper, scale, half);
                }
            foreach (double scale in scales.Where(x => x < 0.5))
                if (TryPlace(papers[^1], scale, views, dims, noteStrip(papers[^1]), iso) is { } placed) return (papers[^1], scale, placed);
        }
        // Ni así: la escala más pequeña, aunque se salga (el alumno elige otra).
        var last = sheet.Scale ?? Scales[^1];
        return (papers[^1], last, TryPlace(papers[^1], last, views, dims, noteStrip(papers[^1]), false, force: true)!);
    }

    /// <summary>La zona de las vistas: el recuadro menos la franja del cajetín y, encima de él, la de las notas (<paramref name="noteStrip"/> mm).</summary>
    public static (double X0, double Y0, double X1, double Y1) ViewArea(PaperSize paper, double noteStrip)
    {
        var (fx, fy, fw, fh) = SheetFormat.Frame(paper);
        return (fx + 5, fy + TitleBlock.Height + noteStrip + 6, fx + fw - 5, fy + fh - 8);
    }

    private static List<PlacedView>? TryPlace(PaperSize paper, double s, Dictionary<string, ProjectedView> views, IReadOnlyList<ResolvedDimension> dims, double noteStrip, bool iso, bool force = false, double? isoScale = null)
    {
        double si = isoScale ?? s;
        var (ax0, ay0, ax1, ay1) = ViewArea(paper, noteStrip);
        // Caja de cada vista en el papel, con lo que ocupan sus cotas, relativa al origen de la pieza.
        var box = new Dictionary<string, (double X0, double Y0, double X1, double Y1)>(StringComparer.Ordinal);
        foreach (var (name, v) in views)
        {
            if (name == "iso" && !iso) continue;
            var (min, max) = v.Lines.Bounds();
            var r = Rows(dims, name);
            double lead = r.Leaders ? 14 : 0, k = name == "iso" ? si : s;
            box[name] = (min.X * k - Room(r.Left), min.Y * k - Room(r.Below), max.X * k + Math.Max(Room(r.Right), lead), max.Y * k + Math.Max(Room(r.Above), lead) + 6);
        }
        if (!box.TryGetValue("front", out var front)) return force ? [] : null;
        string side = box.ContainsKey("left") ? "left" : box.ContainsKey("section") ? "section" : "";

        // Fila 1: alzado, lateral y quizá isométrica; fila 2: planta (alineada en x con el alzado) y quizá isométrica.
        double row1Y0 = front.Y0, row1Y1 = front.Y1;
        if (side.Length > 0) (row1Y0, row1Y1) = (Math.Min(row1Y0, box[side].Y0), Math.Max(row1Y1, box[side].Y1));
        double col1X0 = front.X0, col1X1 = front.X1;
        bool top = box.TryGetValue("top", out var tb);
        if (top) (col1X0, col1X1) = (Math.Min(col1X0, tb.X0), Math.Max(col1X1, tb.X1));
        double col1 = col1X1 - col1X0, row1 = row1Y1 - row1Y0, row2 = top ? tb.Y1 - tb.Y0 : 0;
        double sideW = side.Length > 0 ? box[side].X1 - box[side].X0 + Gap : 0;
        double isoW = iso && box.TryGetValue("iso", out var ib) ? ib.X1 - ib.X0 + Gap : 0, isoH = iso ? box["iso"].Y1 - box["iso"].Y0 : 0;

        double areaW = ax1 - ax0, areaH = ay1 - ay0;
        double width = col1 + sideW, height = row1 + (top ? Gap + row2 : 0);
        bool isoInRow1 = iso && width + isoW <= areaW && isoH <= areaH;
        bool isoInRow2 = iso && !isoInRow1 && top && col1 + isoW <= areaW && row1 + Gap + isoH <= areaH;
        if (iso && !isoInRow1 && !isoInRow2) return null;
        if (isoInRow1) (width, height) = (width + isoW, Math.Max(height, isoH));
        if (isoInRow2) (width, height) = (Math.Max(width, col1 + isoW), Math.Max(height, row1 + Gap + isoH));
        if (!force && (width > areaW || height > areaH)) return null;

        // Centrado en la zona.
        double left = ax0 + Math.Max(0, (areaW - width) / 2), topY = ay1 - Math.Max(0, (areaH - height) / 2);
        var placed = new List<PlacedView>();
        void Put(string name, double ox, double oy)
        {
            var (min, max) = views[name].Lines.Bounds();
            double k = name == "iso" ? si : s;
            placed.Add(new PlacedView(name, new Pt(ox, oy), k, new Pt(ox + min.X * k, oy + min.Y * k), new Pt(ox + max.X * k, oy + max.Y * k)));
        }
        double ox1 = left - col1X0, oy1 = topY - row1Y1;
        Put("front", ox1, oy1);
        double sideX = left + col1 + Gap;
        if (side.Length > 0) Put(side, sideX - box[side].X0, oy1);
        if (top) Put("top", ox1, topY - row1 - Gap - tb.Y1);
        if (iso)
        {
            var b = box["iso"];
            if (isoInRow1) Put("iso", sideX + sideW - b.X0, topY - b.Y1);
            else Put("iso", left + col1 + Gap - b.X0, topY - row1 - Gap - b.Y1);
        }
        return placed;
    }

    /// <summary>Lo dibujado de una vista en el papel: sus tramos (los arcos, en 8 cuerdas) y sus círculos.</summary>
    private static (List<(Pt A, Pt B)> Segments, List<(Pt C, double R)> Circles) Obstacles(Drawing2D lines, PlacedView pv) =>
        (Segments(lines.Polylines, pv.ToPaper), [.. lines.Circles.Select(c => (pv.ToPaper(c.Center), c.R * pv.Scale))]);

    /// <summary>Los tramos de unas polilíneas llevados al papel (los arcos, en 8 cuerdas).</summary>
    private static List<(Pt A, Pt B)> Segments(IEnumerable<Polyline> polylines, Func<Pt, Pt> toPaper)
    {
        var segments = new List<(Pt A, Pt B)>();
        foreach (var p in polylines)
            for (int i = 0; i < p.SegmentCount; i++)
            {
                var (va, vb) = p.Segment(i);
                Pt a = toPaper(va.P), b = toPaper(vb.P);
                if (Math.Abs(va.Bulge) < 1e-9 || (b - a).Length < 1e-9)
                {
                    segments.Add((a, b));
                    continue;
                }
                double theta = 4 * Math.Atan(va.Bulge), half = (b - a).Length / 2;
                var center = (a + b) * 0.5 + (b - a).Left.Unit * (half / Math.Tan(theta / 2));
                var prev = a;
                for (int k = 1; k <= 8; k++)
                {
                    double t = theta * k / 8, cos = Math.Cos(t), sin = Math.Sin(t);
                    var q = a - center;
                    var next = center + new Pt(q.X * cos - q.Y * sin, q.X * sin + q.Y * cos);
                    segments.Add((prev, next));
                    prev = next;
                }
            }
        return segments;
    }

    /// <summary>
    /// Cota de un agujero o de un radio con línea de referencia (ISO 129-1): la flecha en la circunferencia y el texto sobre su codo, en una
    /// de las cuatro diagonales a la menor distancia en que el texto no pisa nada de la vista, ni las líneas de las cotas ya puestas
    /// (<paramref name="dimensionLines"/>), ni otro texto ni otra vista, y queda a menos de 14 mm de la suya (lo que <see cref="TryPlace"/>
    /// le guarda). Entre las que caben, la que menos aristas de la pieza cruza con su línea. Si no hay hueco, a 45° como siempre.
    /// </summary>
    private static (Pt, Pt) DrawCallout(Drawing2D d, ResolvedDimension dim, PlacedView pv, (List<(Pt A, Pt B)> Segments, List<(Pt C, double R)> Circles) drawn,
        List<(Pt A, Pt B)> dimensionLines, List<(Pt Min, Pt Max)> taken, IReadOnlyList<PlacedView> views)
    {
        string text = dim.Text();
        double tw = PdfWriter.Width(text) * TextHeight / 0.718;
        var c = pv.ToPaper(dim.A);
        double r = dim.Radius * pv.Scale, first = dim.Kind == DimensionKind.Diameter ? 45 : 60;
        bool Clear(Pt min, Pt max)
        {
            (min, max) = (min - new Pt(0.5, 0.5), max + new Pt(0.5, 0.5));
            bool Overlaps(Pt a0, Pt a1) => a0.X < max.X && min.X < a1.X && a0.Y < max.Y && min.Y < a1.Y;
            if (min.X < pv.Min.X - 14 || max.X > pv.Max.X + 14 || min.Y < pv.Min.Y - 14 || max.Y > pv.Max.Y + 14) return false;
            if (taken.Any(t => Overlaps(t.Min, t.Max)) || views.Any(v => v != pv && Overlaps(v.Min, v.Max))) return false;
            Pt[] corners = [min, new(max.X, min.Y), max, new(min.X, max.Y)];
            bool Inside(Pt p) => p.X >= min.X && p.X <= max.X && p.Y >= min.Y && p.Y <= max.Y;
            foreach (var (a, b) in drawn.Segments.Concat(dimensionLines))
                if (Inside(a) || Inside(b) || Enumerable.Range(0, 4).Any(k => BalloonLayout.SegmentSegment(a, b, corners[k], corners[(k + 1) % 4]) < 1e-9)) return false;
            foreach (var (cc, cr) in drawn.Circles)
            {
                double near = new Pt(Math.Clamp(cc.X, min.X, max.X) - cc.X, Math.Clamp(cc.Y, min.Y, max.Y) - cc.Y).Length;
                double far = corners.Max(p => (p - cc).Length);
                if (near <= cr && far >= cr) return false;
            }
            return true;
        }
        // La de menos cruces con las aristas de la pieza y, a igualdad, la primera (la más corta, en el orden de las diagonales).
        (Pt U, double Extra, int Crossings)? best = null;
        foreach (double ang in new[] { first, 180 - first, -first, first - 180 })
        {
            var u = new Pt(Math.Cos(ang * Math.PI / 180), Math.Sin(ang * Math.PI / 180));
            for (double extra = 3; extra <= 30; extra += 1.5)
            {
                var knee = c + u * (r + extra);
                double x0 = u.X >= 0 ? knee.X : knee.X - tw - 2;
                if (!Clear(new Pt(x0, knee.Y), new Pt(x0 + tw + 2, knee.Y + TextHeight + 1.5))) continue;
                // Desde un poco fuera de la circunferencia: la flecha la toca.
                var from = c + u * (r + 0.2);
                int crossings = drawn.Segments.Count(s => BalloonLayout.SegmentSegment(from, knee, s.A, s.B) < 1e-9);
                if (best is null || crossings < best.Value.Crossings || (crossings == best.Value.Crossings && extra < best.Value.Extra - 1e-9)) best = (u, extra, crossings);
                break;
            }
        }
        if (best is { } b)
        {
            var u = b.U;
            var tip = c + u * r;
            var knee = c + u * (r + b.Extra);
            double x0 = u.X >= 0 ? knee.X : knee.X - tw - 2;
            Pen.Arrow(d, tip.X, tip.Y, -u.X, -u.Y);
            Pen.Line(d, Layer.Thin, tip.X, tip.Y, knee.X, knee.Y);
            Pen.Line(d, Layer.Thin, knee.X, knee.Y, u.X >= 0 ? knee.X + tw + 2 : knee.X - tw - 2, knee.Y);
            Pen.Text(d, Layer.Thin, x0 + 1, knee.Y + 1 + TextHeight / 2, TextHeight, text);
            return (new Pt(x0, knee.Y), new Pt(x0 + tw + 2, knee.Y + TextHeight + 1.5));
        }
        return DrawDimension(d, dim, pv, 0);
    }

    /// <summary>Dibuja una cota en el papel y devuelve la caja de su texto.</summary>
    private static (Pt, Pt) DrawDimension(Drawing2D d, ResolvedDimension dim, PlacedView pv, int row)
    {
        string text = dim.Text();
        double tw = PdfWriter.Width(text) * TextHeight / 0.718;
        if (dim.Kind is DimensionKind.Diameter or DimensionKind.Radius)
        {
            var c = pv.ToPaper(dim.A);
            double r = dim.Radius * pv.Scale;
            double ang = (dim.Kind == DimensionKind.Diameter ? 45 : 60) * Math.PI / 180;
            var u = new Pt(Math.Cos(ang), Math.Sin(ang));
            var tip = c + u * r;
            var knee = c + u * (r + 8);
            Pen.Arrow(d, tip.X, tip.Y, -u.X, -u.Y);
            Pen.Line(d, Layer.Thin, tip.X, tip.Y, knee.X, knee.Y);
            Pen.Line(d, Layer.Thin, knee.X, knee.Y, knee.X + tw + 2, knee.Y);
            Pen.Text(d, Layer.Thin, knee.X + 1, knee.Y + 1 + TextHeight / 2, TextHeight, text);
            return (new Pt(knee.X, knee.Y), new Pt(knee.X + tw + 2, knee.Y + TextHeight + 1.5));
        }

        bool horizontal = dim.Kind == DimensionKind.Horizontal;
        var a = pv.ToPaper(dim.A);
        var b = pv.ToPaper(dim.B);
        double dist = dim.Offset > 0 ? dim.Offset : FirstRow + RowStep * row;
        if (horizontal)
        {
            bool below = dim.Side != "above";
            double y = below ? pv.Min.Y - dist : pv.Max.Y + dist, sign = below ? -1 : 1;
            if (a.X > b.X) (a, b) = (b, a);
            Pen.Line(d, Layer.Thin, a.X, a.Y + sign * 1, a.X, y + sign * 2);
            Pen.Line(d, Layer.Thin, b.X, b.Y + sign * 1, b.X, y + sign * 2);
            return Linear(d, new Pt(a.X, y), new Pt(b.X, y), text, tw, 0);
        }
        else
        {
            bool right = dim.Side != "left";
            double x = right ? pv.Max.X + dist : pv.Min.X - dist, sign = right ? 1 : -1;
            if (a.Y > b.Y) (a, b) = (b, a);
            Pen.Line(d, Layer.Thin, a.X + sign * 1, a.Y, x + sign * 2, a.Y);
            Pen.Line(d, Layer.Thin, b.X + sign * 1, b.Y, x + sign * 2, b.Y);
            return Linear(d, new Pt(x, a.Y), new Pt(x, b.Y), text, tw, 90);
        }
    }

    /// <summary>Línea de cota de p a q con sus flechas y el texto encima (ISO 129-1, método 1): si no cabe, flechas y texto por fuera.</summary>
    private static (Pt, Pt) Linear(Drawing2D d, Pt p, Pt q, string text, double tw, double angle)
    {
        double length = (q - p).Length;
        // Una cota de 0 (dos anclas en la misma línea, o una huérfana sin sus extremos) no tiene dirección propia: la de su tipo.
        var u = length > 1e-9 ? (q - p).Unit : angle == 0 ? new Pt(1, 0) : new Pt(0, 1);
        var n = u.Left;
        bool inside = length >= 8;
        if (inside)
        {
            Pen.Line(d, Layer.Thin, p.X, p.Y, q.X, q.Y);
            Pen.Arrow(d, p.X, p.Y, -u.X, -u.Y);
            Pen.Arrow(d, q.X, q.Y, u.X, u.Y);
        }
        else
        {
            Pen.Line(d, Layer.Thin, p.X - u.X * 5, p.Y - u.Y * 5, q.X + u.X * 5, q.Y + u.Y * 5);
            Pen.Arrow(d, p.X, p.Y, u.X, u.Y);
            Pen.Arrow(d, q.X, q.Y, -u.X, -u.Y);
        }
        // El texto va encima de la línea (a la izquierda del avance) y centrado; si no cabe entre las flechas, después de la segunda.
        bool fits = tw + 2 <= length;
        var mid = fits ? (p + q) * 0.5 : q + u * (6 + tw / 2);
        var at = mid + n * (1 + TextHeight / 2);
        Pen.Text(d, Layer.Thin, at.X, at.Y, TextHeight, text, 0.5, angle);
        var half = angle == 0 ? new Pt(tw / 2, TextHeight / 2 + 0.5) : new Pt(TextHeight / 2 + 0.5, tw / 2);
        return (at - half, at + half);
    }

    private static TitleBlockData Title(DrawingContext ctx, MechPart part, DrawingSheet sheet)
    {
        var f = sheet.Fields;
        var lib = ctx.Materials.With(ctx.Model.Materials);
        string material = part.Kind == PartKind.Commercial && part.DefinitionId is { } id ? MechanicsBom.Designation(ctx.Commercials, id) : MechanicsBom.MaterialOf(part, lib, ctx.Commercials)?.Name ?? "";
        // El espesor real es el de la pieza (el mismo de la masa, las cotas y las ranuras: una sola verdad, D-018).
        double real = part.Kind == PartKind.Sheet ? StrengthChecks.RealThickness(ctx.Model, part) : 0;
        string thickness = part.Kind != PartKind.Sheet ? ""
            : Math.Abs(real - part.NominalThickness) > 1e-9 ? string.Create(Es, $"{real:0.##} mm (nom. {part.NominalThickness:0.##})")
            : string.Create(Es, $"{real:0.##} mm");
        string tol = sheet.GeneralTolerance ?? ctx.Model.GeneralTolerance;
        return new TitleBlockData
        {
            Title = f.Title.Length > 0 ? f.Title : part.Name,
            Number = f.Number,
            Revision = f.Revision,
            Date = f.Date.Length > 0 ? f.Date : ctx.Today,
            Owner = f.Owner,
            Status = f.Status,
            Author = f.Author,
            Checked = f.Checked,
            Approved = f.Approved,
            Material = material,
            Thickness = thickness,
            Process = ProcessName(part.Process),
            Mass = Mass(ctx, part) is { } g ? string.Create(Es, $"{g:0.#} g") : "",
            Quantity = part.Quantity.ToString(CultureInfo.InvariantCulture),
            Finish = part.Finish,
            Tolerance = tol,
        };
    }

    public static string ProcessName(Process p) => p switch
    {
        Process.Laser => "Corte láser",
        Process.CncRouter => "Fresado CNC",
        Process.HandCut => "Corte a mano",
        Process.Fdm => "Impresión FDM",
        Process.Saw => "Corte con sierra",
        _ => "Comprada",
    };

    /// <summary>Masa de una pieza en g (null sin material o sin geometría).</summary>
    public static double? Mass(DrawingContext ctx, MechPart part)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(part);
        var lib = ctx.Materials.With(ctx.Model.Materials);
        if (part.Kind == PartKind.Modeled)
            return lib.Find(part.MaterialId ?? "") is { } mat && ctx.Kernel is { } k && ctx.Modeled?.Invoke(part)?.Body?.Shape is { } solid ? k.MassProperties(solid).Volume * mat.Density * 1e-6 : null;
        return MechanicsBom.UnitMass(ctx.Model, part, lib, ctx.Commercials);
    }

    private static List<string> Notes(DrawingContext ctx, MechPart part, DrawingSheet sheet)
    {
        string tol = sheet.GeneralTolerance ?? ctx.Model.GeneralTolerance;
        var notes = new List<string> { "Cotas en mm. Proyección en primer diedro (ISO 5456-2, NTC 1777)." };
        if (GeneralTolerance.ClassOf(tol) is { } cls)
            notes.Add($"Tolerancias generales {tol} salvo indicación: {GeneralTolerance.Summary(cls)}.");
        if (part.Kind == PartKind.Sheet)
        {
            var slots = ctx.Model.Joints.Where(j => j.Kind == JointKind.Slot && j.Parts.Count > 0 && j.Parts[0] == part.Id).ToList();
            if (slots.Count > 0)
            {
                // Lo mismo que mide la comprobación de encaje (§5.1): la ranura dibujada contra el espesor real de la pestaña.
                var slot = slots[0];
                double w = (slot.Params?.GetValueOrDefault("width") ?? Expr.Parse("T")).Eval(StrengthChecks.Variables(ctx.Model, part));
                var tab = slot.Parts.Count > 1 ? ctx.Model.Parts.FirstOrDefault(p => p.Id == slot.Parts[1]) : null;
                notes.Add(tab is null
                    ? string.Create(Es, $"Ranuras de encaje ({slots.Count}): ancho {w:0.##} mm +0,2/0; el kerf de {ctx.Model.Kerf:0.##} mm se compensa al cortar.")
                    : string.Create(Es, $"Ranuras de encaje ({slots.Count}): ancho {w:0.##} mm, con juego de 0 a 0,2 mm sobre el espesor real de {tab.Name} ({StrengthChecks.RealThickness(ctx.Model, tab):0.##} mm); el kerf de {ctx.Model.Kerf:0.##} mm se compensa al cortar."));
            }
        }
        if (part.Kind == PartKind.Modeled && ctx.Modeled?.Invoke(part) is { } r)
        {
            notes.AddRange(r.Features.SelectMany(f => f.Notes).Distinct(StringComparer.Ordinal));
            notes.AddRange(BendTable(r.Flats));
        }
        if (part.Tolerance is { Length: > 0 } own) notes.Add($"Tolerancia propia de la pieza: {own}.");
        if (sheet.Notes.Length > 0) notes.AddRange(sheet.Notes.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        notes.Add("Formato ISO 5457 y cajetín ISO 7200 (equivalentes a NTC 1687 y NTC 1914); acotado ISO 129-1 (NTC 1960).");
        return notes;
    }

    /// <summary>La tabla de dobleces (diseno-cad.md §5.2): el desarrollo y, por doblez, sentido, ángulo, radio interior, K, BA y BD.</summary>
    internal static IEnumerable<string> BendTable(IReadOnlyList<Cad.SheetFlat> flats)
    {
        foreach (var f in flats.Where(f => f.Bends.Count > 0))
        {
            var (min, max) = f.Drawing.Bounds();
            yield return string.Create(Es, $"Desarrollo de {f.Name}: {max.X - min.X:0.##} × {max.Y - min.Y:0.##} mm en chapa de {f.Thickness:0.##} mm; BA = θ·(R + K·T). Tabla de dobleces:");
            int n = 0;
            foreach (var b in f.Bends)
                yield return string.Create(Es, $"  D{++n}: {(b.Angle >= 0 ? "arriba" : "abajo")} {Math.Abs(b.Angle):0.#}°, R {b.Radius:0.##} mm, K {b.K:0.###}, BA {b.Allowance:0.###} mm, BD {(double.IsFinite(b.Deduction) ? b.Deduction.ToString("0.###", Es) + " mm" : "—")}, línea de ({b.A.X - min.X:0.##}; {b.A.Y - min.Y:0.##}) a ({b.B.X - min.X:0.##}; {b.B.Y - min.Y:0.##}).");
        }
    }

    /// <summary>Parte una nota en líneas que caben (las de continuación empiezan con espacio y van sangradas); las dos primeras dejan sitio al símbolo.</summary>
    internal static List<string> Wrap(string text, double width, double firstLinesReserve = 0)
    {
        double body = 2.5 / 0.718;
        var lines = new List<string>();
        string current = "";
        foreach (string word in text.Split(' '))
        {
            double room = width - (lines.Count < 2 ? firstLinesReserve : 0) - (lines.Count > 0 ? 4 : 0);
            string next = current.Length == 0 ? word : current + " " + word;
            if (current.Length > 0 && PdfWriter.Width(next) * body > room)
            {
                lines.Add((lines.Count > 0 ? " " : "") + current);
                current = word;
            }
            else current = next;
        }
        if (current.Length > 0) lines.Add((lines.Count > 0 ? " " : "") + current);
        return lines;
    }

    /// <summary>
    /// Las notas ya partidas y dónde van: <c>Y</c> es la línea base del rótulo «Notas»; <c>Strip</c>, lo que ocupan encima del cajetín
    /// (0 si van a su lado).
    /// </summary>
    internal sealed record NoteBlock(List<string> Lines, bool Beside, double X, double Right, double Y, double Strip, Drawing2D? Symbol, Pt SymbolMax);

    internal const double NoteLine = 4.5;

    /// <summary>
    /// Parte las notas con el mismo ancho, el mismo número delante y la misma reserva para el símbolo de acabado con que se dibujan. Junto al
    /// cajetín si el formato deja sitio (A3 y mayores) y caben en su alto; si no, encima de él, en una franja que se quita a las vistas.
    /// </summary>
    internal static NoteBlock Notes(PaperSize paper, List<string> notes, DrawingSheet sheet, MechPart part)
    {
        var (fx, fy, fw, _) = SheetFormat.Frame(paper);
        double x = fx + 4;
        // Textura superficial general (ISO 1302) arriba a la derecha de las notas; las dos primeras líneas le dejan sitio.
        string finish = (sheet.Roughness is { } ra ? string.Create(Es, $"Ra {ra:0.##}") : "") + (part.Finish.Length > 0 ? (sheet.Roughness is null ? "" : "  ") + part.Finish : "");
        Drawing2D? symbol = finish.Length > 0 ? SheetFormat.SurfaceSymbol(0, 0, finish, sheet.Roughness is not null) : null;
        var (smin, smax) = symbol?.Bounds() ?? default;
        double reserve = symbol is null ? 0 : smax.X - smin.X + 4;
        List<string> Split(double right)
        {
            var lines = new List<string>();
            for (int i = 0; i < notes.Count; i++) lines.AddRange(Wrap($"{i + 1}. {notes[i]}", right - x - 4, lines.Count < 2 ? reserve : 0));
            return lines;
        }
        // Desde la línea base del rótulo: hacia abajo las líneas (o el símbolo, que baja 9 mm), hacia arriba el rótulo (o el símbolo).
        double Below(int n) => Math.Max(NoteLine * n, symbol is null ? 0 : 9 - smin.Y) + 1.5;
        double above = Math.Max(3, symbol is null ? 0 : smax.Y - 9);
        bool beside = fw - TitleBlock.Width >= 90;
        double right = beside ? fx + fw - TitleBlock.Width - 4 : fx + fw - 4;
        var split = Split(right);
        if (beside && above + Below(split.Count) + 3 > TitleBlock.Height)
        {
            beside = false;
            right = fx + fw - 4;
            split = Split(right);
        }
        double y = beside ? fy + TitleBlock.Height - 1.5 - above : fy + TitleBlock.Height + 6 + Below(split.Count);
        double strip = beside ? 0 : 6 + Below(split.Count) + above;
        return new NoteBlock(split, beside, x, right, y, strip, symbol, smax);
    }

    internal static double NoteStrip(NoteBlock block) => block.Strip;

    private static void NotesAndSymbols(Drawing2D d, NoteBlock b)
    {
        if (b.Symbol is { } symbol) d.Add(symbol.Transformed(p => new Pt(p.X + b.Right - b.SymbolMax.X, p.Y + b.Y - 9), 0));
        Pen.Text(d, Layer.Thin, b.X, b.Y, 2.5, "Notas", bold: true);
        for (int k = 0; k < b.Lines.Count; k++)
            Pen.Text(d, Layer.Thin, b.X + (b.Lines[k].StartsWith(' ') ? 4 : 0), b.Y - NoteLine * (k + 1), 2.5, b.Lines[k].TrimStart());
    }

    /// <summary>
    /// La traza del plano de corte de la sección A–A en el alzado (ISO 128-44): trazo largo y punto fino, grueso en los extremos, con las
    /// flechas en el sentido de la mirada (la sección va a la derecha, primer diedro: se mira hacia +x) y la letra junto a cada una.
    /// </summary>
    private static void CuttingPlane(Drawing2D d, PlacedView elevation)
    {
        // A tres cuartos del largo: en el centro pisaría el rótulo de la vista; el perfil es igual en todo su largo.
        double x = elevation.Min.X + 0.75 * (elevation.Max.X - elevation.Min.X);
        double y0 = elevation.Min.Y - 6, y1 = elevation.Max.Y + 6;
        Pen.Line(d, Layer.Center, x, y0 + 5, x, y1 - 5);
        foreach (var (yEnd, yIn) in new[] { (y0, y0 + 5), (y1, y1 - 5) })
        {
            Pen.Line(d, Layer.Visible, x, yEnd, x, yIn);
            Pen.Line(d, Layer.Thin, x, yEnd, x + 6, yEnd);
            Pen.Arrow(d, x + 6, yEnd, 1, 0);
            Pen.Text(d, Layer.Thin, x + 8, yEnd + 1.2, 3.5, "A");
        }
    }
}
