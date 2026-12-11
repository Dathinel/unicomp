// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using Unicomp.Core.Cad.Kernel;
using Unicomp.Core.Fabrication;

namespace Unicomp.Core.Cad;

/// <summary>
/// Las operaciones de lámina y chapa (diseno-cad.md §5, ronda C5): caja de láminas, bisagra viva, brida base, brida de arista,
/// dobladillo, doblez sobre línea y desplegar. Cada una deja, además del cuerpo, las láminas (<see cref="SheetState"/>) con su
/// marco en el 3D y su sitio en el desarrollo; el desarrollo final sale de <see cref="SheetFlats"/>.
/// </summary>
public sealed partial class PartRegenerator
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private static readonly CultureInfo Es = Mechanics.SpanishNumbers.Culture;

    // --- Caja de láminas (§5.1) ---

    private static FeatureResult BuildBox(BuildContext c)
    {
        double t = Thickness(c);
        BoxBottom bottom = c.Option("bottom", "fingers") switch
        {
            "fingers" => BoxBottom.Fingers,
            "plate" => BoxBottom.Plate,
            "none" => BoxBottom.None,
            var o => throw new FeatureException($"«{o}» no es un fondo de caja (fingers, plate, none)."),
        };
        BoxTop top = c.Option("top", "open") switch
        {
            "open" => BoxTop.Open,
            "fingers" => BoxTop.Fingers,
            "gable" => BoxTop.Gable,
            var o => throw new FeatureException($"«{o}» no es una tapa de caja (open, fingers, gable)."),
        };
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string item in c.Option("names", "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            if (item.Split('=', 2) is [var k, var v]) names[k.Trim()] = v.Trim();
        var spec = new BoxSpec(c.Positive("length", "100"), c.Positive("width", "60"), c.Positive("height", "40"), t)
        {
            Inner = c.Option("measure", "outer") == "inner",
            Fingers = c.F.Param("fingers") is { Length: > 0 } ? c.Count("fingers", "1") : 0,
            FingerWidth = c.F.Param("fingerWidth") is { Length: > 0 } ? c.Positive("fingerWidth") : double.NaN,
            Clearance = c.Length("clearance", "0"),
            Bottom = bottom,
            PlateLeft = c.Length("plateLeft", "10"), PlateRight = c.Length("plateRight", "10"),
            PlateFront = c.Length("plateFront", "10"), PlateBack = c.Length("plateBack", "10"),
            TabsLong = (int)Math.Round(c.Number("tabsLong", "3")), TabsShort = (int)Math.Round(c.Number("tabsShort", "2")),
            TabWidth = c.Positive("tabWidth", "20"),
            Top = top,
            Slope = c.Angle("slope", "30"), EaveSide = c.Length("eaveSide", "20"), EaveGable = c.Length("eaveGable", "15"), RoofTab = c.Positive("roofTab", "15"),
            Names = names,
        };
        var (panels, slots) = BoxGenerator.Build(spec);

        var shapes = new List<NamedShape>();
        var regions = new List<SheetRegion>(c.Sheet?.Regions ?? []);
        var pieces = new List<SheetPiece>(c.Sheet?.Pieces ?? []);
        bool labels = c.Flag("labels");
        foreach (var p in panels)
        {
            string key = $"{c.F.Id}:{p.Key}";
            var outline = SheetGeometry.CounterClockwise(SheetGeometry.Polygon([.. p.Outline]));
            shapes.Add(PlateSolid(c, key, p.Frame, outline, p.Holes, t));
            regions.Add(new SheetRegion(key, key, outline, p.Frame, default, new Pt(1, 0), t));
            var (min, max) = Bounds(outline);
            pieces.Add(new SheetPiece(key, p.Name, null)
            {
                Labels = labels ? [new TextItem(Layer.Engrave, (min.X + max.X) / 2, (min.Y + max.Y) / 2, Math.Clamp((max.Y - min.Y) / 8, 3, 6), p.Name)] : [],
            });
        }

        // Regla Slot (diseno-mecanica.md §5.1): ranura − espesor de la pestaña en [0, 0,2] mm.
        if (slots.FirstOrDefault(s => s.Play < -1e-9 || s.Play > 0.2 + 1e-9) is { } bad)
            c.Warning = string.Create(Es, $"La holgura de encaje de {bad.Play:0.###} mm sale de la regla Slot (0 a 0,2 mm): ajuste «holgura».");
        var (fh, corners) = BoxFingerHeight(spec);
        c.Notes.Add(string.Create(Es, $"Caja de {(spec.Inner ? "interior" : "exterior")} {spec.L:0.##} × {spec.W:0.##} × {spec.H:0.##} mm en lámina de {t:0.##} mm: {panels.Count} láminas, dedos de {fh:0.##} mm ({fh / t:0.#} T){(slots.Count > 0 ? $", {slots.Count} ranuras de {t + spec.Clearance:0.##} mm" : "")}."));
        if (corners == 1) c.Notes.Add("Las esquinas quedan a tope, sin dedos: la caja es muy baja para tres (ponga más alto o menos espesor).");
        if (fh < 2 * t - 1e-9 || fh > 3 * t + 1e-9) c.Notes.Add(string.Create(Es, $"Los dedos de las esquinas miden {fh / t:0.#} T: lo recomendable es de 2 a 3 T."));

        var all = c.Body is { } on ? [on, .. shapes] : shapes;
        c.SheetOut = (c.Sheet ?? new SheetState()) with { Regions = regions, Pieces = pieces };
        return c.Done(Compound(c, all));
    }

    private static (double Height, int Count) BoxFingerHeight(BoxSpec s)
    {
        double h = s.Inner ? s.H + (s.Bottom == BoxBottom.Fingers ? s.T : 0) + (s.Top == BoxTop.Fingers ? s.T : 0) : s.H;
        int n = s.Fingers > 0 ? s.Fingers : BoxGenerator.OddCount(h, s.FingerTarget, s.T);
        return (h / n, n);
    }

    /// <summary>T: el parámetro «thickness» o el espesor nominal del material de la instancia.</summary>
    private static double Thickness(BuildContext c)
    {
        if (c.F.Param("thickness") is not { Length: > 0 } && c.Context?.Thickness is null)
            throw new FeatureException("La lámina necesita su espesor: póngale material a la pieza en Mecánica (T) o un espesor a la operación.");
        return c.Positive("thickness", "T");
    }

    private static NamedShape Compound(BuildContext c, List<NamedShape> parts) =>
        parts.Count == 1 ? parts[0] : new NamedShape(c.K.Compound([.. parts.Select(p => p.Shape)]), [.. parts.SelectMany(p => p.Names)]);

    private static (Pt Min, Pt Max) Bounds(IReadOnlyList<Vertex> loop)
    {
        var d = new Drawing2D();
        d.Polylines.Add(new Polyline(Layer.Cut, loop, true));
        return d.Bounds();
    }

    /// <summary>
    /// Una lámina plana: el contorno (antihorario, en el marco) con sus agujeros, extruido T por la normal. Los lados son
    /// <c>sheet-edge</c> con la entidad «clave.eN» (el tramo N del contorno) o «clave.hK.N» (de un agujero) y las tapas,
    /// <c>sheet-bottom</c> y <c>sheet-top</c> con la clave.
    /// </summary>
    private static NamedShape PlateSolid(BuildContext c, string key, Frame3d frame, IReadOnlyList<Vertex> outline, IReadOnlyList<IReadOnlyList<Pt>> holes, double t)
    {
        var loops = new List<ProfileLoop> { new(Segments(outline)) };
        var entities = Enumerable.Range(0, outline.Count).Select(i => $"{key}.e{i.ToString(Inv)}").ToList();
        for (int h = 0; h < holes.Count; h++)
        {
            loops.Add(new ProfileLoop(Segments(SheetGeometry.Polygon([.. holes[h]])), 0));
            entities.AddRange(Enumerable.Range(0, holes[h].Count).Select(i => $"{key}.h{h.ToString(Inv)}.{i.ToString(Inv)}"));
        }
        using var profile = c.K.Profile(frame, loops, out int[] edges);
        var tool = c.Prism(profile, edges, entities, Vec.Scale(frame.Normal, t), "sheet-edge");
        return Caps(tool, key);
    }

    private static NamedShape Caps(NamedShape s, string key) =>
        s with { Names = [.. s.Names.Select(n => n.Role switch { "cap-start" => n with { Role = "sheet-bottom", Entity = key }, "cap-end" => n with { Role = "sheet-top", Entity = key }, _ => n })] };

    /// <summary>Los tramos del kernel de un contorno con abultamientos (un arco horario va como antihorario de b a a).</summary>
    internal static List<ProfileSegment> Segments(IReadOnlyList<Vertex> loop)
    {
        var segs = new List<ProfileSegment>();
        for (int i = 0; i < loop.Count; i++)
        {
            Vertex a = loop[i], b = loop[(i + 1) % loop.Count];
            if (Math.Abs(a.Bulge) < 1e-12)
            {
                segs.Add(ProfileSegment.Line(a.X, a.Y, b.X, b.Y));
                continue;
            }
            var (center, _) = Geometry2D.Arc(a.P, b.P, a.Bulge);
            segs.Add(a.Bulge > 0 ? ProfileSegment.Arc(a.X, a.Y, b.X, b.Y, center.X, center.Y) : ProfileSegment.Arc(b.X, b.Y, a.X, a.Y, center.X, center.Y));
        }
        return segs;
    }

    /// <summary>La lámina sobre cuya cara está el plano (paralelo y en su cara de abajo o de arriba) y que contiene el punto.</summary>
    private static SheetRegion RegionOn(BuildContext c, Frame3d plane, Point3d probe)
    {
        var sheet = c.Sheet ?? throw new FeatureException("No hay láminas antes en el árbol: empiece con una brida base o una caja.");
        foreach (var r in sheet.Regions)
        {
            if (Math.Abs(Math.Abs(Vec.Dot(r.Frame.Normal, plane.Normal)) - 1) > 1e-6) continue;
            var (p, w) = r.Local(probe);
            if (Math.Abs(w) > 1e-4 && Math.Abs(w - r.Thickness) > 1e-4) continue;
            if (Geometry2D.Contains(Geometry2D.Flatten(new Polyline(Layer.Cut, r.Outline, true)), p)) return r;
        }
        throw new FeatureException("El boceto no está sobre la cara de una lámina: dibújelo en la cara de arriba o de abajo.");
    }

    // --- Bisagra viva (§5.1) ---

    private static FeatureResult BuildLivingHinge(BuildContext c)
    {
        var sk = c.Prior(c.F.Param("sketch"), "El boceto de la región de la bisagra");
        var frame = sk.Plane ?? throw new FeatureException("La bisagra necesita un boceto.");
        var region = SketchOf(c).Regions.FirstOrDefault() ?? throw new FeatureException("La bisagra necesita un rectángulo cerrado en el boceto.");
        var poly = region.Outer.Polygon;
        if (poly.Count != 4) throw new FeatureException("La región de la bisagra tiene que ser un rectángulo.");
        var center = frame.At(poly.Average(p => p.X), poly.Average(p => p.Y));
        var sheetRegion = RegionOn(c, frame, center);
        var local = poly.Select(p => sheetRegion.Local(frame.At(p.X, p.Y)).P).ToList();
        Pt e1 = local[1] - local[0], e2 = local[3] - local[0];
        if (Math.Abs(Pt.Dot(e1.Unit, e2.Unit)) > 1e-6) throw new FeatureException("La región de la bisagra tiene que ser un rectángulo.");
        bool alongLong = c.Option("direction", "long") != "short";
        var (ax, ay) = (e1.Length >= e2.Length) == alongLong ? (e1.Unit, e2.Unit) : (e2.Unit, e1.Unit);
        double sMin = local.Min(p => Pt.Dot(p, ax)), sMax = local.Max(p => Pt.Dot(p, ax)), yMin = local.Min(p => Pt.Dot(p, ay)), yMax = local.Max(p => Pt.Dot(p, ay));
        double span = sMax - sMin, depth = yMax - yMin, t = sheetRegion.Thickness;
        double lc = c.Positive("cutLength", "20"), gap = c.Positive("gap", "3"), pitch = c.Positive("pitch", "2");
        double w = c.F.Param("slotWidth") is { Length: > 0 } ? c.Positive("slotWidth") : Math.Max(c.Context?.Kerf ?? 0.15, 0.05);
        if (w >= pitch) throw new FeatureException("El paso entre filas tiene que ser mayor que el ancho del corte.");
        if (lc <= gap) throw new FeatureException("El corte tiene que ser más largo que el puente: si no, las lamas no se tuercen.");
        if (lc + 2 * gap > span) throw new FeatureException("Los cortes no caben en la región: acórtelos o agrande la región.");

        Pt At(double s, double y) => ax * s + ay * y;
        var cuts = new List<(Pt A, Pt B)>();
        for (int row = 0; pitch * (row + 0.5) <= depth - pitch / 2 + 1e-9; row++)
        {
            double y = yMin + pitch * (row + 0.5), first = sMin + gap - (row % 2 == 1 ? (lc + gap) / 2 : 0);
            for (double s0 = first; s0 < sMax - gap; s0 += lc + gap)
            {
                double a = Math.Max(s0, sMin + gap), b = Math.Min(s0 + lc, sMax - gap);
                if (b - a >= gap - 1e-9) cuts.Add((At(a, y), At(b, y)));
            }
        }
        if (cuts.Count == 0) throw new FeatureException("La región es muy estrecha para una fila de cortes.");

        // Cada corte es una ranura del ancho del láser que atraviesa la lámina (un poco más, para no dejar caras coincidentes).
        var loops = new List<ProfileLoop>();
        var entities = new List<string>();
        for (int i = 0; i < cuts.Count; i++)
        {
            var (a, b) = cuts[i];
            var n = ay * (w / 2);
            loops.Add(new ProfileLoop(Segments(SheetGeometry.Polygon(a - n, b - n, b + n, a + n))));
            entities.AddRange(Enumerable.Range(0, 4).Select(k => $"hinge{i.ToString(Inv)}.{k.ToString(Inv)}"));
        }
        var cutFrame = sheetRegion.Frame with { Origin = sheetRegion.At(0, 0, -0.01) };
        using var profile = c.K.Profile(cutFrame, loops, out int[] edges);
        var tool = c.Prism(profile, edges, entities, Vec.Scale(sheetRegion.Frame.Normal, t + 0.02), "hinge");

        // Radio mínimo: cada lama (paso − corte de ancho, T de canto) se tuerce entre dos puentes; γ = b·Δφ/ℓ con Δφ = paso/R.
        double lamella = pitch - w, free = (lc - gap) / 2, strain = c.Positive("strain", "0.015");
        double rMin = Math.Min(lamella, t) * pitch / (free * strain), maxAngle = depth / rMin * 180 / Math.PI;
        int rows = cuts.Select(x => Math.Round(Pt.Dot(x.A, ay), 6)).Distinct().Count();
        c.Notes.Add(string.Create(Es, $"Bisagra viva: {rows} filas cada {pitch:0.##} mm, cortes de {lc:0.##} mm con puentes de {gap:0.##} mm; radio mínimo estimado {rMin:0.#} mm (lamas de {lamella:0.##} mm torcidas en {free:0.#} mm con γ {strain * 100:0.#} %), hasta {Math.Min(maxAngle, 360):0}° en esta región (verificar con un ensayo, diseno-mecanica.md §5.4)."));

        var hinge = new SheetHinge(sheetRegion.Key, [.. local], cuts, w);
        c.SheetOut = c.Sheet! with { Hinges = [.. c.Sheet!.Hinges, hinge] };
        return c.Done(c.Combine(BooleanOp.Cut, c.RequireBody("La bisagra viva"), tool), tool, BooleanOp.Cut);
    }

    // --- Chapa doblada (§5.2) ---

    private static double BendRadius(BuildContext c, SheetPiece? piece, double t)
    {
        if (c.F.Param("radius") is { Length: > 0 }) return c.Positive("radius");
        return piece?.Radius ?? SheetTable.Default.MinRadius(c.Context?.MaterialId, t) ?? t;
    }

    private static double KFactor(BuildContext c, SheetPiece? piece, double r, double t)
    {
        if (c.F.Param("kFactor") is { Length: > 0 })
        {
            double k = c.Number("kFactor");
            return k is > 0 and <= 0.5 ? k : throw new FeatureException("El factor K tiene que estar entre 0 y 0,5.");
        }
        return piece?.K ?? SheetTable.Default.K(c.Context?.MaterialId, r, t);
    }

    /// <summary>Ámbar si el radio es menor que el mínimo del material (build\chapa.json): se agrieta al doblar.</summary>
    private static void CheckRadius(BuildContext c, double r, double t)
    {
        if (SheetTable.Default.MinRadius(c.Context?.MaterialId, t) is { } min && r < min - 1e-9)
            c.Warning = string.Create(Es, $"Radio interior de {r:0.##} mm, menor que el mínimo de {min:0.##} mm para {c.Context?.MaterialId} de {t:0.##} mm (chapa.json): se agrieta.");
    }

    private static FeatureResult BuildBaseFlange(BuildContext c)
    {
        var (_, frame, _, regions) = SketchOf(c);
        if (regions.Count == 0) throw new FeatureException("La brida base necesita un contorno cerrado en el boceto.");
        var region = regions[0];
        double t = Thickness(c);
        bool reverse = c.Flag("reverse");
        // Al revés: la normal y el eje y del marco cambian de signo (las coordenadas del boceto se reflejan en v).
        var f = reverse ? frame with { Normal = Vec.Scale(frame.Normal, -1) } : frame;
        Vertex Map(Vertex v) => reverse ? new Vertex(v.X, -v.Y, -v.Bulge) : v;
        var outline = SheetGeometry.CounterClockwise([.. Loop(region.Outer).Select(Map)]);
        var sheet = c.Sheet ?? new SheetState();
        string key = sheet.NewKey("P");
        double r = BendRadius(c, null, t), k = KFactor(c, null, r, t);
        var body = PlateSolidArcs(c, key, f, outline, region.Holes, reverse, t);
        c.Notes.Add(string.Create(Es, $"Chapa de {t:0.##} mm, radio interior {r:0.##} mm, K {k:0.###}."));
        CheckRadius(c, r, t);
        c.SheetOut = sheet with
        {
            Pieces = [.. sheet.Pieces, new SheetPiece(key, c.Option("name", c.Part.Name), outline) { Radius = r, K = k }],
            Regions = [.. sheet.Regions, new SheetRegion(key, key, outline, f, default, new Pt(1, 0), t)],
        };
        return c.Done(c.Combine(BooleanOp.Fuse, c.Body, body));
    }

    /// <summary>Como <see cref="PlateSolid"/>, con los agujeros del boceto tal cual (arcos incluidos).</summary>
    private static NamedShape PlateSolidArcs(BuildContext c, string key, Frame3d frame, IReadOnlyList<Vertex> outline, IReadOnlyList<SketchLoop> holes, bool mirror, double t)
    {
        var loops = new List<ProfileLoop> { new(Segments(outline)) };
        var entities = Enumerable.Range(0, outline.Count).Select(i => $"{key}.e{i.ToString(Inv)}").ToList();
        for (int h = 0; h < holes.Count; h++)
        {
            var loop = Loop(holes[h]).Select(v => mirror ? new Vertex(v.X, -v.Y, -v.Bulge) : v).ToList();
            loops.Add(new ProfileLoop(Segments(loop), 0));
            entities.AddRange(Enumerable.Range(0, loop.Count).Select(i => $"{key}.h{h.ToString(Inv)}.{i.ToString(Inv)}"));
        }
        using var profile = c.K.Profile(frame, loops, out int[] edges);
        return Caps(c.Prism(profile, edges, entities, Vec.Scale(frame.Normal, t), "sheet-edge"), key);
    }

    /// <summary>Un lazo del boceto como vértices con abultamiento, en el orden en que se recorre (una circunferencia, dos medias).</summary>
    private static List<Vertex> Loop(SketchLoop loop)
    {
        var v = new List<Vertex>();
        if (loop.Segments is [{ Segment.Kind: ProfileSegmentKind.Circle } only])
        {
            var s = only.Segment;
            return [new Vertex(s.Cx + s.R, s.Cy, 1), new Vertex(s.Cx - s.R, s.Cy, 1)];
        }
        Pt? last = null;
        foreach (var ns in loop.Segments)
        {
            var s = ns.Segment;
            Pt p1 = new(s.X1, s.Y1), p2 = new(s.X2, s.Y2);
            bool forward = last is null ? Forward(loop, p1, p2) : (last.Value - p1).Length <= (last.Value - p2).Length;
            var (a, b) = forward ? (p1, p2) : (p2, p1);
            double bulge = 0;
            if (s.Kind == ProfileSegmentKind.Arc)
            {
                double a0 = Math.Atan2(s.Y1 - s.Cy, s.X1 - s.Cx), a1 = Math.Atan2(s.Y2 - s.Cy, s.X2 - s.Cx);
                double sweep = a1 - a0;
                while (sweep <= 1e-12) sweep += 2 * Math.PI;
                bulge = Math.Tan(sweep / 4) * (forward ? 1 : -1);
            }
            v.Add(new Vertex(a.X, a.Y, bulge));
            last = b;
        }
        return v;
    }

    /// <summary>El primer tramo se recorre de 1 a 2 si su punto 2 toca el tramo siguiente.</summary>
    private static bool Forward(SketchLoop loop, Pt p1, Pt p2)
    {
        if (loop.Segments.Count < 2) return true;
        var n = loop.Segments[1].Segment;
        double d2 = Math.Min((p2 - new Pt(n.X1, n.Y1)).Length, (p2 - new Pt(n.X2, n.Y2)).Length);
        double d1 = Math.Min((p1 - new Pt(n.X1, n.Y1)).Length, (p1 - new Pt(n.X2, n.Y2)).Length);
        return d2 <= d1;
    }

    private static FeatureResult BuildEdgeFlange(BuildContext c)
    {
        bool hem = c.F.Kind == FeatureKinds.Hem;
        var refs = c.F.RefList("edges");
        if (refs.Count == 0) throw new FeatureException($"{(hem ? "El dobladillo" : "La brida")} necesita una arista de la chapa: elíjala en el 3D.");
        var body = c.RequireBody(hem ? "El dobladillo" : "La brida de arista");
        var sheet = c.Sheet ?? throw new FeatureException("No hay chapa antes en el árbol: empiece con una brida base.");
        foreach (var r in refs)
        {
            c.Edges(r, body);
            var edge = r.Faces?.FirstOrDefault(f => f.Role == "sheet-edge" && f.Entity is { } e && e.LastIndexOf(".e", StringComparison.Ordinal) > 0)
                ?? throw new FeatureException("Elija una arista del borde de la chapa (no de un agujero ni de un doblez).");
            var cap = r.Faces!.FirstOrDefault(f => f.Role is "sheet-top" or "sheet-bottom") ?? throw new FeatureException("Elija la arista sobre la cara de arriba o de abajo de la chapa.");
            string entity = edge.Entity!;
            int dot = entity.LastIndexOf(".e", StringComparison.Ordinal);
            string key = entity[..dot];
            if (!int.TryParse(entity[(dot + 2)..], NumberStyles.Integer, Inv, out int index)) throw new FeatureException("Elija una arista del borde de la chapa.");
            var region = sheet.Region(key);
            var piece = sheet.Pieces.First(p => p.Key == region.Piece);
            if (piece.Outline is null) throw new FeatureException("Las bridas van sobre chapa (brida base), no sobre las láminas de una caja.");
            Vertex va = region.Outline[index % region.Outline.Count], vb = region.Outline[(index + 1) % region.Outline.Count];
            if (Math.Abs(va.Bulge) > 1e-12) throw new FeatureException("La brida va sobre una arista recta.");
            double t = region.Thickness, rad, angle;
            if (hem)
            {
                double gapHem = c.Length("gap", c.Option("type", "closed") == "open" ? "T" : "0");
                rad = Math.Max(gapHem / 2, 0.05 * t);
                angle = 180;
            }
            else
            {
                rad = BendRadius(c, piece, t);
                angle = c.Angle("angle", "90");
                if (angle <= 0 || angle > 180) throw new FeatureException("El ángulo de la brida tiene que estar entre 0 y 180°.");
            }
            double k = KFactor(c, piece, rad, t);
            if (!hem) CheckRadius(c, rad, t);
            double half = angle * Math.PI / 360;
            double length = c.Positive("length", hem ? "6" : "20");
            double straight = hem ? length - rad - t : c.Option("lengthRef", "outer") switch
            {
                // Arista viva (virtual sharp): el retroceso es (R + T)·tan(θ/2) por fuera y R·tan(θ/2) por dentro, a cualquier ángulo.
                "outer" => length - (rad + t) * Math.Tan(half),
                "inner" => length - rad * Math.Tan(half),
                "tangent" => length,
                var o => throw new FeatureException($"«{o}» no es una referencia del largo (outer, inner, tangent)."),
            };
            if (straight <= 1e-6) throw new FeatureException("El largo no llega a salir del doblez: alárguelo.");
            bool up = (cap.Role == "sheet-top") != c.Flag("flip");
            (body, sheet) = Flange(c, body, sheet, region, piece, va.P, vb.P, c.Length("offset1", "0"), c.Length("offset2", "0"), straight, angle, rad, k, up);
            c.Notes.Add(string.Create(Es, $"{(hem ? "Dobladillo" : "Brida")} de {length:0.##} mm a {angle:0.#}°, R {rad:0.##}, K {k:0.###}: BA {angle * Math.PI / 180 * (rad + k * t):0.###} mm."));
        }
        c.SheetOut = sheet;
        return c.Done(body);
    }

    /// <summary>Una brida sobre el tramo A→B de la lámina (con retranqueos y alivios) y su doblez; devuelve el cuerpo y las láminas nuevas.</summary>
    private static (NamedShape, SheetState) Flange(BuildContext c, NamedShape body, SheetState sheet, SheetRegion region, SheetPiece piece, Pt a, Pt b,
        double o1, double o2, double straight, double angle, double rad, double k, bool up)
    {
        double t = region.Thickness, theta = angle * Math.PI / 180, ba = theta * (rad + k * t);
        var e = (b - a).Unit;
        double width = (b - a).Length - o1 - o2;
        if (width <= 1e-6 || o1 < 0 || o2 < 0) throw new FeatureException("Los retranqueos se comen la arista.");
        Pt a1 = a + e * o1, b1 = b - e * o2, m = new(e.Y, -e.X);
        var n3 = region.Frame.Normal;
        var m3 = region.Direction(m);
        var axisPoint = region.At(a1.X, a1.Y, up ? t + rad : -rad);
        var axis = up ? Vec.Cross(m3, n3) : Vec.Cross(n3, m3);
        string bendKey = sheet.NewKey("D"), flangeKey = sheet.NewKey("F");

        // El doblez: la sección del borde (T de alto) girada θ alrededor del eje.
        Point3d[] section = [region.At(a1.X, a1.Y), region.At(b1.X, b1.Y), region.At(b1.X, b1.Y, t), region.At(a1.X, a1.Y, t)];
        using var face = c.K.PolygonFace(section);
        var bendShape = c.K.Revolve(face, axisPoint, axis, theta);
        var bend = new NamedShape(bendShape, [.. Enumerable.Repeat(new TopoName(c.F.Id, "sheet-bend", bendKey), c.K.Count(bendShape, SubshapeKind.Face))]);

        // La brida: el rectángulo pegado al borde, extruido T y girado θ con el doblez (u de B' hacia A', v hacia fuera).
        var frame0 = new Frame3d(region.At(b1.X, b1.Y), Vec.Scale(region.Direction(e), -1), n3);
        var rect = SheetGeometry.Polygon(new Pt(0, 0), new Pt(width, 0), new Pt(width, straight), new Pt(0, straight));
        var rot = Vec.RotationMatrix(axisPoint, axis, theta);
        var named = PlateSolid(c, flangeKey, frame0, rect, [], t);
        var flange = named with { Shape = c.K.Transform(named.Shape, rot) };
        named.Shape.Dispose();
        Point3d Turn(Point3d p) => Vec.Add(axisPoint, Vec.Rotate(Vec.Sub(p, axisPoint), axis, theta));
        var frame = new Frame3d(Turn(frame0.Origin), Vec.Rotate(frame0.XDir, axis, theta), Vec.Rotate(n3, axis, theta));

        var result = c.Combine(BooleanOp.Fuse, c.Combine(BooleanOp.Fuse, body, bend), flange);

        // Alivios rectangulares donde la brida no llega al final de la arista.
        double rw = c.F.Param("reliefWidth") is { Length: > 0 } ? c.Positive("reliefWidth") : t, rd = c.F.Param("reliefDepth") is { Length: > 0 } ? c.Positive("reliefDepth") : rad + t;
        bool relief = c.Option("relief", "rect") == "rect";
        var reliefs = new List<(Pt, Pt)>();
        if (relief && o1 > 1e-9) reliefs.Add((a1 - e * rw, a1));
        if (relief && o2 > 1e-9) reliefs.Add((b1, b1 + e * rw));
        foreach (var (p, q) in reliefs)
        {
            var box = SheetGeometry.Polygon(p - m * rd, q - m * rd, q + m * 0.01, p + m * 0.01);
            using var profile = c.K.Profile(region.Frame with { Origin = region.At(0, 0, -0.01) }, [new ProfileLoop(Segments(box))], out int[] edges);
            var tool = c.Prism(profile, edges, ["relief.0", "relief.1", "relief.2", "relief.3"], Vec.Scale(n3, t + 0.02), "sheet-relief");
            result = c.Combine(BooleanOp.Cut, result, tool);
        }

        // El desarrollo: la brida sale del borde a BA de distancia; el contorno de la pieza gana el saliente (y los alivios).
        Pt af = region.ToFlat(a1), bf = region.ToFlat(b1), ef = region.FlatDirection(e), mf = region.FlatDirection(m);
        var newRegion = new SheetRegion(flangeKey, region.Piece, rect, frame, bf + mf * ba, ef * -1, t);
        var insert = new List<Pt>();
        if (relief && o1 > 1e-9) insert.AddRange([af - ef * rw, af - ef * rw - mf * rd, af - mf * rd]);
        insert.AddRange([af, af + mf * (ba + straight), bf + mf * (ba + straight), bf]);
        if (relief && o2 > 1e-9) insert.AddRange([bf - mf * rd, bf + ef * rw - mf * rd, bf + ef * rw]);
        var outline = Splice(piece.Outline!, af - (relief && o1 > 1e-9 ? ef * rw : default), bf + (relief && o2 > 1e-9 ? ef * rw : default), insert);
        var line = (af + mf * (ba / 2), bf + mf * (ba / 2));
        var bendRecord = new SheetBend(bendKey, region.Piece, line.Item1, line.Item2, up ? angle : -angle, rad, k, t, c.F.Id);
        return (result, sheet with
        {
            Regions = [.. sheet.Regions, newRegion],
            Bends = [.. sheet.Bends, bendRecord],
            Pieces = [.. sheet.Pieces.Select(p => p.Key == piece.Key ? p with { Outline = outline } : p)],
        });
    }

    /// <summary>Mete <paramref name="insert"/> en el tramo del contorno que contiene de <paramref name="from"/> a <paramref name="to"/>.</summary>
    private static List<Vertex> Splice(IReadOnlyList<Vertex> outline, Pt from, Pt to, List<Pt> insert)
    {
        for (int j = 0; j < outline.Count; j++)
        {
            Vertex p = outline[j], q = outline[(j + 1) % outline.Count];
            if (Math.Abs(p.Bulge) > 1e-12) continue;
            if (SheetGeometry.Distance(from, p.P, q.P) > 1e-6 || SheetGeometry.Distance(to, p.P, q.P) > 1e-6) continue;
            var dir = q.P - p.P;
            if (Pt.Dot(to - from, dir) <= 0) continue;
            var res = new List<Vertex>(outline.Take(j + 1));
            res.AddRange(insert.Select(x => new Vertex(x.X, x.Y)));
            res.AddRange(outline.Skip(j + 1));
            return [.. Clean(res)];
        }
        throw new FeatureException("La arista no está en el borde del desarrollo (¿ya tiene una brida o un alivio?).");
    }

    private static List<Vertex> Clean(List<Vertex> v)
    {
        var o = new List<Vertex>();
        foreach (var x in v) if (o.Count == 0 || (x.P - o[^1].P).Length > 1e-9) o.Add(x);
        if (o.Count > 1 && (o[0].P - o[^1].P).Length <= 1e-9) o.RemoveAt(o.Count - 1);
        // Intermedios alineados entre dos rectas: fuera.
        for (bool changed = true; changed && o.Count > 3;)
        {
            changed = false;
            for (int i = 0; i < o.Count; i++)
            {
                Vertex a = o[(i + o.Count - 1) % o.Count], b = o[i], cc = o[(i + 1) % o.Count];
                if (Math.Abs(a.Bulge) > 1e-12 || Math.Abs(b.Bulge) > 1e-12) continue;
                if (Math.Abs(Pt.Cross(b.P - a.P, cc.P - b.P)) < 1e-9 && Pt.Dot(b.P - a.P, cc.P - b.P) > 0)
                {
                    o.RemoveAt(i);
                    changed = true;
                    break;
                }
            }
        }
        return o;
    }

    private static FeatureResult BuildSketchBend(BuildContext c)
    {
        var sk = c.Prior(c.F.Param("sketch"), "El boceto del doblez");
        var plane = sk.Plane ?? throw new FeatureException("El doblez necesita un boceto.");
        var s = sk.Sketch ?? throw new FeatureException("El doblez necesita un boceto.");
        var line = s.Entities.FirstOrDefault(x => x.Kind == SketchEntityKind.Line && !x.Construction) ?? throw new FeatureException("El boceto del doblez necesita una línea.");
        var (x0, y0) = s.PointOf(line.A!);
        var (x1, y1) = s.PointOf(line.B!);
        var body = c.RequireBody("El doblez sobre línea");
        var sheet = c.Sheet ?? throw new FeatureException("No hay chapa antes en el árbol.");
        var mid = plane.At((x0 + x1) / 2, (y0 + y1) / 2);
        var region = RegionOn(c, plane, mid);
        var piece = sheet.Pieces.First(p => p.Key == region.Piece);
        if (piece.Outline is null) throw new FeatureException("El doblez va sobre chapa (brida base), no sobre las láminas de una caja.");
        Pt p0 = region.Local(plane.At(x0, y0)).P, p1 = region.Local(plane.At(x1, y1)).P;
        var d = (p1 - p0).Unit;
        var poly = Geometry2D.Flatten(new Polyline(Layer.Cut, region.Outline, true));
        var chords = SheetGeometry.Chords(poly, p0, d);
        if (chords.Count == 0) throw new FeatureException("La línea del doblez no cruza la chapa.");
        double areaLeft = Math.Abs(Area(SheetGeometry.Clip(poly, p0, d.Left * -1))), areaRight = Math.Abs(Area(SheetGeometry.Clip(poly, p0, d.Left)));
        bool moveSmaller = c.Option("fixed", "larger") == "larger";
        // m: hacia el lado que se mueve.
        var m = (areaLeft < areaRight) == moveSmaller ? d.Left : d.Left * -1;
        double t = region.Thickness, rad = BendRadius(c, piece, t), k = KFactor(c, piece, rad, t), angle = c.Angle("angle", "90");
        if (angle <= 0 || angle > 180) throw new FeatureException("El ángulo del doblez tiene que estar entre 0 y 180°.");
        CheckRadius(c, rad, t);
        double theta = angle * Math.PI / 180, ba = theta * (rad + k * t);
        bool up = !c.Flag("flip");
        var n3 = region.Frame.Normal;
        var m3 = region.Direction(m);
        var start = p0 - m * (ba / 2);
        var origin3 = region.At(p0.X, p0.Y);
        foreach (var other in sheet.Regions.Where(r => r.Key != region.Key))
        {
            var ds = other.Outline.SelectMany(v => new[] { other.At(v.X, v.Y), other.At(v.X, v.Y, other.Thickness) }).Select(p => Vec.Dot(Vec.Sub(p, origin3), m3)).ToList();
            if (ds.Min() < -ba / 2 - 1e-6 && ds.Max() > ba / 2 + 1e-6)
                throw new FeatureException("El plano del doblez cruza otra brida: doble antes de añadirla o mueva la línea.");
        }
        string bendKey = sheet.NewKey("D"), movingKey = sheet.NewKey("S");
        var axisPoint = region.At(start.X, start.Y, up ? t + rad : -rad);
        var axis = up ? Vec.Cross(m3, n3) : Vec.Cross(n3, m3);

        NamedShape Half(Pt at, Point3d normal)
        {
            using var half = c.K.HalfSpace(region.At(at.X, at.Y, t / 2), normal);
            var named = new NamedShape(half, [.. Enumerable.Repeat(new TopoName(c.F.Id, "sheet-bend", bendKey), c.K.Count(half, SubshapeKind.Face))]);
            var (shape, history) = c.K.CombineTracked(BooleanOp.Common, body.Shape, half);
            using (history)
            {
                if (c.K.Count(shape, SubshapeKind.Solid) == 0) throw new FeatureException("El doblez deja un lado sin chapa: mueva la línea.");
                return new NamedShape(shape, c.Finish(c.Trace(history, shape, body, named)));
            }
        }
        var staying = Half(start, m3);
        var moving = Half(p0 + m * (ba / 2), Vec.Scale(m3, -1));
        // M(p) = Rot(p − BA·m): el lado que se mueve retrocede la zona de doblez y gira alrededor del eje.
        var rot = Vec.RotationMatrix(axisPoint, axis, theta);
        Point3d Apply(Point3d p) => new(rot[0] * p.X + rot[1] * p.Y + rot[2] * p.Z + rot[3], rot[4] * p.X + rot[5] * p.Y + rot[6] * p.Z + rot[7], rot[8] * p.X + rot[9] * p.Y + rot[10] * p.Z + rot[11]);
        Point3d Move(Point3d p) => Apply(Vec.Sub(p, Vec.Scale(m3, ba)));
        Point3d Turn(Point3d v) => Vec.Rotate(v, axis, theta);
        var o = Move(default);
        double[] matrix = [rot[0], rot[1], rot[2], o.X, rot[4], rot[5], rot[6], o.Y, rot[8], rot[9], rot[10], o.Z];
        var moved = moving with { Shape = c.K.Transform(moving.Shape, matrix) };
        moving.Shape.Dispose();

        var result = staying;
        var bends = new List<SheetBend>();
        foreach (var (t0, t1) in chords)
        {
            Pt q0 = start + d * t0, q1 = start + d * t1;
            Point3d[] section = [region.At(q0.X, q0.Y), region.At(q1.X, q1.Y), region.At(q1.X, q1.Y, t), region.At(q0.X, q0.Y, t)];
            using var face = c.K.PolygonFace(section);
            var shape = c.K.Revolve(face, axisPoint, axis, theta);
            result = c.Combine(BooleanOp.Fuse, result, new NamedShape(shape, [.. Enumerable.Repeat(new TopoName(c.F.Id, "sheet-bend", bendKey), c.K.Count(shape, SubshapeKind.Face))]));
            bends.Add(new SheetBend(bends.Count == 0 ? bendKey : bendKey + "." + bends.Count.ToString(Inv), region.Piece, region.ToFlat(p0 + d * t0), region.ToFlat(p0 + d * t1), up ? angle : -angle, rad, k, t, c.F.Id));
        }
        result = c.Combine(BooleanOp.Fuse, result, moved);

        // Las láminas: la partida queda en dos (la de atrás y la que gira) y lo que cuelga del lado que gira se mueve con ella.
        var stayOutline = SheetGeometry.CounterClockwise(SheetGeometry.Polygon([.. SheetGeometry.Clip(poly, start, m)]));
        var moveOutline = SheetGeometry.CounterClockwise(SheetGeometry.Polygon([.. SheetGeometry.Clip(poly, p0 + m * (ba / 2), m * -1)]));
        Frame3d Moved(Frame3d f) => new(Move(f.Origin), Turn(f.XDir), Turn(f.Normal));
        var regions = new List<SheetRegion>();
        foreach (var r in sheet.Regions)
        {
            if (r.Key == region.Key)
            {
                regions.Add(r with { Outline = stayOutline });
                regions.Add(r with { Key = movingKey, Outline = moveOutline, Frame = Moved(r.Frame) });
                continue;
            }
            var centroid = r.At(r.Outline.Average(v => v.X), r.Outline.Average(v => v.Y), r.Thickness / 2);
            regions.Add(Vec.Dot(Vec.Sub(centroid, origin3), m3) > 0 ? r with { Frame = Moved(r.Frame) } : r);
        }
        var next = sheet with { Regions = regions, Bends = [.. sheet.Bends, .. bends] };
        result = Reindex(c, result, region.Key, next.Region(region.Key), next.Region(movingKey));
        c.Notes.Add(string.Create(Es, $"Doblez de {angle:0.#}° {(up ? "hacia arriba" : "hacia abajo")}, R {rad:0.##}, K {k:0.###}: BA {ba:0.###} mm."));
        c.SheetOut = next;
        return c.Done(result);
    }

    private static double Area(List<Pt> loop)
    {
        double s = 0;
        for (int i = 0; i < loop.Count; i++) s += Pt.Cross(loop[i], loop[(i + 1) % loop.Count]) / 2;
        return s;
    }

    /// <summary>Las caras de la lámina partida vuelven a nombrarse por la lámina en que quedaron y por su tramo de contorno nuevo.</summary>
    private static NamedShape Reindex(BuildContext c, NamedShape shape, string oldKey, SheetRegion stay, SheetRegion move)
    {
        var names = shape.Names.ToArray();
        for (int i = 0; i < names.Length; i++)
        {
            var n = names[i];
            bool cap = n.Role is "sheet-top" or "sheet-bottom" && n.Entity == oldKey;
            bool side = n.Role == "sheet-edge" && n.Entity is { } e && e.StartsWith(oldKey + ".e", StringComparison.Ordinal);
            if (!cap && !side) continue;
            var centroid = c.K.Face(shape.Shape, i + 1).Centroid;
            var best = new[] { stay, move }.Select(r => (Region: r, Fit: Fit(r, centroid))).MinBy(x => x.Fit.Distance);
            names[i] = cap ? n with { Entity = best.Region.Key } : n with { Entity = $"{best.Region.Key}.e{best.Fit.Edge.ToString(Inv)}" };
        }
        return shape with { Names = names };
    }

    /// <summary>Qué tan lejos queda un punto de la lámina (fuera de su espesor o de su contorno) y el tramo de contorno más cercano.</summary>
    private static (double Distance, int Edge) Fit(SheetRegion r, Point3d p)
    {
        var (q, w) = r.Local(p);
        double off = w < 0 ? -w : w > r.Thickness ? w - r.Thickness : 0;
        int best = 0;
        double near = double.MaxValue;
        for (int i = 0; i < r.Outline.Count; i++)
        {
            double dd = SheetGeometry.Distance(q, r.Outline[i].P, r.Outline[(i + 1) % r.Outline.Count].P);
            if (dd < near) (near, best) = (dd, i);
        }
        bool inside = Geometry2D.Contains(Geometry2D.Flatten(new Polyline(Layer.Cut, r.Outline, true)), q);
        return (off + (inside ? 0 : near), best);
    }

    // --- Desplegar ---

    private static FeatureResult BuildFlatten(BuildContext c)
    {
        var body = c.RequireBody("Desplegar");
        var sheet = c.Sheet ?? throw new FeatureException("No hay lámina ni chapa antes en el árbol que desplegar.");
        var flats = SheetFlats.Build(c.K, body.Shape, sheet);
        var shapes = new List<NamedShape>();
        double x = 0;
        foreach (var f in flats)
        {
            var (min, max) = f.Drawing.Bounds();
            var loops = f.Drawing.Polylines.Where(p => p.Layer == Layer.Cut && p.Closed).Select(p => p.Vertices)
                .Concat(f.Drawing.Circles.Where(cc => cc.Layer == Layer.Cut).Select(cc => Geometry2D.CircleAsPolyline(cc).Vertices))
                .Select(v => (IReadOnlyList<Vertex>)[.. v.Select(p => new Vertex(p.X - min.X + x, p.Y - min.Y, p.Bulge))])
                .OrderByDescending(v => Math.Abs(Geometry2D.Area(v))).ToList();
            if (loops.Count == 0) continue;
            var profileLoops = loops.Select((l, i) => new ProfileLoop(Segments(SheetGeometry.CounterClockwise(l)), i == 0 ? -1 : 0)).ToList();
            var entities = profileLoops.SelectMany((l, i) => l.Segments.Select((_, j) => $"{f.Name}.{i.ToString(Inv)}.{j.ToString(Inv)}")).ToList();
            using var profile = c.K.Profile(Frame3d.XY, profileLoops, out int[] edges);
            shapes.Add(c.Prism(profile, edges, entities, new Point3d(0, 0, f.Thickness), "flat"));
            x += max.X - min.X + 10;
        }
        if (shapes.Count == 0) throw new FeatureException("No hay nada que desplegar.");
        var done = c.Done(Compound(c, shapes));
        return new FeatureResult
        {
            FeatureId = done.FeatureId, Hash = done.Hash, Status = done.Status, Message = done.Message, Body = done.Body, Notes = done.Notes, Flats = flats,
        };
    }
}
