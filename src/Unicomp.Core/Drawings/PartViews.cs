// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Cad;
using Unicomp.Core.Cad.Kernel;
using Unicomp.Core.Fabrication;
using Unicomp.Core.Mechanics;
using Vec3 = System.Numerics.Vector3;

namespace Unicomp.Core.Drawings;

/// <summary>Una cota de la intención de diseño (del boceto o de una extrusión), con sus puntos en el marco de la pieza.</summary>
public sealed record DesignDimension(string Key, DimensionKind Kind, Point3d A, Point3d B, double Value, double Radius = 0)
{
    /// <summary>Normal del boceto (cotas de boceto) o dirección de la medida (profundidad de una extrusión).</summary>
    public Point3d Axis { get; init; }
    public bool Depth { get; init; }
}

/// <summary>Una vista ya proyectada, a 1:1 en mm de la pieza: x a la derecha, y arriba.</summary>
public sealed class ProjectedView
{
    public required string Name { get; init; }
    public required Drawing2D Lines { get; init; }
    public ViewAxes? Axes { get; init; }
    /// <summary>Sección (perfiles): lleva rayado y no se acota como vista.</summary>
    public bool Section { get; init; }
    /// <summary>El rótulo de la vista si no es el de su dirección («Desarrollo»).</summary>
    public string? Title { get; init; }
}

/// <summary>Lo que hace falta para dibujar una pieza: el montaje, las bibliotecas y, para las modeladas, su resultado y el kernel.</summary>
public sealed class DrawingContext
{
    public required MechanicsModel Model { get; init; }
    public required MaterialLibrary Materials { get; init; }
    public required CommercialLibrary Commercials { get; init; }
    /// <summary>El último resultado bueno de una pieza modelada (PartSession.ResultOf), o null.</summary>
    public Func<MechPart, PartResult?>? Modeled { get; init; }
    /// <summary>La malla guardada de una pieza modelada cuando no hay kernel (PartSession.StoredMesh).</summary>
    public Func<MechPart, SolidMesh?>? ModeledMesh { get; init; }
    public ISolidKernel? Kernel { get; init; }
    /// <summary>El circuito del montaje: da el componente de cada cuerpo de la electrónica en la lista de piezas del conjunto.</summary>
    public Circuit.Circuit? Circuit { get; init; }
    /// <summary>Fecha de emisión si el cajetín no trae otra (AAAA-MM-DD).</summary>
    public string Today { get; init; } = DateTime.Now.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
    /// <summary>Las vistas ya proyectadas de composiciones anteriores (la subvista guarda una): cambiar el cajetín no vuelve a lanzar HLR.</summary>
    public ViewCache? Cache { get; init; }
}

/// <summary>
/// Las vistas proyectadas de las últimas piezas dibujadas, por la huella de lo que las determina (la pieza en JSON, la huella final de
/// una modelada, el kerf, el frente y qué vistas se piden). Se puede usar desde varios hilos.
/// </summary>
public sealed class ViewCache
{
    private const int Capacity = 6;
    private readonly List<(string Key, Dictionary<string, ProjectedView> Views)> _entries = [];

    public int Hits { get; private set; }

    public Dictionary<string, ProjectedView> Get(string key, Func<Dictionary<string, ProjectedView>> build)
    {
        ArgumentNullException.ThrowIfNull(build);
        lock (_entries)
        {
            int i = _entries.FindIndex(e => e.Key == key);
            if (i >= 0)
            {
                var hit = _entries[i];
                _entries.RemoveAt(i);
                _entries.Add(hit);
                Hits++;
                return new Dictionary<string, ProjectedView>(hit.Views, StringComparer.Ordinal);
            }
        }
        var views = build();
        lock (_entries)
        {
            _entries.RemoveAll(e => e.Key == key);
            _entries.Add((key, views));
            if (_entries.Count > Capacity) _entries.RemoveAt(0);
        }
        return new Dictionary<string, ProjectedView>(views, StringComparer.Ordinal);
    }
}

/// <summary>
/// Las vistas de cada tipo de pieza (diseno-mecanica.md §7.2): una lámina tiene su perfil exacto de frente (arcos incluidos) y los cantos
/// por proyección de su extrusión; un perfil, alzado y sección rayada; una modelada, las vistas exactas de HLRBRep (C8.3); una importada
/// o un comercial, las de su malla con el z-buffer (M3.3).
/// </summary>
public static class PartViews
{
    public static Dictionary<string, ProjectedView> Build(DrawingContext ctx, MechPart part, DrawingSheet sheet, CancellationToken cancel = default)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(part);
        ArgumentNullException.ThrowIfNull(sheet);
        if (ctx.Cache is { } cache && CacheKey(ctx, part, sheet) is { } key) return cache.Get(key, () => Project(ctx, part, sheet, cancel));
        return Project(ctx, part, sheet, cancel);
    }

    /// <summary>Lo que determina las vistas de la pieza, o null si no se sabe (una modelada sin resultado todavía).</summary>
    private static string? CacheKey(DrawingContext ctx, MechPart part, DrawingSheet sheet)
    {
        string geometry = "";
        if (part.Kind == PartKind.Modeled)
        {
            if (ctx.Modeled?.Invoke(part) is not { FinalHash.Length: > 0 } r) return null;
            geometry = r.FinalHash + (ctx.Kernel is null ? "|malla" : "|hlr");
        }
        string json = System.Text.Json.JsonSerializer.Serialize(part with { Pose = default }, Serialization.AssemblyJsonContext.Default.MechPart);
        return string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"{json}|{geometry}|{ctx.Model.Kerf:R}|{sheet.Front}|{sheet.TopView}|{sheet.SideView}|{sheet.Isometric}");
    }

    private static ProjectedView FlatView(Cad.SheetFlat flat)
    {
        var d = new Drawing2D();
        d.Polylines.AddRange(flat.Drawing.Polylines.Where(p => p.Layer is Layer.Cut or Layer.Fold).Select(p => p with { Layer = p.Layer == Layer.Cut ? Layer.Visible : Layer.Center }));
        d.Circles.AddRange(flat.Drawing.Circles.Where(x => x.Layer == Layer.Cut).Select(x => x with { Layer = Layer.Visible }));
        return new ProjectedView { Name = "iso", Lines = d, Title = "Desarrollo" };
    }

    private static Dictionary<string, ProjectedView> Project(DrawingContext ctx, MechPart part, DrawingSheet sheet, CancellationToken cancel)
    {
        var axes = ViewAxes.Standard(sheet.Front);
        var wanted = new List<string> { "front" };
        if (sheet.TopView) wanted.Add("top");
        if (sheet.SideView) wanted.Add("left");
        if (sheet.Isometric) wanted.Add("iso");
        var views = new Dictionary<string, ProjectedView>(StringComparer.Ordinal);

        if (part.Kind == PartKind.Stock && Section(ctx, part) is { } sec)
        {
            views["front"] = new ProjectedView { Name = "front", Lines = StockElevation(sec.D, sec.Wall, sec.Rect, sec.H, part.Length) };
            views["section"] = new ProjectedView { Name = "section", Lines = StockSection(sec.D, sec.Wall, sec.Rect, sec.H), Section = true };
            return views;
        }

        if (part.Kind == PartKind.Modeled && ctx.Kernel is { } kernel && ctx.Modeled?.Invoke(part)?.Body?.Shape is { } solid)
        {
            foreach (string v in wanted)
            {
                cancel.ThrowIfCancellationRequested();
                views[v] = new ProjectedView { Name = v, Lines = FromHlr(kernel.HiddenLines(solid, axes[v].Direction, axes[v].Right), v != "iso"), Axes = axes[v] };
            }
            // Una pieza de chapa doblada lleva su desarrollo en el sitio de la isométrica (diseno-cad.md §5.2), con los dobleces a trazo y punto.
            if (ctx.Modeled?.Invoke(part) is { Flats: [var flat] } && flat.Bends.Count > 0) views["iso"] = FlatView(flat);
            return views;
        }

        if (Mesh(ctx, part) is not var (positions, triangles)) return views;
        foreach (string v in wanted)
        {
            cancel.ThrowIfCancellationRequested();
            views[v] = new ProjectedView { Name = v, Lines = MeshHiddenLines.Project(positions, triangles, axes[v], hidden: v != "iso"), Axes = axes[v] };
        }
        // La lámina de frente es su perfil exacto (con los arcos como arcos), no la malla.
        if (part.Kind == PartKind.Sheet && part.Profile is { } profile && (sheet.Front ?? "z") == "z")
            views["front"] = new ProjectedView { Name = "front", Lines = SheetFront(profile.Evaluate(StrengthChecks.Variables(ctx.Model, part))), Axes = axes["front"] };
        return views;
    }

    /// <summary>La malla de la pieza en mm y en su marco, o null si no tiene.</summary>
    public static (float[] Positions, uint[] Triangles)? Mesh(DrawingContext ctx, MechPart part)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(part);
        if (part.Kind == PartKind.Imported && ctx.Model.MeshOf(part) is { } pm) return (pm.Positions, pm.Triangles);
        if (part.Kind == PartKind.Modeled)
        {
            if (ctx.ModeledMesh?.Invoke(part) is not { } sm) return null;
            return (sm.Positions, [.. sm.Indices.Select(i => (uint)i)]);
        }
        if (MechanicsMesh.Build(part, ctx.Model, ctx.Commercials) is not { } tm) return null;
        var pos = new float[tm.Positions.Count * 3];
        for (int i = 0; i < tm.Positions.Count; i++)
        {
            // Las mallas de la escena van en metros.
            Vec3 p = tm.Positions[i] * 1000;
            (pos[3 * i], pos[3 * i + 1], pos[3 * i + 2]) = (p.X, p.Y, p.Z);
        }
        return (pos, [.. tm.Indices]);
    }

    /// <summary>El perfil de la lámina como alzado: el corte es contorno visible; el grabado, línea fina; el doblez, trazo y punto.</summary>
    public static Drawing2D SheetFront(Drawing2D profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        static Layer? Map(Layer l) => l switch
        {
            Layer.Cut => Layer.Visible,
            Layer.Engrave => Layer.Thin,
            Layer.Fold => Layer.Center,
            _ => null,
        };
        var d = new Drawing2D();
        foreach (var p in profile.Polylines) if (Map(p.Layer) is { } l) d.Polylines.Add(p with { Layer = l });
        foreach (var c in profile.Circles) if (Map(c.Layer) is { } l) d.Circles.Add(c with { Layer = l });
        return d;
    }

    private static (double D, double Wall, bool Rect, double H)? Section(DrawingContext ctx, MechPart part)
    {
        if (part.Section is { } s)
            return s.Shape switch
            {
                SectionShape.Rect => (s.B, 0, true, s.H),
                SectionShape.RectTube => (s.B, s.Wall, true, s.H),
                SectionShape.Tube => (s.D, s.Wall, false, 0),
                _ => (s.D, 0, false, 0),
            };
        var prof = ctx.Commercials.Profiles.FirstOrDefault(x => x.Id == part.DefinitionId);
        return prof is null ? null : (prof.Outer, prof.Shape == ProfileShape.Tube ? prof.Wall : 0, false, 0);
    }

    /// <summary>Alzado de un perfil a lo largo de x: el contorno, el eje y, si es hueco, el agujero en oculto.</summary>
    public static Drawing2D StockElevation(double d, double wall, bool rect, double h, double length)
    {
        var dr = new Drawing2D();
        double height = rect ? h : d;
        Pen.Rect(dr, Layer.Visible, 0, -height / 2, length, height);
        if (wall > 0)
        {
            double inner = height / 2 - wall;
            Pen.Line(dr, Layer.Hidden, 0, inner, length, inner);
            Pen.Line(dr, Layer.Hidden, 0, -inner, length, -inner);
        }
        if (!rect) Pen.Line(dr, Layer.Center, -3, 0, length + 3, 0);
        return dr;
    }

    /// <summary>Sección recta de un perfil, rayada a 45° (ISO 128-50) con paso de 2 mm.</summary>
    public static Drawing2D StockSection(double d, double wall, bool rect, double h)
    {
        var dr = new Drawing2D();
        if (rect)
        {
            double b = d;
            Pen.Rect(dr, Layer.Visible, -b / 2, -h / 2, b, h);
            if (wall > 0) Pen.Rect(dr, Layer.Visible, -b / 2 + wall, -h / 2 + wall, b - 2 * wall, h - 2 * wall);
            Hatch(dr, Math.Max(b, h), (x, y) => Math.Abs(x) <= b / 2 && Math.Abs(y) <= h / 2 && !(wall > 0 && Math.Abs(x) < b / 2 - wall && Math.Abs(y) < h / 2 - wall));
        }
        else
        {
            double r = d / 2, ri = wall > 0 ? r - wall : 0;
            dr.Circles.Add(new Circle(Layer.Visible, 0, 0, r));
            if (ri > 0) dr.Circles.Add(new Circle(Layer.Visible, 0, 0, ri));
            Hatch(dr, d, (x, y) => { double q = Math.Sqrt(x * x + y * y); return q <= r && q >= ri; });
            Pen.Line(dr, Layer.Center, -r - 2, 0, r + 2, 0);
            Pen.Line(dr, Layer.Center, 0, -r - 2, 0, r + 2);
        }
        return dr;
    }

    /// <summary>Rayas a 45° dentro de la región, recortadas muestreando cada raya cada 0,05 mm.</summary>
    private static void Hatch(Drawing2D d, double size, Func<double, double, bool> inside)
    {
        double step = Math.Max(1.5, size / 12), half = size;
        for (double c = -2 * half; c <= 2 * half; c += step)
        {
            // Raya y = x + c.
            double? start = null;
            for (double x = -half; x <= half + 1e-9; x += 0.05)
            {
                bool i = inside(x, x + c);
                if (i && start is null) start = x;
                if ((!i || x + 0.05 > half) && start is { } s)
                {
                    double e = i ? x : x - 0.05;
                    if (e - s > 0.1) Pen.Line(d, Layer.Thin, s, s + c, e, e + c);
                    start = null;
                }
            }
        }
    }

    /// <summary>Los tramos de HLRBRep como dibujo: rectas, arcos con abultamiento y circunferencias.</summary>
    public static Drawing2D FromHlr(IReadOnlyList<HlrSegment> segments, bool hidden = true)
    {
        ArgumentNullException.ThrowIfNull(segments);
        var d = new Drawing2D();
        foreach (var s in segments)
        {
            if (!s.Visible && !hidden) continue;
            var layer = s.Visible ? Layer.Visible : Layer.Hidden;
            var v = s.Values;
            switch (s.Kind)
            {
                case HlrSegmentKind.Line:
                    Pen.Line(d, layer, v[0], v[1], v[2], v[3]);
                    break;
                case HlrSegmentKind.Arc:
                    {
                        double cx = v[0], cy = v[1], r = v[2], a0 = v[3], a1 = v[4], sweep = a1 - a0;
                        if (sweep >= 2 * Math.PI - 1e-7) d.Circles.Add(new Circle(layer, cx, cy, r));
                        else d.Polylines.Add(new Polyline(layer, [new Vertex(cx + r * Math.Cos(a0), cy + r * Math.Sin(a0), Geometry2D.BulgeOf(sweep)), new Vertex(cx + r * Math.Cos(a1), cy + r * Math.Sin(a1))], false));
                        break;
                    }
                default:
                    {
                        var pts = new List<Vertex>();
                        for (int i = 0; i + 1 < v.Length; i += 2) pts.Add(new Vertex(v[i], v[i + 1]));
                        if (pts.Count >= 2) d.Polylines.Add(new Polyline(layer, pts, false));
                        break;
                    }
            }
        }
        return WithoutHiddenUnderVisible(d);
    }

    /// <summary>
    /// ISO 128-30: una oculta que cae sobre una visible no se dibuja (el fondo de un agujero pasante, la arista de atrás de una caja). Se
    /// quitan las circunferencias y arcos ocultos de la misma circunferencia que uno visible y los tramos de recta ocultos que se solapan con
    /// una recta visible.
    /// </summary>
    public static Drawing2D WithoutHiddenUnderVisible(Drawing2D d)
    {
        ArgumentNullException.ThrowIfNull(d);
        const double Tol = 1e-4;
        var circles = d.Circles.Where(c => c.Layer == Layer.Visible).Select(c => (c.X, c.Y, c.R)).ToList();
        foreach (var p in d.Polylines.Where(p => p.Layer == Layer.Visible && p.Vertices.Count == 2 && p.Vertices[0].Bulge != 0))
        {
            var (c, r) = Geometry2D.Arc(p.Vertices[0].P, p.Vertices[1].P, p.Vertices[0].Bulge);
            circles.Add((c.X, c.Y, r));
        }
        bool OnVisibleCircle(double x, double y, double r) => circles.Any(v => Math.Abs(v.X - x) < Tol && Math.Abs(v.Y - y) < Tol && Math.Abs(v.R - r) < Tol);
        var lines = d.Polylines.Where(p => p.Layer == Layer.Visible && p.Vertices.Count == 2 && p.Vertices[0].Bulge == 0).Select(p => (A: p.Vertices[0].P, B: p.Vertices[1].P)).ToList();

        var o = new Drawing2D();
        o.Texts.AddRange(d.Texts);
        foreach (var c in d.Circles) if (c.Layer != Layer.Hidden || !OnVisibleCircle(c.X, c.Y, c.R)) o.Circles.Add(c);
        foreach (var p in d.Polylines)
        {
            if (p.Layer != Layer.Hidden || p.Vertices.Count != 2) { o.Polylines.Add(p); continue; }
            Pt a = p.Vertices[0].P, b = p.Vertices[1].P;
            if (p.Vertices[0].Bulge != 0)
            {
                var (c, r) = Geometry2D.Arc(a, b, p.Vertices[0].Bulge);
                if (!OnVisibleCircle(c.X, c.Y, r)) o.Polylines.Add(p);
                continue;
            }
            double len = (b - a).Length;
            if (len < 1e-9) continue;
            var u = (b - a) * (1 / len);
            // Intervalos [t0, t1] de la oculta tapados por visibles colineales.
            var covered = new List<(double, double)>();
            foreach (var (va, vb) in lines)
            {
                if (Math.Abs(Pt.Cross(u, va - a)) > Tol || Math.Abs(Pt.Cross(u, vb - a)) > Tol) continue;
                double t0 = Pt.Dot(va - a, u), t1 = Pt.Dot(vb - a, u);
                covered.Add((Math.Min(t0, t1), Math.Max(t0, t1)));
            }
            double t = 0;
            foreach (var (c0, c1) in covered.OrderBy(c => c.Item1))
            {
                if (c0 > t + Tol) Pen.Line(o, Layer.Hidden, a.X + u.X * t, a.Y + u.Y * t, a.X + u.X * Math.Min(c0, len), a.Y + u.Y * Math.Min(c0, len));
                t = Math.Max(t, c1);
                if (t >= len) break;
            }
            if (t < len - Tol) Pen.Line(o, Layer.Hidden, a.X + u.X * t, a.Y + u.Y * t, b.X, b.Y);
        }
        return o;
    }

    /// <summary>
    /// Las cotas de la intención de diseño de una pieza modelada (diseno-cad.md §7, «cotas automáticas leídas del árbol»): las de cada
    /// boceto (distancias, diámetros y radios) llevadas a 3D por su plano, y la profundidad de cada extrusión ciega.
    /// </summary>
    public static List<DesignDimension> DesignDimensions(PartDefinition definition, PartResult result, MechanicsModel? model = null, MechPart? instance = null)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(result);
        var dims = new List<DesignDimension>();
        // Los parámetros son expresiones («ancho/2 + T»): se evalúan como al regenerar, con las variables de la instancia.
        VariableValues? values = null;
        double? Length(string text)
        {
            try
            {
                values ??= model is null ? new VariableValues() : PartRegenerator.Variables(definition, PartContext.For(model, instance));
                var q = Expression.Parse(text).Evaluate(values.Lookup);
                return q.Angle == 0 && q.Length is 0 or 1 && double.IsFinite(q.Value) ? q.Value : null;
            }
            catch (ExpressionException)
            {
                return null;
            }
        }
        foreach (var f in result.Features)
        {
            if (f.Status is not (FeatureStatus.Ok or FeatureStatus.Warning) || f.Sketch is not { } sk || f.Plane is not { } plane) continue;
            Point3d At(double u, double v) => plane.At(u, v);
            foreach (var c in sk.Constraints.Where(c => c.IsDimension && !c.Reference))
            {
                string key = $"sk:{f.FeatureId}:{c.Id}";
                var refs = c.Refs.Select(sk.Find).ToList();
                if (refs.Any(r => r is null)) continue;
                if (c.Kind is ConstraintKind.Diameter or ConstraintKind.Radius && refs is [{ Kind: SketchEntityKind.Circle or SketchEntityKind.Arc } e])
                {
                    var (cx, cy) = sk.PointOf(e.A!);
                    double r = sk.RadiusOf(e);
                    dims.Add(new DesignDimension(key, c.Kind == ConstraintKind.Diameter ? DimensionKind.Diameter : DimensionKind.Radius, At(cx, cy), At(cx, cy), c.Kind == ConstraintKind.Diameter ? 2 * r : r, r) { Axis = plane.Normal });
                    continue;
                }
                if (c.Kind is not (ConstraintKind.Distance or ConstraintKind.HorizontalDistance or ConstraintKind.VerticalDistance)) continue;
                (double X, double Y)? p1 = null, p2 = null;
                if (refs is [{ Kind: SketchEntityKind.Line } line]) (p1, p2) = (sk.PointOf(line.A!), sk.PointOf(line.B!));
                else if (refs is [{ Kind: SketchEntityKind.Point } a, { Kind: SketchEntityKind.Point } b]) (p1, p2) = ((a.X, a.Y), (b.X, b.Y));
                if (p1 is not { } q1 || p2 is not { } q2) continue;
                // Una horizontal o vertical del boceto mide solo esa componente: el segundo punto se lleva a la recta del primero.
                if (c.Kind == ConstraintKind.HorizontalDistance) q2 = (q2.X, q1.Y);
                if (c.Kind == ConstraintKind.VerticalDistance) q2 = (q1.X, q2.Y);
                var a3 = At(q1.X, q1.Y);
                var b3 = At(q2.X, q2.Y);
                dims.Add(new DesignDimension(key, DimensionKind.Horizontal, a3, b3, Vec.Length(Vec.Sub(b3, a3))) { Axis = plane.Normal });
            }
        }

        foreach (var f in definition.Features.Where(f => f.Kind == FeatureKinds.Extrude))
        {
            if (result.Of(f.Id) is not { Status: FeatureStatus.Ok or FeatureStatus.Warning } || (f.Param("end") ?? "blind") != "blind") continue;
            if (f.Param("sketch") is not { } sid || result.Of(sid) is not { Plane: { } plane } sketchResult) continue;
            if (Length(f.Param("distance") ?? "10") is not { } depth) continue;
            // La línea de cota arranca en el perfil (su punto más abajo a la izquierda), no en el origen del plano, que puede caer lejos.
            var corner = sketchResult.Sketch?.Entities.Where(e => e.Kind == SketchEntityKind.Point).OrderBy(e => e.X).ThenBy(e => e.Y).Select(e => ((double X, double Y)?)(e.X, e.Y)).FirstOrDefault();
            var a = corner is { } c ? plane.At(c.X, c.Y) : plane.Origin;
            var b = Vec.Add(a, Vec.Scale(plane.Normal, f.Param("reverse") is "true" or "1" or "sí" ? -depth : depth));
            dims.Add(new DesignDimension($"ex:{f.Id}", DimensionKind.Horizontal, a, b, Math.Abs(depth)) { Axis = plane.Normal, Depth = true });
        }
        return dims;
    }

    /// <summary>
    /// Los nombres estables de las circunferencias y arcos de cada vista, para anclar las cotas a ellos y no a su posición: en una lámina,
    /// «pc3» (el círculo 3 de su perfil) y «pa1.4» (el arco del tramo 4 del contorno 1), en el alzado; en una modelada, «S1.C3» (la
    /// entidad C3 del boceto S1), en cada vista que mira de frente al boceto.
    /// </summary>
    public static Dictionary<string, List<RoundName>> RoundNames(DrawingContext ctx, MechPart part, DrawingSheet sheet, IReadOnlyDictionary<string, ProjectedView> views)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(part);
        ArgumentNullException.ThrowIfNull(sheet);
        ArgumentNullException.ThrowIfNull(views);
        var names = new Dictionary<string, List<RoundName>>(StringComparer.Ordinal);
        if (part.Kind == PartKind.Sheet && part.Profile is { } profile && sheet.Front == "z" && views.ContainsKey("front"))
        {
            var d = profile.Evaluate(StrengthChecks.Variables(ctx.Model, part));
            var list = names["front"] = [];
            for (int i = 0; i < d.Circles.Count; i++) list.Add(new RoundName($"pc{i + 1}", d.Circles[i].X, d.Circles[i].Y, d.Circles[i].R));
            for (int p = 0; p < d.Polylines.Count; p++)
                for (int s = 0; s < d.Polylines[p].SegmentCount; s++)
                {
                    var (a, b) = d.Polylines[p].Segment(s);
                    if (a.Bulge == 0) continue;
                    var (c, r) = Geometry2D.Arc(a.P, b.P, a.Bulge);
                    list.Add(new RoundName($"pa{p + 1}.{s + 1}", c.X, c.Y, r));
                }
        }
        if (part.Kind == PartKind.Modeled && ctx.Modeled?.Invoke(part) is { } result)
        {
            foreach (var f in result.Features)
            {
                if (f.Status is not (FeatureStatus.Ok or FeatureStatus.Warning) || f.Sketch is not { } sk || f.Plane is not { } plane) continue;
                foreach (var e in sk.Entities.Where(e => e.Kind is SketchEntityKind.Circle or SketchEntityKind.Arc && e.A is not null))
                {
                    var (cx, cy) = sk.PointOf(e.A!);
                    var center = plane.At(cx, cy);
                    double r = sk.RadiusOf(e);
                    foreach (var (name, view) in views)
                    {
                        if (view.Axes is not { } axes || Math.Abs(Vec.Dot(Vec.Normalize(plane.Normal), axes.Direction)) < 0.999) continue;
                        var (x, y, _) = axes.Project(center);
                        if (!names.TryGetValue(name, out var list)) names[name] = list = [];
                        list.Add(new RoundName($"{f.FeatureId}.{e.Id}", x, y, r));
                    }
                }
            }
        }
        return names;
    }
}
