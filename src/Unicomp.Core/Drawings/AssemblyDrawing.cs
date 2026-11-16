using System.Globalization;
using System.Numerics;
using Unicomp.Core.Cad.Kernel;
using Unicomp.Core.Fabrication;
using Unicomp.Core.Mechanics;

namespace Unicomp.Core.Drawings;

/// <summary>Cuánto se aparta cada pieza en la vista explosionada (mm, marco del ensamble).</summary>
public interface IExplodedLayout
{
    Vector3 Offset(MechPart part, int copy);
}

/// <summary>Sin explosionar: cada pieza en su sitio.</summary>
public sealed class Unexploded : IExplodedLayout
{
    public static readonly Unexploded Instance = new();

    public Vector3 Offset(MechPart part, int copy) => Vector3.Zero;
}

/// <summary>
/// El explosionado de C4 (<see cref="ExplodedView"/>) para un conjunto: los pasos del montaje que mueven alguna de sus piezas (D-001: el
/// plano dibuja el mismo explosionado que el 3D) o, si el montaje no tiene ninguno para él, los que se derivan sin guardarlos: los de
/// <see cref="ExplodedView.Auto"/> por sus uniones y, para lo que sigue quieto sin unión que lo saque, <see cref="ExplodedView.Radial"/>.
/// Las copias de una pieza salen con ella.
/// </summary>
public sealed class ModelExplodedLayout : IExplodedLayout
{
    private ModelExplodedLayout(IReadOnlyList<ExplodeStep> steps, bool derived)
    {
        Steps = steps;
        Derived = derived;
        Offsets = ExplodedView.Offsets(new MechanicsModel { Explode = [.. steps] });
    }

    public IReadOnlyList<ExplodeStep> Steps { get; }
    /// <summary>Si los pasos se derivaron (el montaje no tenía pasos para este conjunto).</summary>
    public bool Derived { get; }
    public IReadOnlyDictionary<string, Point3d> Offsets { get; }

    public Vector3 Offset(MechPart part, int copy) =>
        Offsets.TryGetValue(part.Id, out var d) ? new Vector3((float)d.X, (float)d.Y, (float)d.Z) : Vector3.Zero;

    /// <param name="model">El montaje.</param>
    /// <param name="scope">Las piezas del conjunto.</param>
    /// <param name="boxes">La caja de cada pieza armada (mm, ensamble), con sus copias.</param>
    /// <param name="spacing">Lo que se separa cada paso derivado (mm).</param>
    public static ModelExplodedLayout For(MechanicsModel model, IReadOnlyCollection<string> scope, IReadOnlyDictionary<string, (Point3d Min, Point3d Max)> boxes, double spacing = 30)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(boxes);
        var inside = scope.ToHashSet(StringComparer.Ordinal);
        var own = model.Explode.Select(s => s with { Parts = [.. s.Parts.Where(inside.Contains)] }).Where(s => s.Parts.Count > 0).ToList();
        if (own.Count > 0) return new ModelExplodedLayout(own, false);
        var sub = new MechanicsModel
        {
            Parts = [.. model.Parts.Where(p => inside.Contains(p.Id))],
            Joints = [.. model.Joints.Where(j => j.Parts.All(inside.Contains))],
            Mates = [.. model.Mates.Where(m => inside.Contains(m.A.PartId) && (m.B is null || inside.Contains(m.B.PartId)))],
            FlexibleGroups = [.. model.FlexibleGroups],
        };
        var centers = boxes.ToDictionary(kv => kv.Key, kv => Vec.Scale(Vec.Add(kv.Value.Min, kv.Value.Max), 0.5), StringComparer.Ordinal);
        var steps = ExplodedView.Auto(sub, centers, spacing);
        var moved = steps.SelectMany(s => s.Parts).ToHashSet(StringComparer.Ordinal);
        steps.AddRange(ExplodedView.Radial(sub, boxes, [.. inside.Where(id => !moved.Contains(id))], spacing));
        return new ModelExplodedLayout(steps, true);
    }
}

/// <summary>Una fila de la lista de piezas (ISO 7573): n.º de la marca, cantidad, nombre, material o norma y designación.</summary>
public sealed record PartsListRow(int Number, int Quantity, string Name, string Material, string Designation, IReadOnlyList<string> PartIds);

/// <summary>
/// Plano de conjunto (diseno-mecanica.md §7.4, M3.6): isométrica del conjunto explosionado con el explosionado de C4
/// (<see cref="ModelExplodedLayout"/>) y sus líneas de trayectoria a trazo y punto fino, marcas de referencia de ISO 6433 (círculo de
/// 10 mm con su número y línea de referencia con punto) y la lista de piezas de ISO 7573 encima del cajetín, con el encabezado abajo y
/// las filas numeradas hacia arriba. El conjunto es todo el montaje o un subconjunto (<see cref="DrawingSheet.Group"/>).
/// </summary>
public static class AssemblyDrawing
{
    public const double RowHeight = 7, BalloonRadius = 5;
    private static readonly double[] Columns = [12, 14, 64, 45, 45];
    private static readonly string[] Headers = ["N.º", "Cant.", "Nombre", "Material o norma", "Designación"];

    /// <summary>Si la pieza va en el subconjunto <paramref name="group"/> (null: todo el montaje): su grupo es ese o empieza por «group:».</summary>
    public static bool InScope(MechPart part, string? group)
    {
        ArgumentNullException.ThrowIfNull(part);
        return group is null || part.Group == group || part.Group.StartsWith(group + ":", StringComparison.Ordinal);
    }

    /// <summary>
    /// Los subconjuntos que se pueden dibujar aparte, en el orden del montaje: el nombre de cada grupo hasta sus dos puntos («Carro» de
    /// «Carro: cuna»), con al menos dos piezas; ninguno si el montaje entero es uno solo.
    /// </summary>
    public static List<string> Subassemblies(MechanicsModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        var names = model.Parts.Where(p => p.Group.Trim().Length > 0).GroupBy(p => p.Group.Split(':')[0].Trim(), StringComparer.Ordinal)
            .Where(g => g.Key.Length > 0 && g.Count() >= 2).Select(g => g.Key).ToList();
        return names.Count == 1 && model.Parts.All(p => InScope(p, names[0])) ? [] : names;
    }

    /// <summary>
    /// La lista de piezas del conjunto: una fila por referencia (las comerciales por su id; las demás por pieza), en el orden del montaje,
    /// y en la de todo el montaje, los cuerpos de la electrónica (<c>Bodies</c>) por su componente del circuito (sin marca: no tienen malla aquí).
    /// </summary>
    public static List<PartsListRow> PartsList(DrawingContext ctx, string? group = null)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        var lib = ctx.Materials.With(ctx.Model.Materials);
        var rows = new List<PartsListRow>();
        foreach (var g in ctx.Model.Parts.Where(p => InScope(p, group)).GroupBy(p => p.Kind == PartKind.Commercial && p.DefinitionId is { } id ? "c:" + id : "p:" + p.Id))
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
            if (p.Kind == PartKind.Commercial && p.DefinitionId is null) (material, designation) = ("Comprado", p.Notes ?? "");
            rows.Add(new PartsListRow(rows.Count + 1, g.Sum(x => x.Quantity), p.Name, material, designation, [.. g.Select(x => x.Id)]));
        }
        if (group is null)
            foreach (var g in ctx.Model.Bodies.GroupBy(b => ctx.Circuit?.Components.FirstOrDefault(c => c.Reference == b.Reference)?.DefinitionId ?? b.Reference, StringComparer.Ordinal))
                rows.Add(new PartsListRow(rows.Count + 1, g.Count(), g.Key, "Electrónica (circuito)", string.Join(", ", g.Select(b => b.Reference)), []));
        return rows;
    }

    public static DrawingPage Build(DrawingContext ctx, DrawingSheet sheet, IExplodedLayout? layout = null)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(sheet);
        var rows = PartsList(ctx, sheet.Group);
        var axes = ViewAxes.Standard("z")["iso"];
        var scope = ctx.Model.Parts.Where(p => InScope(p, sheet.Group)).ToList();
        if (scope.Count == 0 && sheet.Group is not null) throw new InvalidOperationException($"El subconjunto «{sheet.Group}» ya no tiene piezas en el montaje.");

        var (meshes, boxes) = Assembled(ctx, scope);
        var exploded = layout is null ? ModelExplodedLayout.For(ctx.Model, [.. scope.Select(p => p.Id)], boxes) : null;
        layout ??= exploded!;

        var positions = new List<float>();
        var triangles = new List<uint>();
        var centers = new Dictionary<string, Pt>(StringComparer.Ordinal);
        foreach (var (part, c, pos, tri) in meshes)
        {
            var offset = layout.Offset(part, c);
            uint baseIndex = (uint)(positions.Count / 3);
            double sx = 0, sy = 0;
            for (int i = 0; i < pos.Length / 3; i++)
            {
                var q = new Vector3(pos[3 * i], pos[3 * i + 1], pos[3 * i + 2]) + offset;
                positions.AddRange([q.X, q.Y, q.Z]);
                var (x, y, _) = axes.Project(new(q.X, q.Y, q.Z));
                sx += x;
                sy += y;
            }
            foreach (uint t in tri) triangles.Add(t + baseIndex);
            int n = pos.Length / 3;
            if (c != 0 || n == 0) continue;
            // La marca señala un punto de la pieza: su vértice más cercano al centro de lo proyectado (una pieza hueca no tiene nada en el centro).
            var mid = new Pt(sx / n, sy / n);
            double best = double.MaxValue;
            for (int i = 0; i < n; i++)
            {
                int k = 3 * ((int)baseIndex + i);
                var (x, y, _) = axes.Project(new(positions[k], positions[k + 1], positions[k + 2]));
                double dd = (x - mid.X) * (x - mid.X) + (y - mid.Y) * (y - mid.Y);
                if (dd < best) (best, centers[part.Id]) = (dd, new Pt(x, y));
            }
        }
        var iso = new ProjectedView { Name = "iso", Lines = MeshHiddenLines.Project(positions.ToArray(), triangles.ToArray(), axes, hidden: false), Axes = axes };
        int trails = Trails(iso.Lines, scope, boxes, layout, axes);

        // Formato y escala: la isométrica a la izquierda de la lista de piezas (o encima en A4).
        double tableH = RowHeight * (rows.Count + 1);
        var (vmin, vmax) = iso.Lines.Bounds();
        double viewW = vmax.X - vmin.X, viewH = vmax.Y - vmin.Y;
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
        var origin = new Pt(cx - (vmin.X + vmax.X) / 2 * scale, cy - (vmin.Y + vmax.Y) / 2 * scale);
        var pv = new PlacedView("iso", origin, scale, new Pt(origin.X + vmin.X * scale, origin.Y + vmin.Y * scale), new Pt(origin.X + vmax.X * scale, origin.Y + vmax.Y * scale));

        var content = SheetFormat.Border(paper);
        var lines = iso.Lines.Transformed(pv.ToPaper, 0);
        for (int i = 0; i < lines.Circles.Count; i++) lines.Circles[i] = lines.Circles[i] with { R = iso.Lines.Circles[i].R * scale };
        content.Add(lines);
        Balloons(content, rows, centers, pv, (ax + 5, regionY0, regionX1, ay + ah - 5));
        Table(content, paper, rows);
        var f = sheet.Fields;
        double? mass = scope.Select(p => DrawingBuilder.Mass(ctx, p) * p.Quantity).Where(m => m is not null).Sum();
        var title = new TitleBlockData
        {
            Title = f.Title.Length > 0 ? f.Title : sheet.Group ?? "Conjunto", Number = f.Number, Revision = f.Revision, Date = f.Date.Length > 0 ? f.Date : ctx.Today,
            Owner = f.Owner, Status = f.Status, Author = f.Author, Checked = f.Checked, Approved = f.Approved, DocumentType = "Plano de conjunto",
            Material = "Ver lista de piezas", Quantity = "1", Scale = DrawingPage.ScaleText(scale),
            Mass = mass is > 0 ? string.Create(SpanishNumbers.Culture, $"{mass:0} g") : "", Tolerance = sheet.GeneralTolerance ?? ctx.Model.GeneralTolerance,
        };
        content.Add(TitleBlock.Draw(paper, title));
        int moving = scope.Count(p => layout.Offset(p, 0) != Vector3.Zero);
        string explosion = exploded is null ? $"explosionado dado, {moving} piezas apartadas"
            : exploded.Steps.Count == 0 ? "sin explosionar: no hay nada que apartar"
            : $"{(exploded.Derived ? "explosionado derivado (el montaje no tiene pasos para este conjunto)" : "explosionado del montaje")}: {exploded.Steps.Count} pasos, {moving} piezas apartadas, {trails} trayectorias";
        return new DrawingPage { Paper = paper, Scale = scale, Content = content, Views = [pv], Title = title, Explosion = explosion };
    }

    /// <summary>La caja de cada pieza del conjunto armado, con sus copias (mm, ensamble): lo que usa el explosionado derivado.</summary>
    public static Dictionary<string, (Point3d Min, Point3d Max)> Boxes(DrawingContext ctx, string? group = null)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        return Assembled(ctx, ctx.Model.Parts.Where(p => InScope(p, group))).Boxes;
    }

    /// <summary>Las mallas de las piezas (y sus copias) armadas, en el marco del ensamble, y la caja de cada pieza.</summary>
    private static (List<(MechPart Part, int Copy, float[] Positions, uint[] Triangles)> Meshes, Dictionary<string, (Point3d Min, Point3d Max)> Boxes) Assembled(DrawingContext ctx, IEnumerable<MechPart> scope)
    {
        var meshes = new List<(MechPart Part, int Copy, float[] Positions, uint[] Triangles)>();
        var boxes = new Dictionary<string, (Point3d Min, Point3d Max)>(StringComparer.Ordinal);
        foreach (var part in scope)
        {
            if (PartViews.Mesh(ctx, part) is not var (pos, tri) || pos.Length < 3) continue;
            var poses = new List<Pose> { part.Pose };
            if (part.Copies is { } copies) poses.AddRange(copies);
            var (min, max) = (new Vector3(float.MaxValue), new Vector3(float.MinValue));
            for (int c = 0; c < poses.Count; c++)
            {
                var world = MechanicsMesh.World(poses[c]);
                var q = new float[pos.Length];
                for (int i = 0; i < pos.Length / 3; i++)
                {
                    var v = Vector3.Transform(new Vector3(pos[3 * i], pos[3 * i + 1], pos[3 * i + 2]) * 0.001f, world) * 1000;
                    (q[3 * i], q[3 * i + 1], q[3 * i + 2]) = (v.X, v.Y, v.Z);
                    (min, max) = (Vector3.Min(min, v), Vector3.Max(max, v));
                }
                meshes.Add((part, c, q, tri));
            }
            boxes[part.Id] = (new Point3d(min.X, min.Y, min.Z), new Point3d(max.X, max.Y, max.Z));
        }
        return (meshes, boxes);
    }

    /// <summary>
    /// Las líneas de trayectoria (trazo y punto fino): una por bloque que se mueve junto (las piezas con el mismo desplazamiento), del
    /// centro de su caja armada al de la apartada.
    /// </summary>
    private static int Trails(Drawing2D d, List<MechPart> scope, Dictionary<string, (Point3d Min, Point3d Max)> boxes, IExplodedLayout layout, ViewAxes axes)
    {
        int count = 0;
        foreach (var block in scope.Where(p => boxes.ContainsKey(p.Id)).Select(p => (Part: p, Offset: layout.Offset(p, 0))).Where(x => x.Offset.Length() > 1)
            .GroupBy(x => (MathF.Round(x.Offset.X, 1), MathF.Round(x.Offset.Y, 1), MathF.Round(x.Offset.Z, 1))))
        {
            var bs = block.Select(x => boxes[x.Part.Id]).ToList();
            var c = new Point3d((bs.Min(b => b.Min.X) + bs.Max(b => b.Max.X)) / 2, (bs.Min(b => b.Min.Y) + bs.Max(b => b.Max.Y)) / 2, (bs.Min(b => b.Min.Z) + bs.Max(b => b.Max.Z)) / 2);
            var o = block.First().Offset;
            var (x0, y0, _) = axes.Project(c);
            var (x1, y1, _) = axes.Project(Vec.Add(c, new Point3d(o.X, o.Y, o.Z)));
            Pen.Line(d, Layer.Center, x0, y0, x1, y1);
            count++;
        }
        return count;
    }

    /// <summary>
    /// Marcas de referencia en columnas y filas alrededor de la vista (la colocación automática de SolidWorks): cada una va al lado de la
    /// vista más cercano a la pieza que señala (si ese lado se llena, al siguiente), y en cada lado en el orden de sus piezas, a 1,5 mm
    /// entre círculos: así las líneas de referencia no se cruzan entre sí. <paramref name="region"/> es donde caben (sin la lista ni el cajetín).
    /// </summary>
    private static void Balloons(Drawing2D d, List<PartsListRow> rows, Dictionary<string, Pt> anchors, PlacedView pv, (double X0, double Y0, double X1, double Y1) region)
    {
        const double R = BalloonRadius, Pitch = 2 * R + 1.5, Gap = R + 6;
        var marks = rows.Where(r => r.PartIds.Any(anchors.ContainsKey)).Select(r => (Row: r, At: pv.ToPaper(anchors[r.PartIds.First(anchors.ContainsKey)]))).ToList();
        // Lados: 0 izquierda y 1 derecha (columnas, a lo alto de la región), 2 abajo y 3 arriba (filas, entre las columnas).
        double left = Math.Max(region.X0 + R, pv.Min.X - Gap), right = Math.Min(region.X1 - R, pv.Max.X + Gap);
        double bottom = Math.Max(region.Y0 + R, pv.Min.Y - Gap), top = Math.Min(region.Y1 - R, pv.Max.Y + Gap);
        // Las columnas, a lo alto de la vista; si no caben todas, a lo alto de la región.
        var column = (Lo: bottom, Hi: top);
        var range = new (double Lo, double Hi)[] { column, column, (left + Pitch, right - Pitch), (left + Pitch, right - Pitch) };
        int Capacity(int s) => Math.Max(0, (int)Math.Floor((range[s].Hi - range[s].Lo) / Pitch) + 1);
        if (Enumerable.Range(0, 4).Sum(Capacity) < marks.Count) range[0] = range[1] = (region.Y0 + R, region.Y1 - R);
        double Cost(Pt at, int s) => s switch { 0 => at.X - pv.Min.X, 1 => pv.Max.X - at.X, 2 => at.Y - pv.Min.Y, _ => pv.Max.Y - at.Y };
        var sideOf = marks.Select(m => Enumerable.Range(0, 4).MinBy(s => Cost(m.At, s))).ToArray();
        for (int guard = 0; guard < marks.Count * 4; guard++)
        {
            int full = Enumerable.Range(0, 4).FirstOrDefault(s => sideOf.Count(x => x == s) > Capacity(s), -1);
            if (full < 0) break;
            // Sale la que menos pierde yendo a otro lado con sitio.
            var move = Enumerable.Range(0, marks.Count).Where(i => sideOf[i] == full)
                .SelectMany(i => Enumerable.Range(0, 4).Where(s => s != full && sideOf.Count(x => x == s) < Capacity(s)).Select(s => (I: i, S: s, Loss: Cost(marks[i].At, s) - Cost(marks[i].At, full))))
                .OrderBy(x => x.Loss).FirstOrDefault((I: -1, S: -1, Loss: 0.0));
            if (move.I < 0) break;
            sideOf[move.I] = move.S;
        }
        for (int s = 0; s < 4; s++)
        {
            var mine = Enumerable.Range(0, marks.Count).Where(i => sideOf[i] == s).OrderBy(i => s < 2 ? marks[i].At.Y : marks[i].At.X).ToList();
            if (mine.Count == 0) continue;
            // Lo más cerca posible de su pieza, sin pisarse y dentro del lado: hacia delante y luego hacia atrás.
            var at = mine.Select(i => Math.Clamp(s < 2 ? marks[i].At.Y : marks[i].At.X, range[s].Lo, range[s].Hi)).ToArray();
            for (int k = 1; k < at.Length; k++) at[k] = Math.Max(at[k], at[k - 1] + Pitch);
            at[^1] = Math.Min(at[^1], range[s].Hi);
            for (int k = at.Length - 2; k >= 0; k--) at[k] = Math.Min(at[k], at[k + 1] - Pitch);
            for (int k = 0; k < mine.Count; k++)
            {
                var (row, target) = marks[mine[k]];
                var b = s switch { 0 => new Pt(left, at[k]), 1 => new Pt(right, at[k]), 2 => new Pt(at[k], bottom), _ => new Pt(at[k], top) };
                var edge = b + (target - b).Unit * R;
                Pen.Line(d, Layer.Thin, edge.X, edge.Y, target.X, target.Y);
                d.Circles.Add(new Circle(Layer.Thin, b.X, b.Y, R));
                d.Polylines.Add(new Polyline(Layer.Thin, [new Vertex(target.X + 0.5, target.Y, 1), new Vertex(target.X - 0.5, target.Y, 1)], true) { Filled = true });
                Pen.Text(d, Layer.Thin, b.X, b.Y, 5, row.Number.ToString(CultureInfo.InvariantCulture), 0.5);
            }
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
