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

    public static DrawingPage Build(DrawingContext ctx, DrawingSheet sheet)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(sheet);
        // shortcut: el de conjunto va sin explosionar hasta unir C4 (AssemblyDrawing, M3.6 preparado).
        if (sheet.PartId is null) return AssemblyDrawing.Build(ctx, sheet);
        var part = ctx.Model.Parts.FirstOrDefault(p => p.Id == sheet.PartId)
            ?? throw new InvalidOperationException($"El plano {sheet.Id} es de la pieza {sheet.PartId}, que ya no está en el montaje.");
        var views = PartViews.Build(ctx, part, sheet);
        var design = part.Kind == PartKind.Modeled && ctx.Model.FindDefinition(part.DefinitionId) is { } def && ctx.Modeled?.Invoke(part) is { } res
            ? PartViews.DesignDimensions(def, res) : [];
        var features = views.ToDictionary(v => v.Key, v => ViewFeatures.Of(v.Value, design), StringComparer.Ordinal);

        var used = new HashSet<string>(StringComparer.Ordinal);
        var auto = new List<DrawingDimension>();
        bool round = part.Kind == PartKind.Stock && views.ContainsKey("section") && features["section"].Circles.Count > 0;
        // Las profundidades se acotan una sola vez: primero en la planta, si no en la lateral.
        foreach (string v in new[] { "front", "top", "left", "section", "iso" })
            if (features.TryGetValue(v, out var f)) auto.AddRange(AutoDimensions.For(v, f, views.ContainsKey("top"), used, part.Kind == PartKind.Stock, round));
        var dims = AutoDimensions.Resolve(sheet, features, auto);

        var title = Title(ctx, part, sheet);
        var notes = Notes(ctx, part, sheet);
        // En A4 las notas van encima del cajetín, partidas a su ancho: cuentan sus líneas.
        var (paper, scale, placed) = Layout(sheet, views, dims, notes.Sum(n => Wrap(n, 172, 40).Count));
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
            string label = ViewAxes.Label(pv.Name) + (pv.Name == "section" ? " A–A" : "") + (Math.Abs(pv.Scale - scale) > 1e-12 ? $" ({DrawingPage.ScaleText(pv.Scale)})" : "");
            Pen.Text(content, Layer.Thin, (pv.Min.X + pv.Max.X) / 2, pv.Max.Y + 4, 2.5, label, 0.5);
        }
        foreach (var d in dims)
        {
            var pv = placed.FirstOrDefault(p => p.Name == d.View);
            if (pv is null) continue;
            var target = d.Orphan ? errors : content;
            var box = DrawDimension(target, d, pv, Row(dims, d));
            boxes[d.Id] = box;
        }
        NotesAndSymbols(content, paper, notes, sheet, part);
        var orphans = dims.Where(d => d.Orphan).Select(d => $"Cota {d.Id} ({ViewAxes.Label(d.View)}): lo que medía ya no está en la pieza; bórrela o vuelva a acotar.").ToList();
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
    private static (PaperSize, double, List<PlacedView>) Layout(DrawingSheet sheet, Dictionary<string, ProjectedView> views, IReadOnlyList<ResolvedDimension> dims, int noteLines)
    {
        var papers = sheet.Paper is { } p ? [p] : Enum.GetValues<PaperSize>();
        var scales = sheet.Scale is { } s ? [s] : Scales;
        foreach (bool iso in new[] { true, false })
        {
            if (iso && !views.ContainsKey("iso")) continue;
            foreach (var paper in papers)
                foreach (double scale in scales.Where(x => sheet.Scale is not null || x >= 0.5))
                {
                    if (TryPlace(paper, scale, views, dims, noteLines, iso) is { } placed) return (paper, scale, placed);
                    // La isométrica es de referencia: puede ir a la mitad (lo dice su rótulo) antes que reducir las vistas acotadas.
                    if (iso && TryPlace(paper, scale, views, dims, noteLines, iso, isoScale: scale / 2) is { } half) return (paper, scale, half);
                }
            foreach (double scale in scales.Where(x => x < 0.5))
                if (TryPlace(papers[^1], scale, views, dims, noteLines, iso) is { } placed) return (papers[^1], scale, placed);
        }
        // Ni así: la escala más pequeña, aunque se salga (el alumno elige otra).
        var last = sheet.Scale ?? Scales[^1];
        return (papers[^1], last, TryPlace(papers[^1], last, views, dims, noteLines, false, force: true)!);
    }

    /// <summary>La zona de las vistas: el recuadro menos la franja del cajetín y de las notas.</summary>
    public static (double X0, double Y0, double X1, double Y1) ViewArea(PaperSize paper, int noteLines)
    {
        var (fx, fy, fw, fh) = SheetFormat.Frame(paper);
        double strip = TitleBlock.Height;
        // En A4 no caben las notas al lado del cajetín: van encima.
        if (fw - TitleBlock.Width < 90) strip += 6 + 4.5 * (noteLines + 1);
        return (fx + 5, fy + strip + 6, fx + fw - 5, fy + fh - 8);
    }

    private static List<PlacedView>? TryPlace(PaperSize paper, double s, Dictionary<string, ProjectedView> views, IReadOnlyList<ResolvedDimension> dims, int noteLines, bool iso, bool force = false, double? isoScale = null)
    {
        double si = isoScale ?? s;
        var (ax0, ay0, ax1, ay1) = ViewArea(paper, noteLines);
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
        var u = (q - p).Unit;
        double length = (q - p).Length;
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
        string material = part.Kind == PartKind.Commercial && part.DefinitionId is { } id ? MechanicsBom.Designation(ctx.Commercials, id) : lib.Find(part.MaterialId ?? "")?.Name ?? "";
        string thickness = part.Kind == PartKind.Sheet
            ? (sheet.MeasuredThickness is { } m && Math.Abs(m - part.NominalThickness) > 1e-9 ? string.Create(Es, $"{m:0.##} (nom. {part.NominalThickness:0.##})") : string.Create(Es, $"{sheet.MeasuredThickness ?? part.NominalThickness:0.##} mm"))
            : "";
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
            Quantity = (sheet.Quantity ?? part.Quantity).ToString(CultureInfo.InvariantCulture),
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
        var mat = ctx.Materials.With(ctx.Model.Materials).Find(part.MaterialId ?? "");
        switch (part.Kind)
        {
            case PartKind.Commercial when part.DefinitionId is { } id:
                return MechanicsBom.CommercialMass(ctx.Commercials, id);
            case PartKind.Sheet when mat is not null && part.Profile is not null:
                return MechanicsBom.NetArea(ctx.Model, part) * StrengthChecks.RealThickness(ctx.Model, part) * mat.Density * 1e-6;
            case PartKind.Imported when mat is not null && ctx.Model.MeshOf(part) is { } mesh:
                return Math.Abs(mesh.Volume) * mat.Density * 1e-6;
            case PartKind.Modeled when mat is not null && ctx.Kernel is { } k && ctx.Modeled?.Invoke(part)?.Body?.Shape is { } solid:
                return k.MassProperties(solid).Volume * mat.Density * 1e-6;
            case PartKind.Stock when mat is not null && part.Section is { } s:
                double area = s.Shape switch
                {
                    SectionShape.Rod => Math.PI * s.D * s.D / 4,
                    SectionShape.Tube => Math.PI * (s.D * s.D - (s.D - 2 * s.Wall) * (s.D - 2 * s.Wall)) / 4,
                    SectionShape.Rect => s.B * s.H,
                    _ => s.B * s.H - (s.B - 2 * s.Wall) * (s.H - 2 * s.Wall),
                };
                return area * part.Length * mat.Density * 1e-6;
            default:
                return null;
        }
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
                double w = slots[0].Params?.GetValueOrDefault("width") is { } e ? e.Eval(StrengthChecks.Variables(ctx.Model, part)) : part.NominalThickness;
                notes.Add(string.Create(Es, $"Ranuras de encaje ({slots.Count}): ancho {w:0.##} +0,2/0 sobre el espesor real; el kerf de {ctx.Model.Kerf:0.##} se compensa al cortar."));
            }
        }
        if (part.Kind == PartKind.Modeled && ctx.Modeled?.Invoke(part) is { } r)
            notes.AddRange(r.Features.SelectMany(f => f.Notes).Distinct(StringComparer.Ordinal));
        if (part.Tolerance is { Length: > 0 } own) notes.Add($"Tolerancia propia de la pieza: {own}.");
        if (sheet.Notes.Length > 0) notes.AddRange(sheet.Notes.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        notes.Add("Formato ISO 5457 y cajetín ISO 7200 (equivalentes a NTC 1687 y NTC 1914); acotado ISO 129-1 (NTC 1960).");
        return notes;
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

    private static void NotesAndSymbols(Drawing2D d, PaperSize paper, List<string> notes, DrawingSheet sheet, MechPart part)
    {
        var (fx, fy, fw, _) = SheetFormat.Frame(paper);
        bool beside = fw - TitleBlock.Width >= 90;
        double x = fx + 4, right = beside ? fx + fw - TitleBlock.Width - 4 : fx + fw - 4;
        // Textura superficial general (ISO 1302) arriba a la derecha de las notas; las dos primeras líneas le dejan sitio.
        string finish = (sheet.Roughness is { } ra ? string.Create(Es, $"Ra {ra:0.##}") : "") + (part.Finish.Length > 0 ? (sheet.Roughness is null ? "" : "  ") + part.Finish : "");
        Drawing2D? symbol = finish.Length > 0 ? SheetFormat.SurfaceSymbol(0, 0, finish, sheet.Roughness is not null) : null;
        var (smin, smax) = symbol?.Bounds() ?? default;
        double reserve = symbol is null ? 0 : smax.X - smin.X + 4;
        var lines = new List<string>();
        for (int i = 0; i < notes.Count; i++) lines.AddRange(Wrap($"{i + 1}. {notes[i]}", right - x - 4, lines.Count < 2 ? reserve : 0));
        // Junto al cajetín, desde su borde de arriba hacia abajo; en A4, encima de él con todas sus líneas.
        double y = beside ? fy + TitleBlock.Height - 6 : fy + TitleBlock.Height + 6 + 4.5 * lines.Count;
        if (symbol is not null) d.Add(symbol.Transformed(p => new Pt(p.X + right - smax.X, p.Y + y - 9), 0));
        Pen.Text(d, Layer.Thin, x, y, 2.5, "Notas", bold: true);
        for (int k = 0; k < lines.Count; k++)
            Pen.Text(d, Layer.Thin, x + (lines[k].StartsWith(' ') ? 4 : 0), y - 4.5 * (k + 1), 2.5, lines[k].TrimStart());
    }
}
