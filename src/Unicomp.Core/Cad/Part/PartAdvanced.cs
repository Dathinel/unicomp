// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using Unicomp.Core.Cad.Kernel;

namespace Unicomp.Core.Cad;

/// <summary>
/// Operaciones avanzadas (diseno-cad.md §4.1, ronda C3): barrido por una trayectoria o una hélice, recubrimiento, rosca
/// modelada (ISO 68-1 por barrido helicoidal) o cosmética, y piezas de varios cuerpos: combinar, partir y mover o copiar.
/// Las caras nuevas se nombran como las de una extrusión (lado por su tramo de boceto, tapas) y las de partir por su lado
/// del corte, así que lo que se apoya en ellas sobrevive a regenerar (§4.3).
/// </summary>
public sealed partial class PartRegenerator
{
    // --- Barrido ---

    private static FeatureResult BuildSweep(BuildContext c)
    {
        var (_, frame, _, regions) = SketchOf(c);
        if (regions.Count == 0) throw new FeatureException("El perfil del barrido necesita un contorno cerrado.");
        double scale = c.F.Param("endScale") is { Length: > 0 } ? c.Number("endScale") : 1;
        if (scale <= 0) throw new FeatureException("La escala al final tiene que ser mayor que 0.");
        var transition = c.Option("transition", "transformed") switch
        {
            "transformed" => SweepTransition.Transformed,
            "round" => SweepTransition.Round,
            "right" => SweepTransition.Right,
            var t => throw new FeatureException($"«{t}» no es una transición (transformed, round o right)."),
        };
        Solid path;
        SweepOrientation orientation;
        Point3d binormal = default;
        if (c.Option("mode", "path") == "helix")
        {
            (path, binormal) = HelixPath(c, frame, regions[0].Outer);
            orientation = SweepOrientation.FixedBinormal;
        }
        else
        {
            orientation = c.Option("orientation", "follow") switch
            {
                "follow" => SweepOrientation.FollowPath,
                "frenet" => SweepOrientation.Frenet,
                "binormal" => SweepOrientation.FixedBinormal,
                var o => throw new FeatureException($"«{o}» no es una orientación (follow, frenet o binormal)."),
            };
            if (orientation == SweepOrientation.FixedBinormal)
                binormal = c.Axis(c.F.Ref("binormal") ?? throw new FeatureException("La binormal fija necesita un eje o una arista.")).Direction;
            path = PathOf(c, "pathEdges", "path", "La trayectoria") ?? throw new FeatureException("Elija la trayectoria: un boceto o aristas de la pieza.");
        }
        // Torsión (grados a lo largo del recorrido) o curva guía: una espina auxiliar de MakePipeShell que gira el perfil.
        double twist = c.F.Param("twist") is { Length: > 0 } ? c.Angle("twist") : 0;
        var contact = c.Option("guideMode", "orient") switch
        {
            "orient" => SweepGuideContact.Orient,
            "border" => SweepGuideContact.Border,
            var g => throw new FeatureException($"«{g}» no es un uso de la guía (orient o border)."),
        };
        NamedShape tool;
        using (path)
        using (var guide = PathOf(c, "guideEdges", "guide", "La curva guía"))
        {
            if (guide is not null && Math.Abs(twist) > 1e-12) throw new FeatureException("El barrido lleva torsión o curva guía, no las dos.");
            if (contact == SweepGuideContact.Border && guide is null) throw new FeatureException("La guía en el borde necesita una curva guía.");
            if (contact == SweepGuideContact.Border && Math.Abs(scale - 1) > 1e-12) throw new FeatureException("Con la guía en el borde la escala la da la guía: deje la escala al final en 1.");
            tool = SweepRegions(c, frame, regions, new SweepSpec(path, orientation, binormal, transition, scale, guide, contact, twist * Math.PI / 180));
        }
        var op = OpOf(c, "add");
        return c.Done(Apply(c, op, tool), tool, op);
    }

    private sealed record SweepSpec(Solid Path, SweepOrientation Orientation, Point3d Binormal, SweepTransition Transition, double Scale, Solid? Guide, SweepGuideContact Contact, double Twist);

    /// <summary>Cada región barrida por separado (su lazo exterior menos sus agujeros) y todas unidas.</summary>
    private static NamedShape SweepRegions(BuildContext c, Frame3d frame, List<SketchRegion> regions, SweepSpec sweep)
    {
        NamedShape? all = null;
        foreach (var region in regions)
        {
            var solid = SweepLoop(c, frame, region.Outer, sweep);
            foreach (var hole in region.Holes) solid = c.Combine(BooleanOp.Cut, solid, SweepLoop(c, frame, hole, sweep));
            all = all is null ? solid : c.Combine(BooleanOp.Fuse, all, solid);
        }
        return all!;
    }

    private static NamedShape SweepLoop(BuildContext c, Frame3d frame, SketchLoop loop, SweepSpec s)
    {
        using var face = c.K.Profile(frame, [new ProfileLoop([.. loop.Segments.Select(x => x.Segment)])], out int[] edges);
        return c.Sweep(face, edges, [.. loop.Segments.Select(x => x.Entity)], s.Path, s.Orientation, s.Binormal, s.Transition, s.Scale, null, s.Guide, s.Contact, s.Twist);
    }

    /// <summary>Una cadena (abierta o cerrada) de un boceto o aristas de la pieza unidas: la trayectoria o la curva guía; null si no hay.</summary>
    private static Solid? PathOf(BuildContext c, string edgesKey, string sketchKey, string what)
    {
        if (c.F.RefList(edgesKey) is { Count: > 0 } refs)
        {
            var on = c.RequireBody(what + " por aristas");
            var edges = refs.SelectMany(r => c.Edges(r, on)).Distinct().Select(e => c.K.Subshape(on.Shape, SubshapeKind.Edge, e)).ToList();
            try
            {
                using var chain = c.K.Compound(edges);
                return c.K.Wire(chain);
            }
            finally
            {
                foreach (var e in edges) e.Dispose();
            }
        }
        if (c.F.Param(sketchKey) is not { Length: > 0 } sketchId) return null;
        var res = c.Prior(sketchId, what);
        var frame = res.Plane ?? throw new FeatureException($"{what} tiene que ser un boceto.");
        var profiles = SketchProfiles.Build(res.Sketch ?? throw new FeatureException($"{what} tiene que ser un boceto."));
        IReadOnlyList<NamedSegment> segments = profiles switch
        {
            { Chains.Count: 1, Regions.Count: 0 } => profiles.Chains[0].Segments,
            { Chains.Count: 0, Regions: [{ Holes.Count: 0 } closed] } => closed.Outer.Segments,
            _ => throw new FeatureException($"{c.Part.Find(res.FeatureId)?.Name}: {what.ToLowerInvariant()} tiene que ser una sola cadena, abierta o cerrada."),
        };
        return c.K.Path(frame, [.. segments.Select(s => s.Segment)], out _);
    }

    /// <summary>
    /// La hélice del barrido: alrededor del eje elegido (Z si no), con su paso, sus vueltas o su alto, a izquierdas o derechas y con
    /// conicidad, empezando en el centro del perfil (que no se mueve: su distancia al eje es el radio).
    /// </summary>
    private static (Solid Path, Point3d Axis) HelixPath(BuildContext c, Frame3d frame, SketchLoop outer)
    {
        var (point, axis) = c.Axis(c.F.Ref("axis") ?? TopoRef.Origin("z"));
        if (c.Flag("reverse")) axis = Vec.Scale(axis, -1);
        double pitch = c.Positive("pitch", "5");
        double height = c.Option("helixEnd", "turns") switch
        {
            "turns" => c.Number("turns", "5") * pitch,
            "height" => c.Positive("height", "25"),
            var e => throw new FeatureException($"«{e}» no es un fin de hélice (turns o height)."),
        };
        if (height <= 1e-9) throw new FeatureException("La hélice necesita al menos una fracción de vuelta.");
        double taper = c.F.Param("taper") is { Length: > 0 } ? c.Angle("taper") : 0;
        if (Math.Abs(taper) >= 80) throw new FeatureException("La conicidad de la hélice tiene que ser menor de 80°.");
        var (cx, cy) = Centroid(outer.Polygon);
        var start = frame.At(cx, cy);
        var off = Vec.Sub(start, point);
        double radius = Vec.Length(Vec.Sub(off, Vec.Scale(axis, Vec.Dot(off, axis))));
        if (radius < 1e-6) throw new FeatureException("El perfil está sobre el eje de la hélice: sepárelo (su distancia al eje es el radio).");
        // Cónica hacia dentro: el radio baja alto · tan(conicidad) y no puede llegar al perfil (la hélice se cruzaría).
        double profileRadius = outer.Polygon.Max(p => Math.Sqrt((p.X - cx) * (p.X - cx) + (p.Y - cy) * (p.Y - cy)));
        if (radius <= profileRadius) throw new FeatureException("El perfil cruza el eje de la hélice: sepárelo más que su propio radio.");
        if (radius + height * Math.Tan(taper * Math.PI / 180) <= profileRadius) throw new FeatureException("La hélice cónica llega al eje antes de acabar: menos conicidad, menos alto o más radio.");
        return (c.K.Helix(point, axis, start, pitch, height, taper * Math.PI / 180, c.Flag("leftHand")), axis);
    }

    /// <summary>Centroide de un polígono por la fórmula del área.</summary>
    private static (double X, double Y) Centroid(IReadOnlyList<(double X, double Y)> poly)
    {
        double a = 0, cx = 0, cy = 0;
        for (int i = 0; i < poly.Count; i++)
        {
            var (x0, y0) = poly[i];
            var (x1, y1) = poly[(i + 1) % poly.Count];
            double k = x0 * y1 - x1 * y0;
            a += k;
            cx += (x0 + x1) * k;
            cy += (y0 + y1) * k;
        }
        return Math.Abs(a) < 1e-12 ? (poly.Average(p => p.X), poly.Average(p => p.Y)) : (cx / (3 * a), cy / (3 * a));
    }

    // --- Recubrimiento ---

    private static FeatureResult BuildLoft(BuildContext c)
    {
        var ids = (c.F.Param("sections") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var sections = new List<(Frame3d Frame, SketchRegion Region, string Name)>();
        foreach (var id in ids)
        {
            var res = c.Prior(id, "La sección");
            string name = c.Part.Find(id)?.Name ?? id;
            var regions = SketchProfiles.Build(res.Sketch ?? throw new FeatureException($"{name} no es un boceto.")).Regions;
            if (regions.Count != 1) throw new FeatureException($"{name} tiene que tener un solo contorno cerrado (tiene {regions.Count.ToString(CultureInfo.InvariantCulture)}).");
            sections.Add((res.Plane ?? throw new FeatureException($"{name} no es un boceto."), regions[0], name));
        }
        var startPoint = c.F.Ref("startPoint") is { } sp ? c.Point(sp) : (Point3d?)null;
        var endPoint = c.F.Ref("endPoint") is { } ep ? c.Point(ep) : (Point3d?)null;
        if (sections.Count == 0 || sections.Count + (startPoint is null ? 0 : 1) + (endPoint is null ? 0 : 1) < 2)
            throw new FeatureException("El recubrimiento necesita al menos dos secciones (bocetos), o una y un punto.");
        int holes = sections[0].Region.Holes.Count;
        if (sections.Any(s => s.Region.Holes.Count != holes)) throw new FeatureException("Todas las secciones tienen que tener los mismos agujeros para recubrirlos.");
        if (holes > 0 && (startPoint is not null || endPoint is not null)) throw new FeatureException("Un recubrimiento hasta un punto no puede llevar agujeros.");
        bool ruled = c.Flag("ruled");
        var tool = LoftLoops(c, [.. sections.Select(s => (s.Frame, s.Region.Outer))], startPoint, endPoint, ruled);
        foreach (var chain in HoleChains(sections.Select(s => (s.Frame, s.Region)).ToList()))
            tool = c.Combine(BooleanOp.Cut, tool, LoftLoops(c, chain, null, null, ruled));
        var op = OpOf(c, "add");
        return c.Done(Apply(c, op, tool), tool, op);
    }

    /// <summary>
    /// Los agujeros de las secciones emparejados de una a la siguiente por el centroide más cercano (en 3D), no por el orden en que se
    /// dibujaron: con dos o más, ese orden cambia de un boceto a otro y el recubrimiento saldría cruzado.
    /// </summary>
    private static List<List<(Frame3d Frame, SketchLoop Loop)>> HoleChains(List<(Frame3d Frame, SketchRegion Region)> sections)
    {
        static Point3d Center(Frame3d f, SketchLoop l)
        {
            var (x, y) = Centroid(l.Polygon);
            return f.At(x, y);
        }
        var chains = sections[0].Region.Holes.Select(h => new List<(Frame3d, SketchLoop)> { (sections[0].Frame, h) }).ToList();
        for (int i = 1; i < sections.Count; i++)
        {
            var free = sections[i].Region.Holes.ToList();
            foreach (var chain in chains)
            {
                var (pf, pl) = chain[^1];
                var from = Center(pf, pl);
                var best = free.MinBy(h => Vec.Length(Vec.Sub(Center(sections[i].Frame, h), from)))!;
                free.Remove(best);
                chain.Add((sections[i].Frame, best));
            }
        }
        return chains;
    }

    /// <summary>Recubre los lazos en orden; los lados se llaman por el tramo de la primera sección que los genera, luego por los de las demás.</summary>
    private static NamedShape LoftLoops(BuildContext c, List<(Frame3d Frame, SketchLoop Loop)> loops, Point3d? start, Point3d? end, bool ruled)
    {
        var faces = new List<(Solid Face, int[] Edges, string[] Entities)>();
        var all = new List<Solid>();
        try
        {
            if (start is { } s) all.Add(c.K.Vertex(s));
            foreach (var (frame, loop) in loops)
            {
                var face = c.K.Profile(frame, [new ProfileLoop([.. loop.Segments.Select(x => x.Segment)])], out int[] edges);
                faces.Add((face, edges, [.. loop.Segments.Select(x => x.Entity)]));
                all.Add(face);
            }
            if (end is { } e) all.Add(c.K.Vertex(e));
            var (shape, history) = c.K.Loft(all, ruled);
            using (history)
            {
                var names = new TopoName?[c.K.Count(shape, SubshapeKind.Face)];
                foreach (var (face, edges, entities) in faces)
                    for (int i = 0; i < edges.Length; i++)
                        if (edges[i] > 0)
                            foreach (int j in c.K.Generated(history, face, SubshapeKind.Edge, edges[i], shape, SubshapeKind.Face))
                                names[j - 1] ??= new TopoName(c.F.Id, "side", entities[i]);
                foreach (int j in c.K.Caps(history, shape, last: false)) names[j - 1] ??= new TopoName(c.F.Id, "cap-start");
                foreach (int j in c.K.Caps(history, shape, last: true)) names[j - 1] ??= new TopoName(c.F.Id, "cap-end");
                return new NamedShape(shape, c.Finish(names));
            }
        }
        finally
        {
            foreach (var x in all) x.Dispose();
        }
    }

    // --- Rosca ---

    private static readonly double Tan30 = Math.Tan(Math.PI / 6);

    /// <summary>
    /// Rosca métrica ISO sobre una cara cilíndrica: exterior en un eje, interior en un agujero (se ve por dónde está el material).
    /// La métrica sale de agujeros.json (la que casa con el diámetro si es «auto») o se da a mano; «modeled» corta el surco ISO 68-1
    /// por barrido helicoidal, «cosmetic» solo la anota para el plano.
    /// </summary>
    private static FeatureResult BuildThread(BuildContext c)
    {
        var on = c.RequireBody("La rosca");
        int face = c.Faces(c.F.Ref("face") ?? throw new FeatureException("La rosca necesita una cara cilíndrica."), on)[0];
        var info = c.K.Face(on.Shape, face);
        if (info.Type != SurfaceType.Cylinder) throw new FeatureException("La rosca va sobre una cara cilíndrica: un eje o un agujero.");
        var axis = Vec.Normalize(info.AxisDirection);
        var origin = info.AxisPoint;

        // Dónde empieza y acaba la cara a lo largo del eje, por sus aristas.
        double lo = double.MaxValue, hi = double.MinValue;
        foreach (int e in c.K.Adjacent(on.Shape, SubshapeKind.Face, face, SubshapeKind.Edge))
        {
            var edge = c.K.Edge(on.Shape, e);
            foreach (var p in edge.Type == CurveType.Circle ? [edge.Center] : new[] { edge.Start, edge.End, edge.Mid })
            {
                double t = Vec.Dot(Vec.Sub(p, origin), axis);
                lo = Math.Min(lo, t);
                hi = Math.Max(hi, t);
            }
        }
        if (hi - lo < 1e-6) throw new FeatureException("La cara cilíndrica no tiene largo.");
        double radius = info.Radius;
        var radial = Perpendicular(axis, Vec.Sub(info.Centroid, Vec.Add(origin, Vec.Scale(axis, Vec.Dot(Vec.Sub(info.Centroid, origin), axis)))));
        var mid = Vec.Add(origin, Vec.Scale(axis, (lo + hi) / 2));
        bool Inside(double r) => c.K.Classify(on.Shape, Vec.Add(mid, Vec.Scale(radial, r))) == PointState.Inside;
        bool internalThread = Inside(radius + 0.01) && !Inside(radius - 0.01);
        if (!internalThread && !(Inside(radius - 0.01) && !Inside(radius + 0.01))) throw new FeatureException("No se ve de qué lado está el material de esa cara.");

        var (size, d, pitch) = ThreadSize(c, internalThread, radius);
        double h = Math.Sqrt(3) / 2 * pitch, rMinor = d / 2 - 5 * h / 8;
        if (!internalThread && (radius > d / 2 + 0.05 || radius <= rMinor))
            throw new FeatureException($"Una {size} exterior va sobre un eje de Ø{BuildContext.Mm(d)}, y esa cara mide Ø{BuildContext.Mm(2 * radius)}.");
        if (internalThread && (radius < rMinor - 0.05 || radius >= d / 2))
            throw new FeatureException($"Una {size} interior va en un agujero de Ø{BuildContext.Mm(2 * rMinor)} a Ø{BuildContext.Mm(d)} (broca Ø{BuildContext.Mm(d - pitch)}), y esa cara mide Ø{BuildContext.Mm(2 * radius)}.");

        // Empieza en un extremo de la cara (el de abajo del eje, o el otro con «al revés») y sigue hacia el otro.
        bool reverse = c.Flag("reverse");
        var dir = reverse ? Vec.Scale(axis, -1) : axis;
        var start = Vec.Add(origin, Vec.Scale(axis, reverse ? hi : lo));
        double full = hi - lo;
        double length = c.F.Param("length") is { Length: > 0 } ? c.Positive("length") : full;
        if (length > full + 1e-6) throw new FeatureException($"La rosca ({BuildContext.Mm(length)}) es más larga que la cara ({BuildContext.Mm(full)}).");
        double offset = c.F.Param("offset") is { Length: > 0 } ? c.Length("offset") : 0;
        if (offset < 0 || offset + length > full + 1e-6) throw new FeatureException("El desfase deja la rosca fuera de la cara.");

        string kind = internalThread ? "interior" : "exterior";
        bool left = c.Flag("leftHand");
        string hand = left ? " a izquierdas" : "";
        if (c.Option("mode", "cosmetic") == "cosmetic")
        {
            c.Notes.Add($"Rosca {HoleTable.ThreadDesignation(size, pitch)} {kind}{hand} cosmética, {BuildContext.Mm(length)} (ISO 68-1)");
            return c.Done(on);
        }
        if (c.Option("mode", "cosmetic") != "modeled") throw new FeatureException($"«{c.Option("mode", "")}» no es un tipo de rosca (cosmetic o modeled).");

        // Un extremo está libre si justo fuera de él, a media altura del filete, no hay material: ahí el surco sale de la pieza.
        double rProbe = (d / 2 + rMinor) / 2;
        bool Free(double t) => c.K.Classify(on.Shape, Vec.Add(Vec.Add(origin, Vec.Scale(axis, t)), Vec.Scale(radial, rProbe))) != PointState.Inside;
        double t0 = reverse ? hi - offset : lo + offset, t1 = reverse ? t0 - length : t0 + length;
        bool freeStart = offset < 1e-6 && Free(t0 - Math.Sign(t1 - t0) * 0.01);
        bool freeEnd = offset + length > full - 1e-6 && Free(t1 + Math.Sign(t1 - t0) * 0.01);
        double clearance = c.F.Param("clearance") is { Length: > 0 } ? c.Length("clearance") : 0;
        if (clearance < 0) throw new FeatureException("La holgura radial no puede ser negativa.");
        if (clearance > pitch / 4)
        {
            c.Notes.Add($"Holgura de rosca {BuildContext.Mm(clearance)} limitada a P/4 = {BuildContext.Mm(pitch / 4)}");
            clearance = pitch / 4;
        }

        var groove = ThreadGroove(c, start, dir, radial, d, pitch, internalThread, offset, length, freeStart, freeEnd, left, clearance, "");
        c.Notes.Add($"Rosca {HoleTable.ThreadDesignation(size, pitch)} {kind}{hand} modelada, {BuildContext.Mm(length)} (perfil ISO 68-1{(clearance > 0 ? ", holgura radial " + BuildContext.Mm(clearance) : "")})");
        return c.Done(c.Combine(BooleanOp.Cut, on, groove), groove, BooleanOp.Cut);
    }

    /// <summary>La métrica: la elegida en agujeros.json, la que casa con el diámetro («auto») o una a mano (diámetro y paso).</summary>
    private static (string Size, double D, double Pitch) ThreadSize(BuildContext c, bool internalThread, double radius)
    {
        string size = c.Option("size", "auto");
        if (size == "custom")
        {
            double d = c.Positive("diameter"), p = c.Positive("pitch");
            return ($"M{d.ToString("0.###", CultureInfo.InvariantCulture)}", d, p);
        }
        var table = HoleTable.Default;
        var spec = size == "auto"
            ? table.Rows.MinBy(r => Math.Abs((internalThread ? r.TapDrill : r.D) - 2 * radius))!
            : table.Find(size) ?? throw new FeatureException($"«{size}» no está en agujeros.json.");
        return (spec.Size, spec.D, spec.Pitch);
    }

    private static Point3d Perpendicular(Point3d axis, Point3d hint)
    {
        if (Vec.Length(hint) > 1e-6) return Vec.Normalize(hint);
        var any = Math.Abs(axis.X) < 0.9 ? new Point3d(1, 0, 0) : new Point3d(0, 1, 0);
        return Vec.Normalize(Vec.Sub(any, Vec.Scale(axis, Vec.Dot(any, axis))));
    }

    /// <summary>
    /// El surco de una rosca ISO 68-1 (60°, H = √3/2·P): para una exterior, fondo plano de P/4 en el diámetro menor
    /// (d − 5H/4) y abierto 7P/8 en el mayor; para una interior, fondo de P/8 en el mayor y 3P/4 en el menor. El trapecio va en
    /// el semiplano del eje, un poco más allá de la superficie para no dejar caras coincidentes, y se barre por la hélice con la
    /// binormal en el eje. En un extremo libre la hélice empieza (o acaba) una vuelta antes, fuera de la pieza, para que el filete
    /// salga entero; en uno que no lo es, el surco acaba dentro. Con holgura (FDM) el perfil se separa del material y el diámetro
    /// de cresta del otro lado se rebaja lo mismo.
    /// </summary>
    private static NamedShape ThreadGroove(BuildContext c, Point3d axisStart, Point3d dir, Point3d radialHint, double d, double pitch, bool internalThread,
        double start, double length, bool overshootStart, bool overshootEnd, bool leftHanded, double clearance, string entity)
    {
        double h = Math.Sqrt(3) / 2 * pitch, rMajor = d / 2, rMinor = rMajor - 5 * h / 8, e = 0.05 * pitch;
        var radial = Perpendicular(dir, Vec.Sub(radialHint, Vec.Scale(dir, Vec.Dot(radialHint, dir))));
        double before = overshootStart ? pitch : -pitch / 2, after = overshootEnd ? pitch : -pitch / 2;
        double s0 = start - before, height = length + before + after;
        if (height <= pitch / 4) throw new FeatureException("La rosca es demasiado corta para su paso.");
        var frame = new Frame3d(Vec.Add(axisStart, Vec.Scale(dir, s0)), radial, Vec.Cross(radial, dir));

        // (u radial, v axial) del trapecio, con el nombre de la cara de cada tramo.
        (double U, double V, string Name)[] pts;
        if (!internalThread)
        {
            double root = rMinor - clearance, top = rMajor - clearance + e;
            double w0 = pitch / 8, w1 = pitch / 8 + (top - root) * Tan30;
            pts = [(root, -w0, "flank-start"), (top, -w1, "crest"), (top, w1, "flank-end"), (root, w0, "root")];
        }
        else
        {
            double root = rMajor + clearance, bottom = rMinor + clearance - e;
            double w0 = pitch / 16, w1 = pitch / 16 + (root - bottom) * Tan30;
            pts = [(bottom, -w1, "flank-start"), (root, -w0, "root"), (root, w0, "flank-end"), (bottom, w1, "crest")];
        }
        var segs = Enumerable.Range(0, 4).Select(i => ProfileSegment.Line(pts[i].U, pts[i].V, pts[(i + 1) % 4].U, pts[(i + 1) % 4].V)).ToList();
        string prefix = entity.Length > 0 ? entity + "/" : "";
        NamedShape groove;
        using (var face = c.K.Profile(frame, [new ProfileLoop(segs)], out int[] edges))
        using (var helix = c.K.Helix(frame.Origin, dir, frame.At((pts[0].U + pts[1].U) / 2, 0), pitch, height, 0, leftHanded))
            groove = c.Sweep(face, edges, [.. pts.Select(p => prefix + p.Name)], helix, SweepOrientation.FixedBinormal, dir, SweepTransition.Transformed, 1, role: "thread");
        if (clearance <= 0) return groove;

        // Con holgura, la cresta del otro lado baja (exterior) o sube (interior) lo mismo: un tubo a lo largo de la rosca.
        double r1 = internalThread ? rMinor - e : rMajor - clearance, r2 = internalThread ? rMinor + clearance : rMajor + e;
        var basePoint = Vec.Add(axisStart, Vec.Scale(dir, start));
        using var outer = c.K.Cylinder(basePoint, dir, r2, length);
        using var inner = c.K.Cylinder(basePoint, dir, r1, length);
        var tube = c.K.Combine(BooleanOp.Cut, outer, inner);
        var tubeNamed = new NamedShape(tube, [.. Enumerable.Repeat(new TopoName(c.F.Id, "thread", prefix + "clearance"), c.K.Count(tube, SubshapeKind.Face))]);
        return c.Combine(BooleanOp.Fuse, groove, tubeNamed);
    }

    // --- Varios cuerpos ---

    /// <summary>Los sólidos del cuerpo, cada uno con los nombres de sus caras.</summary>
    private static List<NamedShape> Solids(BuildContext c, NamedShape on)
    {
        int n = c.K.Count(on.Shape, SubshapeKind.Solid);
        if (n <= 1) return [on];
        var list = new List<NamedShape>();
        for (int k = 1; k <= n; k++)
        {
            var faces = c.K.Adjacent(on.Shape, SubshapeKind.Solid, k, SubshapeKind.Face);
            list.Add(new NamedShape(c.K.Subshape(on.Shape, SubshapeKind.Solid, k), [.. faces.Select(f => on.Names[f - 1])]));
        }
        return list;
    }

    /// <summary>Los cuerpos juntos en un compuesto (uno solo, tal cual).</summary>
    private static NamedShape Join(BuildContext c, List<NamedShape> parts) =>
        parts.Count == 1 ? parts[0] : new NamedShape(c.K.Compound([.. parts.Select(p => p.Shape)]), [.. parts.SelectMany(p => p.Names)]);

    /// <summary>El cuerpo (desde 1) que nombra la referencia: el sólido que contiene su cara.</summary>
    private static int BodyIndex(BuildContext c, TopoRef r, NamedShape on)
    {
        var face = r.Faces is [var f] ? f : r;
        int index = c.Faces(face, on)[0];
        var owners = c.K.Adjacent(on.Shape, SubshapeKind.Face, index, SubshapeKind.Solid);
        return owners.Length > 0 ? owners[0] : 1;
    }

    /// <summary>Los cuerpos elegidos en la lista de referencias, o todos si no hay ninguno.</summary>
    private static HashSet<int> BodySet(BuildContext c, string key, NamedShape on, int count)
    {
        var chosen = c.F.RefList(key).Select(r => BodyIndex(c, r, on)).ToHashSet();
        return chosen.Count > 0 ? chosen : [.. Enumerable.Range(1, count)];
    }

    /// <summary>Booleana con nombres que devuelve null si no queda sólido (partir: el plano no llega a ese lado).</summary>
    private static NamedShape? TryCombine(BuildContext c, BooleanOp op, NamedShape a, NamedShape b)
    {
        var (shape, history) = c.K.CombineTracked(op, a.Shape, b.Shape);
        using (history)
        {
            if (c.K.Count(shape, SubshapeKind.Solid) == 0)
            {
                shape.Dispose();
                return null;
            }
            return new NamedShape(shape, c.Finish(c.Trace(history, shape, a, b)));
        }
    }

    /// <summary>Combinar cuerpos (como SolidWorks): el principal suma, resta o interseca los demás; «conservar» deja las herramientas.</summary>
    private static FeatureResult BuildCombine(BuildContext c)
    {
        var on = c.RequireBody("Combinar");
        var solids = Solids(c, on);
        if (solids.Count < 2) throw new FeatureException("Combinar necesita una pieza de varios cuerpos (cree uno con «cuerpo nuevo»).");
        int target = BodyIndex(c, c.F.Ref("target") ?? throw new FeatureException("Elija el cuerpo principal."), on);
        var tools = c.F.RefList("bodies").Select(r => BodyIndex(c, r, on)).Where(k => k != target).Distinct().ToList();
        if (tools.Count == 0) tools = [.. Enumerable.Range(1, solids.Count).Where(k => k != target)];
        var op = c.Option("op", "add") switch
        {
            "add" => BooleanOp.Fuse,
            "cut" => BooleanOp.Cut,
            "intersect" => BooleanOp.Common,
            var o => throw new FeatureException($"«{o}» no es una combinación (add, cut o intersect)."),
        };
        var result = solids[target - 1];
        foreach (int k in tools) result = c.Combine(op, result, solids[k - 1]);
        bool keep = c.Flag("keepTools");
        var parts = new List<NamedShape>();
        for (int k = 1; k <= solids.Count; k++)
        {
            if (k == target) parts.Add(result);
            else if (keep || !tools.Contains(k)) parts.Add(solids[k - 1]);
        }
        return c.Done(Join(c, parts));
    }

    /// <summary>
    /// Partir por un plano (o una cara plana) o por la superficie extendida de una cara: cada cuerpo elegido queda en dos, con
    /// las caras del corte llamadas «split» por su lado («below», contra la normal, y «above»); «keep» deja uno de los lados.
    /// </summary>
    private static FeatureResult BuildSplit(BuildContext c)
    {
        var on = c.RequireBody("Partir");
        var solids = Solids(c, on);
        var chosen = BodySet(c, "bodies", on, solids.Count);
        // La cara manda sobre el plano: así «partir por la superficie de una cara» funciona aunque la operación naciera con un plano.
        Solid half;
        if (c.F.Ref("face") is { } faceRef)
        {
            int face = c.Faces(faceRef, on)[0];
            var info = c.K.Face(on.Shape, face);
            var reference = Vec.Add(info.Centroid, Vec.Scale(info.Normal, c.Flag("flip") ? 1e-3 : -1e-3));
            double extent = Vec.Length(c.K.Bounds(on.Shape).Size) + 10;
            half = c.K.HalfSpace(on.Shape, face, reference, extent);
        }
        else if (c.F.Ref("plane") is { } planeRef)
        {
            var plane = c.Plane(planeRef);
            var n = c.Flag("flip") ? Vec.Scale(plane.Normal, -1) : plane.Normal;
            half = c.K.HalfSpace(Vec.Add(plane.Origin, Vec.Scale(n, c.F.Param("offset") is { Length: > 0 } ? c.Length("offset") : 0)), n);
        }
        else throw new FeatureException("Partir necesita un plano o una cara.");

        string keep = c.Option("keep", "both");
        if (keep is not ("both" or "below" or "above")) throw new FeatureException($"«{keep}» no es qué conservar (both, below o above).");
        int faceCount = c.K.Count(half, SubshapeKind.Face);
        // Cada mitad lleva el cuerpo de origen (desde 0) como instancia: partir dos cuerpos no deja dos «split/above» iguales.
        NamedShape Side(string side, int body) => new(half, [.. Enumerable.Repeat(new TopoName(c.F.Id, "split", side, body), faceCount)]);
        var parts = new List<NamedShape>();
        bool cut = false;
        using (half)
        {
            for (int k = 1; k <= solids.Count; k++)
            {
                if (!chosen.Contains(k))
                {
                    parts.Add(solids[k - 1]);
                    continue;
                }
                var low = TryCombine(c, BooleanOp.Common, solids[k - 1], Side("below", k - 1));
                var high = TryCombine(c, BooleanOp.Cut, solids[k - 1], Side("above", k - 1));
                cut |= low is not null && high is not null;
                if (keep != "above" && low is not null) parts.Add(low);
                if (keep != "below" && high is not null) parts.Add(high);
            }
        }
        if (!cut) throw new FeatureException("El plano de corte no atraviesa ningún cuerpo elegido.");
        if (parts.Count == 0) throw new FeatureException("Al partir no queda ningún cuerpo de ese lado.");
        return c.Done(Join(c, parts));
    }

    /// <summary>Mover o copiar cuerpos: giro alrededor de un eje y traslación. Mover conserva los nombres; la copia se llama «copy» #1.</summary>
    private static FeatureResult BuildMoveBody(BuildContext c)
    {
        var on = c.RequireBody("Mover cuerpo");
        var solids = Solids(c, on);
        var chosen = BodySet(c, "bodies", on, solids.Count);
        var offset = new Point3d(c.Length("dx", "0"), c.Length("dy", "0"), c.Length("dz", "0"));
        double angle = c.F.Param("angle") is { Length: > 0 } ? c.Angle("angle") : 0;
        double[] m = Vec.TranslationMatrix(default);
        if (Math.Abs(angle) > 1e-12)
        {
            var (p, axis) = c.Axis(c.F.Ref("axis") ?? throw new FeatureException("El giro necesita un eje."));
            m = Vec.RotationMatrix(p, axis, angle * Math.PI / 180);
        }
        m[3] += offset.X;
        m[7] += offset.Y;
        m[11] += offset.Z;
        bool copy = c.Flag("copy");
        if (Vec.Length(offset) < 1e-12 && Math.Abs(angle) <= 1e-12) throw new FeatureException("Diga cuánto mover o girar el cuerpo.");
        var parts = new List<NamedShape>();
        for (int k = 1; k <= solids.Count; k++)
        {
            var s = solids[k - 1];
            if (!chosen.Contains(k))
            {
                parts.Add(s);
                continue;
            }
            var moved = c.K.Transform(s.Shape, m);
            if (copy)
            {
                parts.Add(s);
                parts.Add(new NamedShape(moved, [.. s.Names.Select(n => new TopoName(c.F.Id, "copy", n.ToString(), 1))]));
            }
            else parts.Add(new NamedShape(moved, s.Names));
        }
        return c.Done(Join(c, parts));
    }
}
