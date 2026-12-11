// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using System.Numerics;
using System.Text.Json;
using System.Text.RegularExpressions;
using Unicomp.Core.Cad.Kernel;
using Unicomp.Core.Fabrication;
using Unicomp.Core.Mechanics;
using Unicomp.Core.Serialization;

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
        var steps = ExplodedView.Auto(sub, centers, spacing, boxes);
        var moved = steps.SelectMany(s => s.Parts).ToHashSet(StringComparer.Ordinal);
        steps.AddRange(ExplodedView.Radial(sub, boxes, [.. inside.Where(id => !moved.Contains(id))], spacing));
        return new ModelExplodedLayout(steps, true);
    }
}

/// <summary>Una fila de la lista de piezas (ISO 7573): n.º de la marca, cantidad, nombre, material o norma y designación.</summary>
public sealed record PartsListRow(int Number, int Quantity, string Name, string Material, string Designation, IReadOnlyList<string> PartIds);

/// <summary>La lista de piezas ya compuesta: el ancho de cada columna, las líneas de cada celda (fila 0, el encabezado) y el alto de cada fila (mm).</summary>
public sealed record PartsTable(IReadOnlyList<double> Widths, IReadOnlyList<IReadOnlyList<IReadOnlyList<string>>> Cells, IReadOnlyList<double> Heights);

/// <summary>
/// Plano de conjunto (diseno-mecanica.md §7.4, M3.6): isométrica del conjunto explosionado con el explosionado de C4
/// (<see cref="ModelExplodedLayout"/>) y sus líneas de trayectoria a trazo y punto fino, marcas de referencia de ISO 6433 (círculo de
/// 10 mm con su número y línea de referencia con punto) y la lista de piezas de ISO 7573 encima del cajetín, con el encabezado abajo y
/// las filas numeradas hacia arriba. El conjunto es todo el montaje o un subconjunto (<see cref="DrawingSheet.Group"/>).
/// </summary>
public static partial class AssemblyDrawing
{
    /// <summary>Alto de una fila de una línea, paso entre líneas de una celda partida y radio de las marcas (mm).</summary>
    public const double RowHeight = 7, LinePitch = 3.75, BalloonRadius = 5;
    private const double TextHeight = 2.5, CellPad = 1.5;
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
    /// La lista de piezas del conjunto: una fila por referencia, en el orden del montaje: las comerciales por su id y las demás por pieza,
    /// salvo las iguales (como las instancias de un mismo archivo en SolidWorks: solo cambian el id, el número del final del nombre, el
    /// sitio y las copias), que van juntas con el nombre sin el número. En la de todo el montaje, además, los cuerpos de la electrónica
    /// (<c>Bodies</c>) por su componente del circuito (sin marca: no tienen malla aquí).
    /// </summary>
    public static List<PartsListRow> PartsList(DrawingContext ctx, string? group = null)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        var lib = ctx.Materials.With(ctx.Model.Materials);
        var rows = new List<PartsListRow>();
        foreach (var g in ctx.Model.Parts.Where(p => InScope(p, group)).GroupBy(SameKey, StringComparer.Ordinal))
        {
            var p = g.First();
            var (material, designation) = Describe(ctx, lib, p);
            var names = g.Select(x => x.Name).Distinct(StringComparer.Ordinal).ToList();
            var bases = names.Select(BaseName).Distinct(StringComparer.Ordinal).ToList();
            string name = names.Count == 1 ? p.Name : bases.Count == 1 ? bases[0] : CommonWords(names) is { Length: > 0 } common ? common : p.Name;
            // ISO 7573: si la pieza tiene su plano, la designación es su número.
            if (p.Kind != PartKind.Commercial && ctx.Model.Sheets.FirstOrDefault(s => s.PartId is { } id && g.Any(x => x.Id == id) && s.Fields.Number.Trim().Length > 0) is { } own)
                designation = "Plano " + own.Fields.Number.Trim();
            if (designation.Length > 0) designation = char.ToUpper(designation[0], SpanishNumbers.Culture) + designation[1..];
            rows.Add(new PartsListRow(rows.Count + 1, g.Sum(x => x.Quantity), name, material, designation, [.. g.Select(x => x.Id)]));
            // Si otra fila lleva el mismo nombre de base («Plato 1» y los platos 2 a 7, que son iguales entre sí), la de las iguales dice cuáles.
            if (names.Count > 1 && bases.Count == 1)
            {
                var numbers = names.Select(x => int.TryParse(x[BaseName(x).Length..], NumberStyles.Integer, CultureInfo.InvariantCulture, out int k) ? k : -1).Order().ToList();
                if (numbers[0] >= 0 && ctx.Model.Parts.Any(o => InScope(o, group) && BaseName(o.Name) == name && !g.Contains(o)))
                    rows[^1] = rows[^1] with
                    {
                        Name = numbers[^1] - numbers[0] == numbers.Count - 1 ? $"{name} {numbers[0]} a {numbers[^1]}" : $"{name} {string.Join(", ", numbers)}",
                    };
            }
        }
        // Los nombres de archivo («remache_10_5», «pared_cuna_izq») se leen como denominación: sin guiones bajos y con mayúscula.
        for (int i = 0; i < rows.Count; i++) rows[i] = rows[i] with { Name = Readable(rows[i].Name) };
        if (group is null)
            foreach (var g in ctx.Model.Bodies.GroupBy(b => ctx.Circuit?.Components.FirstOrDefault(c => c.Reference == b.Reference)?.DefinitionId ?? b.Reference, StringComparer.Ordinal))
                rows.Add(new PartsListRow(rows.Count + 1, g.Count(), g.Key, "Electrónica (circuito)", string.Join(", ", g.Select(b => b.Reference)), []));
        return rows;
    }

    private static string Readable(string name)
    {
        name = string.Join(' ', name.Replace('_', ' ').Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return name.Length == 0 ? name : char.ToUpper(name[0], SpanishNumbers.Culture) + name[1..];
    }

    private static string SameKey(MechPart p) => p.Kind == PartKind.Commercial && p.DefinitionId is { } id ? "c:" + id
        : "p:" + JsonSerializer.Serialize(p with { Id = "", Name = BaseName(p.Name), Pose = default, Copies = null, Quantity = 1 }, AssemblyJsonContext.Default.MechPart);

    /// <summary>Las palabras con que empiezan todos («Tuerca M3 (rodillos guía)» y «Tuerca M3 (rueda loca)» → «Tuerca M3»).</summary>
    private static string CommonWords(List<string> names)
    {
        var words = names[0].Split(' ');
        int k = 0;
        while (k < words.Length && names.All(n => n.Split(' ') is var w && w.Length > k && w[k] == words[k])) k++;
        return string.Join(' ', words.Take(k));
    }

    /// <summary>El nombre sin el número de la copia del final («Pincho del rotor 2» → «Pincho del rotor»).</summary>
    private static string BaseName(string name) => TrailingNumber().Replace(name, "");

    [GeneratedRegex(@"\s+\d+$")]
    private static partial Regex TrailingNumber();

    /// <summary>«Material o norma» y «Designación» de una pieza (ISO 7573).</summary>
    private static (string Material, string Designation) Describe(DrawingContext ctx, MaterialLibrary lib, MechPart p)
    {
        if (p.Kind == PartKind.Commercial)
            return p.DefinitionId is { } id ? (MechanicsBom.Standard(ctx.Commercials, lib, id), MechanicsBom.Designation(ctx.Commercials, id)) : ("Comprado", p.Notes);
        // Lo que se compra hecho sin material propio (los platos, el fidget spinner, la media pelota): como en la lista de materiales.
        if (p.Process == Process.Bought && p.MaterialId is null && p.Kind is PartKind.Sheet or PartKind.Imported)
            return ("Objeto de uso", p.Notes.Split(';')[0].Trim());
        string material = lib.Find(p.MaterialId ?? "")?.Name ?? p.MaterialId ?? "";
        return (material, p.Kind switch
        {
            PartKind.Sheet => string.Create(SpanishNumbers.Culture, $"Lámina de {p.NominalThickness:0.##} mm"),
            PartKind.Stock => string.Create(SpanishNumbers.Culture, $"Perfil de {p.Length:0} mm"),
            PartKind.Imported => p.Process == Process.Fdm ? "Impresa (STL en el .unicomp)" : "Malla importada (STL en el .unicomp)",
            _ => ctx.Model.FindDefinition(p.DefinitionId)?.Name ?? "",
        });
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
        // El dueño de cada triángulo (índice de su pieza en el conjunto): lo que las marcas usan para saber qué se ve de cada pieza.
        var ownerOf = scope.Select((p, i) => (p.Id, i)).DistinctBy(x => x.Id).ToDictionary(x => x.Id, x => x.i, StringComparer.Ordinal);
        var triangleOwner = new List<int>();
        foreach (var (part, c, pos, tri) in meshes)
        {
            triangleOwner.AddRange(Enumerable.Repeat(ownerOf[part.Id], tri.Length / 3));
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
        double tableH = TableHeight(rows);
        var (vmin, vmax) = iso.Lines.Bounds();
        double viewW = vmax.X - vmin.X, viewH = vmax.Y - vmin.Y;
        // Los formatos en que cabe, cada uno con la mayor escala que cabe; si ninguno, el formato y la escala pedidos (o A1 a la menor)
        // aunque se salga: el alumno elige otra.
        var options = new List<(PaperSize Paper, double Scale)>();
        foreach (var p in sheet.Paper is { } fixedPaper ? [fixedPaper] : Enum.GetValues<PaperSize>())
        {
            var (fx, fy, fw, fh) = SheetFormat.Frame(p);
            double availW = fw - 10 - (fw - TitleBlock.Width >= 120 ? TitleBlock.Width + 10 : 0), availH = fh - TitleBlock.Height - 14 - (fw - TitleBlock.Width >= 120 ? 0 : tableH);
            if (tableH + TitleBlock.Height + 10 > fh) continue;
            foreach (double s in sheet.Scale is { } fixedScale ? [fixedScale] : DrawingBuilder.Scales)
                if (viewW * s + 2 * (BalloonRadius * 2 + 12) <= availW && viewH * s + 2 * (BalloonRadius * 2 + 12) <= availH)
                {
                    options.Add((p, s));
                    break;
                }
        }
        if (options.Count == 0) options.Add((sheet.Paper ?? PaperSize.A1, sheet.Scale ?? DrawingBuilder.Scales[^1]));
        // El formato menor en que todas las marcas encuentran sitio: si en uno se aprietan tanto que alguna pisa algo, el siguiente.
        var laid = Lay(options[0].Paper, options[0].Scale);
        for (int k = 1; k < options.Count && laid.Problems.Any(p => !p.Hidden); k++)
            if (Lay(options[k].Paper, options[k].Scale) is var next && next.Problems.Count(p => !p.Hidden) < laid.Problems.Count(p => !p.Hidden)) laid = next;
        var (paper, scale, pv, content, buffer, balloons, problems) = laid;
        string Names(BalloonMark m) => string.Join(", ", m.Numbers.Select(k => $"{k} ({rows[k - 1].Name})"));
        var warnings = problems.Select(p => p.Hidden
            ? $"La pieza {Names(p.Mark)} queda tapada del todo en la isométrica y va sin marca (sigue en la lista de piezas): para marcarla haría falta otra vista o un detalle."
            : $"La marca {Names(p.Mark)} no encontró un hueco libre y pisa algo del dibujo: pruebe un formato mayor con una escala mayor.").ToList();
        DrawBalloons(content, balloons);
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
        return new DrawingPage { Paper = paper, Scale = scale, Content = content, Views = [pv], Title = title, Explosion = explosion, Balloons = balloons, Warnings = warnings, Picks = buffer };

        // La vista en el papel con sus marcas.
        (PaperSize Paper, double Scale, PlacedView View, Drawing2D Content, PickBuffer Buffer, List<Balloon> Balloons, List<BalloonProblem> Problems) Lay(PaperSize paper, double scale)
        {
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
            (double X0, double Y0, double X1, double Y1) region = (ax + 5, regionY0, regionX1, ay + ah - 5);
            // Solo alrededor de la vista: más allá no hay nada dibujado y las marcas no se van tan lejos.
            const double around = BalloonLayout.Reach + 3 * BalloonRadius;
            var buffer = new PickBuffer(Math.Max(region.X0, pv.Min.X - around), Math.Max(region.Y0, pv.Min.Y - around), Math.Min(region.X1, pv.Max.X + around), Math.Min(region.Y1, pv.Max.Y + around));
            var paperPoints = new Pt[positions.Count / 3];
            var depth = new double[paperPoints.Length];
            for (int i = 0; i < paperPoints.Length; i++)
            {
                var (x, y, z) = axes.Project(new(positions[3 * i], positions[3 * i + 1], positions[3 * i + 2]));
                (paperPoints[i], depth[i]) = (pv.ToPaper(new Pt(x, y)), z);
            }
            for (int t = 0; t < triangleOwner.Count; t++)
            {
                uint a = triangles[3 * t], b = triangles[3 * t + 1], c = triangles[3 * t + 2];
                buffer.Triangle(paperPoints[a], depth[a], paperPoints[b], depth[b], paperPoints[c], depth[c], triangleOwner[t]);
            }
            foreach (var trail in lines.Polylines.Where(p => p.Layer == Layer.Center))
                for (int s = 0; s < trail.SegmentCount; s++) buffer.Segment(trail.Segment(s).A.P, trail.Segment(s).B.P);
            buffer.Finish();
            // Una marca por fila con malla (la pila, por su primera fila: el tornillo).
            var marks = new List<BalloonMark>();
            Pt? At(PartsListRow r) => r.PartIds.FirstOrDefault(centers.ContainsKey) is { } id ? pv.ToPaper(centers[id]) : null;
            // Lo que no está junto al tornillo en el papel (la tuerca apartada en el carro) lleva su propia marca.
            var stacks = new List<List<PartsListRow>>();
            foreach (var stack in Stacks(ctx, rows))
            {
                var near = stack.Where(r => r == stack[0] || (At(r) is { } p && At(stack[0]) is { } q && (p - q).Length <= 15)).ToList();
                stacks.Add(near);
                stacks.AddRange(stack.Except(near).Select(r => new List<PartsListRow> { r }));
            }
            foreach (var stack in stacks)
                if (stack[0].PartIds.Any(centers.ContainsKey))
                    marks.Add(new BalloonMark([.. stack.Select(r => r.Number)], [.. stack[0].PartIds.Where(ownerOf.ContainsKey).Select(id => ownerOf[id])]));
            var problems = new List<BalloonProblem>();
            var balloons = BalloonLayout.Place(buffer, marks, region, new Pt((pv.Min.X + pv.Max.X) / 2, (pv.Min.Y + pv.Max.Y) / 2), problems);
            return (paper, scale, pv, content, buffer, balloons, problems);
        }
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
    /// Las filas que van en una pila de marcas con una sola línea de referencia (ISO 6433 y SolidWorks): cada tornillo, con las arandelas y
    /// luego las tuercas de su métrica que van en su mismo grupo o en una unión con él; las demás filas, solas.
    /// </summary>
    private static List<List<PartsListRow>> Stacks(DrawingContext ctx, List<PartsListRow> rows)
    {
        var c = ctx.Commercials;
        var parts = ctx.Model.Parts.DistinctBy(p => p.Id).ToDictionary(p => p.Id, StringComparer.Ordinal);
        (int Kind, string Size)? Fastener(PartsListRow r)
        {
            if (r.PartIds.Count == 0 || parts[r.PartIds[0]] is not { Kind: PartKind.Commercial, DefinitionId: { } id } || id.Split('-') is not [var code, var size, ..]) return null;
            size = size.Split('x')[0];
            if (c.Bolts.Any(s => CommercialLibrary.Code(s.Standard) == code)) return (0, size);
            if (code == CommercialLibrary.Code(c.Washers.Standard)) return (1, size);
            return code == CommercialLibrary.Code(c.Nuts.Standard) || (c.LockNuts is { } ln && code == CommercialLibrary.Code(ln.Standard)) ? (2, size) : null;
        }
        bool Together(PartsListRow bolt, PartsListRow other)
        {
            var groups = bolt.PartIds.Select(id => parts[id].Group).Where(g => g.Length > 0).ToHashSet(StringComparer.Ordinal);
            string otherId = parts[other.PartIds[0]].DefinitionId!;
            return other.PartIds.Any(id => groups.Contains(parts[id].Group))
                || ctx.Model.Joints.Any(j => j.Parts.Any(bolt.PartIds.Contains) && (j.Parts.Any(other.PartIds.Contains) || (j.Hardware?.Contains(otherId) ?? false)));
        }
        var kind = rows.ToDictionary(r => r.Number, Fastener);
        var used = new HashSet<int>();
        var stacks = new List<List<PartsListRow>>();
        foreach (var bolt in rows.Where(r => kind[r.Number] is (0, _)))
        {
            var stack = new List<PartsListRow> { bolt };
            foreach (int k in new[] { 1, 2 })
                stack.AddRange(rows.Where(o => !used.Contains(o.Number) && kind[o.Number] is { } f && f.Kind == k && f.Size == kind[bolt.Number]!.Value.Size && Together(bolt, o)));
            used.UnionWith(stack.Select(r => r.Number));
            stacks.Add(stack);
        }
        stacks.AddRange(rows.Where(r => !used.Contains(r.Number)).Select(r => new List<PartsListRow> { r }));
        return stacks;
    }

    /// <summary>
    /// Dibuja las marcas: círculos de Ø10 con su número (los de una pila, tocándose), la línea de referencia fina del borde del primero a la
    /// pieza y su final según ISO 6433: un punto si acaba dentro de la pieza y una flecha si acaba en el contorno de una diminuta.
    /// </summary>
    private static void DrawBalloons(Drawing2D d, IReadOnlyList<Balloon> balloons)
    {
        foreach (var b in balloons)
        {
            Pen.Line(d, Layer.Thin, b.Edge.X, b.Edge.Y, b.Target.X, b.Target.Y);
            var t = b.Target;
            if (b.Arrow)
            {
                var u = (t - b.Edge).Unit;
                Pen.Arrow(d, t.X, t.Y, u.X, u.Y);
            }
            else d.Polylines.Add(new Polyline(Layer.Thin, [new Vertex(t.X + 0.5, t.Y, 1), new Vertex(t.X - 0.5, t.Y, 1)], true) { Filled = true });
            for (int i = 0; i < b.Centers.Count; i++)
            {
                d.Circles.Add(new Circle(Layer.Thin, b.Centers[i].X, b.Centers[i].Y, BalloonRadius));
                Pen.Text(d, Layer.Thin, b.Centers[i].X, b.Centers[i].Y, 5, b.Numbers[i].ToString(CultureInfo.InvariantCulture), 0.5);
            }
        }
    }

    /// <summary>Ancho en el papel de un texto de la lista (la negrita, un 8 % más ancha).</summary>
    public static double TextWidth(string text, bool bold = false) => PdfWriter.Width(text) * TextHeight / 0.718 * (bold ? 1.08 : 1);

    /// <summary>
    /// La lista de piezas compuesta: cada columna tan ancha como lo que lleva (N.º y Cant. a lo justo; si Nombre, Material o norma y
    /// Designación caben en los 180 mm del cajetín, se reparten lo que sobra; si no, las tres se reparten lo que queda como deje la lista
    /// más baja y con menos filas partidas) y lo que no cabe, partido en líneas por palabras: nada se recorta.
    /// La fila 0 es el encabezado.
    /// </summary>
    public static PartsTable Compose(IReadOnlyList<PartsListRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var texts = new List<string[]> { Headers };
        texts.AddRange(rows.Select(r => new[] { r.Number.ToString(CultureInfo.InvariantCulture), r.Quantity.ToString(CultureInfo.InvariantCulture), r.Name, r.Material, r.Designation }));
        int n = Headers.Length;
        var need = new double[n];
        var least = new double[n];
        for (int c = 0; c < n; c++)
        {
            need[c] = texts.Select((t, i) => TextWidth(t[c], i == 0)).Max() + 2 * CellPad;
            least[c] = Math.Max(TextWidth(Headers[c], true), texts.Skip(1).SelectMany(t => t[c].Split(' ')).Select(w => TextWidth(w)).DefaultIfEmpty(0).Max()) + 2 * CellPad;
        }
        var widths = new double[n];
        (widths[0], widths[1]) = (need[0], need[1]);
        double free = TitleBlock.Width - widths[0] - widths[1];
        if (need[2] + need[3] + need[4] <= free)
        {
            // Todo cabe en una línea: lo que sobra va a las tres de texto a prorrata.
            for (int c = 2; c < n; c++) widths[c] = need[c] * free / (need[2] + need[3] + need[4]);
        }
        else
        {
            // Nombre, Material y Designación: el reparto (en pasos de 0,5 mm entre lo mínimo y lo que piden) que deja la lista más baja y,
            // a igual alto, con menos filas partidas. Las líneas de cada celda se cuentan una vez por ancho.
            var body = texts.Skip(1).ToList();
            var grid = new double[n][];
            var lines = new int[n][][];
            for (int c = 2; c < n; c++)
            {
                double lo = Math.Min(least[c], free / 3);
                // Y lo que pide justo (más una micra, por el redondeo): el paso de 0,5 mm casi nunca cae en él.
                grid[c] = [.. Enumerable.Range(0, (int)Math.Floor(Math.Max(0, need[c] - lo) / 0.5) + 1).Select(k => lo + 0.5 * k).Append(Math.Max(lo, need[c]) + 1e-6)];
                lines[c] = [.. grid[c].Select(w => body.Select(t => Lines(t[c], w)).ToArray())];
            }
            int[] LinesAt(int c, double w)
            {
                // La Designación toma lo que dejan las otras dos: el primer ancho de la rejilla que no pasa de él.
                int k = Array.FindLastIndex(grid[c], x => x <= w + 1e-9);
                return k >= 0 ? lines[c][k] : [.. body.Select(t => Lines(t[c], w))];
            }
            (double H, int Split, double Name, double Material)? best = null;
            for (int i = 0; i < grid[2].Length; i++)
                for (int j = 0; j < grid[3].Length; j++)
                {
                    double designation = free - grid[2][i] - grid[3][j];
                    if (designation < Math.Min(least[4], free / 3) - 1e-9) break;
                    var d = LinesAt(4, designation);
                    int h = 0, split = 0;
                    for (int r = 0; r < body.Count; r++)
                    {
                        int l = Math.Max(lines[2][i][r], Math.Max(lines[3][j][r], d[r]));
                        h += l;
                        if (l > 1) split++;
                    }
                    if (best is null || h < best.Value.H || (h == best.Value.H && split < best.Value.Split)) best = (h, split, grid[2][i], grid[3][j]);
                }
            // Sin reparto posible (palabras más anchas que la lista): a prorrata de lo mínimo, y Wrap parte por letras.
            var (name, material) = best is { } b ? (b.Name, b.Material) : (least[2] * free / (least[2] + least[3] + least[4]), least[3] * free / (least[2] + least[3] + least[4]));
            (widths[2], widths[3], widths[4]) = (name, material, free - name - material);
        }
        var cells = texts.Select(t => (IReadOnlyList<IReadOnlyList<string>>)[.. t.Select((s, c) => Wrap(s, widths[c] - 2 * CellPad))]).ToList();
        var heights = cells.Select(r => RowHeight + LinePitch * (r.Max(l => l.Count) - 1)).ToList();
        return new PartsTable(widths, cells, heights);
    }

    private static int Lines(string text, double width) => TextWidth(text) <= width - 2 * CellPad ? 1 : Wrap(text, width - 2 * CellPad).Count;

    /// <summary>Alto de la lista de piezas con su encabezado (mm).</summary>
    public static double TableHeight(IReadOnlyList<PartsListRow> rows) => Compose(rows).Heights.Sum();

    /// <summary>Parte un texto por palabras en líneas de <paramref name="width"/> mm; una palabra que no cabe sola se parte por letras.</summary>
    private static List<string> Wrap(string text, double width)
    {
        var lines = new List<string>();
        string line = "";
        foreach (string word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            string tried = line.Length == 0 ? word : line + " " + word;
            if (TextWidth(tried) <= width)
            {
                line = tried;
                continue;
            }
            if (line.Length > 0) lines.Add(line);
            line = word;
            while (TextWidth(line) > width && line.Length > 1)
            {
                int k = line.Length - 1;
                while (k > 1 && TextWidth(line[..k]) > width) k--;
                lines.Add(line[..k]);
                line = line[k..];
            }
        }
        lines.Add(line);
        return lines;
    }

    /// <summary>La lista de piezas encima del cajetín, 180 mm de ancho, encabezado abajo.</summary>
    private static void Table(Drawing2D d, PaperSize paper, List<PartsListRow> rows)
    {
        var (fx, fy, fw, _) = SheetFormat.Frame(paper);
        var table = Compose(rows);
        double x0 = fx + fw - TitleBlock.Width, y = fy + TitleBlock.Height;
        Pen.Rect(d, Layer.Visible, x0, y, TitleBlock.Width, table.Heights.Sum());
        for (int r = 0; r < table.Cells.Count; r++)
        {
            double x = x0, h = table.Heights[r];
            for (int c = 0; c < table.Widths.Count; c++)
            {
                Pen.Rect(d, Layer.Thin, x, y, table.Widths[c], h);
                var lines = table.Cells[r][c];
                for (int i = 0; i < lines.Count; i++)
                    Pen.Text(d, Layer.Thin, x + CellPad, y + h / 2 + LinePitch * ((lines.Count - 1) / 2.0 - i), TextHeight, lines[i], bold: r == 0);
                x += table.Widths[c];
            }
            y += h;
        }
    }
}
