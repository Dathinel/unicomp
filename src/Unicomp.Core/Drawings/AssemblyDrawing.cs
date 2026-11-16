using System.Globalization;
using System.Numerics;
using Unicomp.Core.Fabrication;
using Unicomp.Core.Mechanics;

namespace Unicomp.Core.Drawings;

/// <summary>
/// Cuánto se aparta cada pieza en la vista explosionada (mm, marco del ensamble). Es la interfaz mínima contra la que se prepara M3.6:
/// el explosionado de verdad (pasos por el eje de cada unión, diseno-cad.md §4.8) lo hace la ronda C4 en otra rama y se enchufa aquí al unir.
/// </summary>
public interface IExplodedLayout
{
    Vector3 Offset(MechPart part, int copy);
}

/// <summary>Sin explosionar: cada pieza en su sitio. shortcut: es lo que hay hasta unir C4; entonces se pasa su explosionado.</summary>
public sealed class Unexploded : IExplodedLayout
{
    public static readonly Unexploded Instance = new();

    public Vector3 Offset(MechPart part, int copy) => Vector3.Zero;
}

/// <summary>Una fila de la lista de piezas (ISO 7573): n.º de la marca, cantidad, nombre, material o norma y designación.</summary>
public sealed record PartsListRow(int Number, int Quantity, string Name, string Material, string Designation, IReadOnlyList<string> PartIds);

/// <summary>
/// Plano de conjunto (diseno-mecanica.md §7.4, M3.6, preparado): isométrica del ensamble (explosionada si el <see cref="IExplodedLayout"/>
/// lo dice), marcas de referencia de ISO 6433 (círculo de 10 mm con su número y línea de referencia con punto) y la lista de piezas de
/// ISO 7573 encima del cajetín, con el encabezado abajo y las filas numeradas hacia arriba.
/// </summary>
public static class AssemblyDrawing
{
    public const double RowHeight = 7, BalloonRadius = 5;
    private static readonly double[] Columns = [12, 14, 64, 45, 45];
    private static readonly string[] Headers = ["N.º", "Cant.", "Nombre", "Material o norma", "Designación"];

    /// <summary>La lista de piezas: una fila por referencia (las comerciales por su id; las demás por pieza), en el orden del montaje.</summary>
    public static List<PartsListRow> PartsList(DrawingContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        var lib = ctx.Materials.With(ctx.Model.Materials);
        var rows = new List<PartsListRow>();
        foreach (var g in ctx.Model.Parts.GroupBy(p => p.Kind == PartKind.Commercial && p.DefinitionId is { } id ? "c:" + id : "p:" + p.Id))
        {
            var p = g.First();
            string material = p.Kind == PartKind.Commercial ? (p.DefinitionId is { } d ? d.Split('-')[0] : "") : lib.Find(p.MaterialId ?? "")?.Name ?? p.MaterialId ?? "";
            string designation = p.Kind switch
            {
                PartKind.Commercial when p.DefinitionId is { } id => MechanicsBom.Designation(ctx.Commercials, id),
                PartKind.Sheet => string.Create(SpanishNumbers.Culture, $"Lámina de {p.NominalThickness:0.##} mm"),
                PartKind.Stock => string.Create(SpanishNumbers.Culture, $"Perfil de {p.Length:0} mm"),
                PartKind.Imported => "Impresa (STL en el .unicomp)",
                _ => ctx.Model.FindDefinition(p.DefinitionId)?.Name ?? "",
            };
            rows.Add(new PartsListRow(rows.Count + 1, g.Sum(x => x.Quantity), p.Kind == PartKind.Commercial ? g.Key[2..] : p.Name, material, designation, [.. g.Select(x => x.Id)]));
        }
        return rows;
    }

    public static DrawingPage Build(DrawingContext ctx, DrawingSheet sheet, IExplodedLayout? layout = null)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(sheet);
        layout ??= Unexploded.Instance;
        var rows = PartsList(ctx);
        var axes = ViewAxes.Standard("z")["iso"];

        // Las mallas de todas las piezas (y sus copias) en el marco del ensamble, con el desplazamiento del explosionado.
        var positions = new List<float>();
        var triangles = new List<uint>();
        var centers = new Dictionary<string, Pt>(StringComparer.Ordinal);
        foreach (var part in ctx.Model.Parts)
        {
            if (PartViews.Mesh(ctx, part) is not var (pos, tri)) continue;
            var poses = new List<Pose> { part.Pose };
            if (part.Copies is { } copies) poses.AddRange(copies);
            for (int c = 0; c < poses.Count; c++)
            {
                var world = MechanicsMesh.World(poses[c]);
                var offset = layout.Offset(part, c);
                uint baseIndex = (uint)(positions.Count / 3);
                double sx = 0, sy = 0;
                for (int i = 0; i < pos.Length / 3; i++)
                {
                    var q = Vector3.Transform(new Vector3(pos[3 * i], pos[3 * i + 1], pos[3 * i + 2]) * 0.001f, world) * 1000 + offset;
                    positions.AddRange([q.X, q.Y, q.Z]);
                    var (x, y, _) = axes.Project(new(q.X, q.Y, q.Z));
                    sx += x;
                    sy += y;
                }
                foreach (uint t in tri) triangles.Add(t + baseIndex);
                int n = pos.Length / 3;
                if (c == 0 && n > 0) centers[part.Id] = new Pt(sx / n, sy / n);
            }
        }
        var iso = new ProjectedView { Name = "iso", Lines = MeshHiddenLines.Project(positions.ToArray(), triangles.ToArray(), axes, hidden: false), Axes = axes };

        // Formato y escala: la isométrica a la izquierda de la lista de piezas (o encima en A4).
        double tableH = RowHeight * (rows.Count + 1);
        var (min, max) = iso.Lines.Bounds();
        double viewW = max.X - min.X, viewH = max.Y - min.Y;
        // Si nada cabe, el formato y la escala pedidos (o A1 a la menor) aunque se salga: el alumno elige otra.
        PaperSize paper = sheet.Paper ?? PaperSize.A1;
        double scale = sheet.Scale ?? DrawingBuilder.Scales[^1];
        bool found = false;
        foreach (var p in sheet.Paper is { } fixedPaper ? [fixedPaper] : Enum.GetValues<PaperSize>())
        {
            var (fx, fy, fw, fh) = SheetFormat.Frame(p);
            double availW = fw - 10 - (fw - TitleBlock.Width >= 120 ? TitleBlock.Width + 10 : 0), availH = fh - TitleBlock.Height - 14 - (fw - TitleBlock.Width >= 120 ? 0 : tableH);
            if (tableH + TitleBlock.Height + 10 > fh) continue;
            foreach (double s in sheet.Scale is { } fixedScale ? [fixedScale] : DrawingBuilder.Scales)
                if (viewW * s + 2 * (BalloonRadius * 2 + 12) <= availW && viewH * s + 2 * (BalloonRadius * 2 + 12) <= availH)
                {
                    (paper, scale, found) = (p, s, true);
                    break;
                }
            if (found) break;
        }

        var (ax, ay, aw, ah) = SheetFormat.Frame(paper);
        bool side = aw - TitleBlock.Width >= 120;
        double regionX1 = side ? ax + aw - TitleBlock.Width - 10 : ax + aw - 5, regionY0 = side ? ay + 5 : ay + TitleBlock.Height + tableH + 8;
        double cx = (ax + 5 + regionX1) / 2, cy = (regionY0 + ay + ah - 5) / 2;
        var origin = new Pt(cx - (min.X + max.X) / 2 * scale, cy - (min.Y + max.Y) / 2 * scale);
        var pv = new PlacedView("iso", origin, scale, new Pt(origin.X + min.X * scale, origin.Y + min.Y * scale), new Pt(origin.X + max.X * scale, origin.Y + max.Y * scale));

        var content = SheetFormat.Border(paper);
        var lines = iso.Lines.Transformed(pv.ToPaper, 0);
        for (int i = 0; i < lines.Circles.Count; i++) lines.Circles[i] = lines.Circles[i] with { R = iso.Lines.Circles[i].R * scale };
        content.Add(lines);
        Balloons(content, rows, centers, pv);
        Table(content, paper, rows);
        var f = sheet.Fields;
        double? mass = ctx.Model.Parts.Select(p => DrawingBuilder.Mass(ctx, p) * p.Quantity).Where(m => m is not null).Sum();
        var title = new TitleBlockData
        {
            Title = f.Title.Length > 0 ? f.Title : "Conjunto", Number = f.Number, Revision = f.Revision, Date = f.Date.Length > 0 ? f.Date : ctx.Today,
            Owner = f.Owner, Status = f.Status, Author = f.Author, Checked = f.Checked, Approved = f.Approved, DocumentType = "Plano de conjunto",
            Material = "Ver lista de piezas", Quantity = (sheet.Quantity ?? 1).ToString(CultureInfo.InvariantCulture), Scale = DrawingPage.ScaleText(scale),
            Mass = mass is > 0 ? string.Create(SpanishNumbers.Culture, $"{mass:0} g") : "", Tolerance = sheet.GeneralTolerance ?? ctx.Model.GeneralTolerance,
        };
        content.Add(TitleBlock.Draw(paper, title));
        return new DrawingPage { Paper = paper, Scale = scale, Content = content, Views = [pv], Title = title };
    }

    /// <summary>Marcas de referencia alrededor de la vista, en el orden del ángulo de cada pieza para que las líneas no se crucen.</summary>
    private static void Balloons(Drawing2D d, List<PartsListRow> rows, Dictionary<string, Pt> centers, PlacedView pv)
    {
        var c = (pv.Min + pv.Max) * 0.5;
        double rx = (pv.Max.X - pv.Min.X) / 2 + BalloonRadius + 8, ry = (pv.Max.Y - pv.Min.Y) / 2 + BalloonRadius + 8;
        var marks = rows.Where(r => r.PartIds.Any(centers.ContainsKey))
            .Select(r => (Row: r, At: pv.ToPaper(centers[r.PartIds.First(centers.ContainsKey)])))
            .Select(m => (m.Row, m.At, Angle: Math.Atan2(m.At.Y - c.Y, m.At.X - c.X)))
            .OrderBy(m => m.Angle).ToList();
        double minStep = 2 * Math.PI / Math.Max(marks.Count, 1);
        double last = double.NegativeInfinity;
        foreach (var (row, at, angle) in marks)
        {
            // Repartidos en ángulo (como mucho uno por sector) sobre la elipse que rodea la vista.
            double a = Math.Max(angle, last + Math.Min(minStep, 2 * BalloonRadius * 1.2 / Math.Max(Math.Min(rx, ry), 1)));
            last = a;
            var b = new Pt(c.X + rx * Math.Cos(a), c.Y + ry * Math.Sin(a));
            var u = (at - b).Unit;
            var edge = b + u * BalloonRadius;
            Pen.Line(d, Layer.Thin, edge.X, edge.Y, at.X, at.Y);
            d.Circles.Add(new Circle(Layer.Thin, b.X, b.Y, BalloonRadius));
            d.Polylines.Add(new Polyline(Layer.Thin, [new Vertex(at.X + 0.5, at.Y, 1), new Vertex(at.X - 0.5, at.Y, 1)], true) { Filled = true });
            Pen.Text(d, Layer.Thin, b.X, b.Y, 5, row.Number.ToString(CultureInfo.InvariantCulture), 0.5);
        }
    }

    /// <summary>La lista de piezas encima del cajetín, 180 mm de ancho, encabezado abajo.</summary>
    private static void Table(Drawing2D d, PaperSize paper, List<PartsListRow> rows)
    {
        var (fx, fy, fw, _) = SheetFormat.Frame(paper);
        double x0 = fx + fw - TitleBlock.Width, y0 = fy + TitleBlock.Height;
        Pen.Rect(d, Layer.Visible, x0, y0, TitleBlock.Width, RowHeight * (rows.Count + 1));
        void Row(double y, IReadOnlyList<string> cells, bool bold)
        {
            double x = x0;
            for (int i = 0; i < Columns.Length; i++)
            {
                Pen.Rect(d, Layer.Thin, x, y, Columns[i], RowHeight);
                Pen.Text(d, Layer.Thin, x + 1.5, y + RowHeight / 2, 2.5, TitleBlock.Fit(cells[i], Columns[i] - 3, 2.5), bold: bold);
                x += Columns[i];
            }
        }
        Row(y0, Headers, true);
        for (int i = 0; i < rows.Count; i++)
        {
            var r = rows[i];
            Row(y0 + RowHeight * (i + 1), [r.Number.ToString(CultureInfo.InvariantCulture), r.Quantity.ToString(CultureInfo.InvariantCulture), r.Name, r.Material, r.Designation], false);
        }
    }
}
