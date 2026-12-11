// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Cad.Kernel;

namespace Unicomp.Core.Cad;

/// <summary>Las operaciones base y de referencia (diseno-cad.md §4.1, ronda C2.3): boceto, plano, eje, punto, extrusión y revolución.</summary>
public sealed partial class PartRegenerator
{
    private static readonly Point3d Up = new(0, 0, 1);

    private static FeatureResult BuildSketch(BuildContext c)
    {
        var frame = c.F.Ref("plane") is { } r ? c.Plane(r) : Frame3d.XY;
        if (c.Flag("flip")) frame = frame with { Normal = Vec.Scale(frame.Normal, -1), XDir = Vec.Scale(frame.XDir, -1) };
        var sketch = c.F.Sketch?.Clone() ?? throw new FeatureException("La operación de boceto no trae boceto.");
        var solved = SketchSolver.Solve(sketch, c.Values.Lookup);
        if (solved.Errors.Count > 0) throw new FeatureException($"{sketch.Name}: {solved.Errors.Values.First()}");
        if (solved.Problems.Count > 0) throw new FeatureException($"{sketch.Name} está en conflicto: {solved.Summary}.");
        if (!solved.Converged) throw new FeatureException($"{sketch.Name} no se pudo resolver: revise las cotas.");
        return With(c.Done(c.Body), plane: frame, sketch: sketch);
    }

    private static FeatureResult BuildPlane(BuildContext c)
    {
        string mode = c.Option("mode", "offset");
        Frame3d frame;
        switch (mode)
        {
            case "offset":
            {
                var basePlane = c.Plane(c.F.Ref("plane") ?? throw new FeatureException("El plano desfasado necesita un plano o cara."));
                double d = c.Length("distance", "10");
                frame = basePlane with { Origin = Vec.Add(basePlane.Origin, Vec.Scale(basePlane.Normal, d)) };
                break;
            }
            case "threePoints":
            {
                var pts = c.F.RefList("points").Select(c.Point).ToList();
                if (pts.Count != 3) throw new FeatureException("El plano por tres puntos necesita tres puntos.");
                var n = Vec.Cross(Vec.Sub(pts[1], pts[0]), Vec.Sub(pts[2], pts[0]));
                if (Vec.Length(n) < 1e-9) throw new FeatureException("Los tres puntos están en línea.");
                frame = new Frame3d(pts[0], Vec.Normalize(Vec.Sub(pts[1], pts[0])), Vec.Normalize(n));
                break;
            }
            case "angle":
            {
                var basePlane = c.Plane(c.F.Ref("plane") ?? throw new FeatureException("El plano en ángulo necesita un plano."));
                var (p, axis) = c.Axis(c.F.Ref("axis") ?? throw new FeatureException("El plano en ángulo necesita un eje o arista."));
                if (Math.Abs(Vec.Dot(axis, basePlane.Normal)) > 1e-6) throw new FeatureException("El eje tiene que estar en el plano (o serle paralelo).");
                double a = c.Angle("angle", "45") * Math.PI / 180;
                var n = Vec.Rotate(basePlane.Normal, axis, a);
                frame = new Frame3d(p, axis, Vec.Normalize(n));
                break;
            }
            case "midplane":
            {
                var faces = c.F.RefList("planes").Select(c.Plane).ToList();
                if (faces.Count != 2) throw new FeatureException("El plano medio necesita dos planos o caras.");
                if (Math.Abs(Math.Abs(Vec.Dot(faces[0].Normal, faces[1].Normal)) - 1) > 1e-6) throw new FeatureException("El plano medio necesita dos caras paralelas.");
                var mid = Vec.Sub(faces[0].Origin, Vec.Scale(faces[0].Normal, Vec.Dot(Vec.Sub(faces[0].Origin, faces[1].Origin), faces[0].Normal) / 2));
                frame = Frame3d.Stable(mid, faces[0].Normal);
                break;
            }
            case "tangent":
            {
                var on = c.RequireBody("El plano tangente");
                var cyl = c.K.Face(on.Shape, c.Faces(c.F.Ref("face") ?? throw new FeatureException("El plano tangente necesita una cara cilíndrica."), on)[0]);
                if (cyl.Type != SurfaceType.Cylinder) throw new FeatureException("El plano tangente necesita una cara cilíndrica.");
                var parallel = c.Plane(c.F.Ref("plane") ?? throw new FeatureException("El plano tangente necesita el plano al que es paralelo."));
                if (Math.Abs(Vec.Dot(parallel.Normal, cyl.AxisDirection)) > 1e-6) throw new FeatureException("El plano de referencia tiene que ser paralelo al eje del cilindro.");
                var n = c.Flag("flip") ? Vec.Scale(parallel.Normal, -1) : parallel.Normal;
                frame = Frame3d.Stable(Vec.Add(cyl.AxisPoint, Vec.Scale(n, cyl.Radius)), n);
                break;
            }
            default: throw new FeatureException($"«{mode}» no es un modo de plano.");
        }
        if (c.Flag("flip") && mode != "tangent") frame = frame with { Normal = Vec.Scale(frame.Normal, -1), XDir = Vec.Scale(frame.XDir, -1) };
        return With(c.Done(c.Body), plane: frame);
    }

    private static FeatureResult BuildAxis(BuildContext c)
    {
        string mode = c.Option("mode", "edge");
        (Point3d, Point3d) axis = mode switch
        {
            "twoPoints" => TwoPoints(c),
            "twoPlanes" => TwoPlanes(c),
            "edge" or "face" => c.Axis(c.F.Ref("ref") ?? throw new FeatureException("El eje necesita una arista o una cara cilíndrica.")),
            _ => throw new FeatureException($"«{mode}» no es un modo de eje."),
        };
        return With(c.Done(c.Body), axis: axis);

        static (Point3d, Point3d) TwoPoints(BuildContext c)
        {
            var p = c.F.RefList("points").Select(c.Point).ToList();
            if (p.Count != 2 || Vec.Distance(p[0], p[1]) < 1e-9) throw new FeatureException("El eje por dos puntos necesita dos puntos distintos.");
            return (p[0], Vec.Normalize(Vec.Sub(p[1], p[0])));
        }

        static (Point3d, Point3d) TwoPlanes(BuildContext c)
        {
            var planes = c.F.RefList("planes").Select(c.Plane).ToList();
            if (planes.Count != 2) throw new FeatureException("El eje entre dos planos necesita dos planos.");
            var d = Vec.Cross(planes[0].Normal, planes[1].Normal);
            if (Vec.Length(d) < 1e-9) throw new FeatureException("Los dos planos son paralelos.");
            // Punto de la recta común: resuelve n1·x = d1, n2·x = d2 en el plano normal a la recta.
            var n1 = planes[0].Normal;
            var n2 = planes[1].Normal;
            double d1 = Vec.Dot(n1, planes[0].Origin), d2 = Vec.Dot(n2, planes[1].Origin), n12 = Vec.Dot(n1, n2), det = 1 - n12 * n12;
            var point = Vec.Add(Vec.Scale(n1, (d1 - d2 * n12) / det), Vec.Scale(n2, (d2 - d1 * n12) / det));
            return (point, Vec.Normalize(d));
        }
    }

    private static FeatureResult BuildPoint(BuildContext c)
    {
        string mode = c.Option("mode", "coordinates");
        Point3d p = mode switch
        {
            "coordinates" => new Point3d(c.Length("x", "0"), c.Length("y", "0"), c.Length("z", "0")),
            "ref" => c.Point(c.F.Ref("ref") ?? throw new FeatureException("El punto necesita un vértice, una arista o una cara.")),
            "center" => CenterOf(c),
            _ => throw new FeatureException($"«{mode}» no es un modo de punto."),
        };
        return With(c.Done(c.Body), point: p);

        static Point3d CenterOf(BuildContext c)
        {
            var on = c.RequireBody("El centro de una arista");
            var e = c.K.Edge(on.Shape, c.Edges(c.F.Ref("ref") ?? throw new FeatureException("El centro necesita una arista circular."), on)[0]);
            return e.Type == CurveType.Circle ? e.Center : throw new FeatureException("La arista no es circular.");
        }
    }

    private static FeatureResult With(FeatureResult r, Frame3d? plane = null, (Point3d, Point3d)? axis = null, Point3d? point = null, Sketch? sketch = null) => new()
    {
        FeatureId = r.FeatureId, Hash = r.Hash, Status = r.Status, Message = r.Message, Body = r.Body, Notes = r.Notes,
        Plane = plane ?? r.Plane, Axis = axis ?? r.Axis, Point = point ?? r.Point, Sketch = sketch ?? r.Sketch, Tool = r.Tool, ToolOp = r.ToolOp,
    };

    /// <summary>El boceto que usa la operación, con su plano, y las regiones elegidas (todas si no dice cuáles).</summary>
    private static (FeatureResult Sketch, Frame3d Frame, SketchProfiles Profiles, List<SketchRegion> Regions) SketchOf(BuildContext c, ISet<string>? exclude = null)
    {
        var sk = c.Prior(c.F.Param("sketch"), "El boceto");
        var frame = sk.Plane ?? throw new FeatureException($"{c.Part.Find(sk.FeatureId)?.Name} no es un boceto.");
        var profiles = SketchProfiles.Build(sk.Sketch ?? throw new FeatureException("La operación no apunta a un boceto."), exclude);
        var regions = profiles.Regions;
        if (c.F.Param("regions") is { Length: > 0 } chosen)
        {
            var idx = chosen.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(t => int.TryParse(t, out int i) ? i : -1).ToList();
            if (idx.Any(i => i < 0 || i >= regions.Count)) throw new FeatureException($"El boceto tiene {regions.Count} contornos y la operación elige otros.");
            regions = [.. idx.Select(i => regions[i])];
        }
        return (sk, frame, profiles, regions);
    }

    private static BooleanOp OpOf(BuildContext c, string fallback) => c.Option("op", fallback) switch
    {
        "add" or "newBody" => BooleanOp.Fuse,
        "cut" => BooleanOp.Cut,
        "intersect" => BooleanOp.Common,
        var other => throw new FeatureException($"«{other}» no es una operación de sólido (add, cut, intersect, newBody)."),
    };

    /// <summary>Aplica la herramienta al cuerpo; «newBody» la deja como cuerpo aparte (piezas de varios cuerpos).</summary>
    private static NamedShape Apply(BuildContext c, BooleanOp op, NamedShape tool)
    {
        if (c.Option("op", "add") == "newBody" && c.Body is { } on)
            return new NamedShape(c.K.Compound([on.Shape, tool.Shape]), [.. on.Names, .. tool.Names]);
        return c.Combine(op, c.Body, tool);
    }

    // --- Extruir ---

    private static FeatureResult BuildExtrude(BuildContext c)
    {
        var (_, frame, profiles, regions) = SketchOf(c);
        bool thin = c.F.Param("thin") is { Length: > 0 };
        if (regions.Count == 0 && !(thin && profiles.Chains.Count > 0))
            throw new FeatureException(profiles.Chains.Count > 0 ? "El boceto tiene un contorno abierto: ciérrelo o use lámina fina." : "El boceto no tiene contornos cerrados.");
        var dir = c.Flag("reverse") ? Vec.Scale(frame.Normal, -1) : frame.Normal;
        var op = OpOf(c, "add");

        Solid profile;
        int[] edges;
        List<string> entities;
        if (regions.Count > 0 && thin)
        {
            // Lámina fina de un perfil cerrado: una pared por lazo, con esquinas vivas (como SolidWorks).
            var rings = regions.SelectMany(rg => rg.Holes.Prepend(rg.Outer)).Select(l => ThinStrip.Ring(l, c.Positive("thin"), c.Option("thinSide", "inside"))).ToList();
            var loops = new List<ProfileLoop>();
            entities = [];
            foreach (var (outer, inner) in rings)
            {
                loops.Add(new ProfileLoop([.. outer.Select(x => x.Segment)]));
                loops.Add(new ProfileLoop([.. inner.Select(x => x.Segment)], loops.Count - 1));
                entities.AddRange(outer.Select(x => x.Entity).Concat(inner.Select(x => x.Entity)));
            }
            profile = c.K.Profile(frame, loops, out edges);
        }
        else if (regions.Count > 0)
        {
            var (loops, ents) = SketchProfiles.ToKernel(regions);
            profile = c.K.Profile(frame, loops, out edges);
            entities = ents;
        }
        else
        {
            var strips = profiles.Chains.Select(ch => ThinStrip.Build(ch, c.Positive("thin"), c.Option("thinSide", "mid"))).ToList();
            profile = c.K.Profile(frame, [.. strips.Select(s => new ProfileLoop([.. s.Select(x => x.Segment)]))], out edges);
            entities = [.. strips.SelectMany(s => s.Select(x => x.Entity))];
        }

        using (profile)
        {
            var sample = SamplePoints(frame, regions.Count > 0 ? regions : null, profiles);
            var (d1, trim1) = EndOf(c, c.Option("end", "blind"), "distance", dir, frame, sample);
            var (d2, trim2) = c.Option("end", "blind") == "midplane" ? (d1 / 2, (int?)null) : EndOf(c, c.Option("end2", "none"), "distance2", Vec.Scale(dir, -1), frame, sample);
            if (c.Option("end", "blind") == "midplane") d1 /= 2;
            if (d1 + d2 <= 1e-9) throw new FeatureException("La extrusión tiene largo nulo.");
            Solid start = d2 > 0 ? c.K.Transform(profile, Vec.TranslationMatrix(Vec.Scale(dir, -d2))) : c.K.Copy(profile);
            NamedShape tool;
            using (start) tool = c.Prism(start, edges, entities, Vec.Scale(dir, d1 + d2));

            if (trim1 is { } face1) tool = TrimTo(c, tool, face1, frame, "cap-end");
            if (trim2 is { } face2) tool = TrimTo(c, tool, face2, frame, "cap-start");
            if (c.F.Param("draft") is { Length: > 0 } && Math.Abs(c.Angle("draft")) > 1e-9) tool = DraftSides(c, tool, dir, frame);
            return c.Done(Apply(c, op, tool), tool, op);
        }
    }

    /// <summary>Puntos del perfil (dentro de cada región, un poco hacia su centro) para los rayos de «hasta el siguiente».</summary>
    private static List<Point3d> SamplePoints(Frame3d frame, List<SketchRegion>? regions, SketchProfiles profiles)
    {
        var points = new List<Point3d>();
        foreach (var region in regions ?? [])
        {
            var poly = region.Outer.Polygon;
            double cx = poly.Average(p => p.X), cy = poly.Average(p => p.Y);
            int step = Math.Max(1, poly.Count / 12);
            for (int i = 0; i < poly.Count; i += step) points.Add(frame.At(cx + 0.95 * (poly[i].X - cx), cy + 0.95 * (poly[i].Y - cy)));
            if (SketchProfiles.Inside(poly, (cx, cy)) && region.Holes.All(h => !SketchProfiles.Inside(h.Polygon, (cx, cy)))) points.Add(frame.At(cx, cy));
        }
        foreach (var chain in profiles.Chains)
            foreach (var s in chain.Segments) points.Add(frame.At((s.Segment.X1 + s.Segment.X2) / 2, (s.Segment.Y1 + s.Segment.Y2) / 2));
        return points;
    }

    /// <summary>
    /// La condición de fin en una dirección: el largo y, si va hasta una cara, la cara que la recorta. «throughAll» y «upToFace»
    /// usan un largo que atraviesa la pieza; «upToNext» mira con rayos la primera cara que corta todo el perfil.
    /// </summary>
    private static (double Length, int? Trim) EndOf(BuildContext c, string end, string param, Point3d dir, Frame3d frame, List<Point3d> sample)
    {
        double offset = c.F.Param(param + "Offset") is { Length: > 0 } ? c.Length(param + "Offset") : 0;
        switch (end)
        {
            case "none": return (0, null);
            case "blind": return (c.Positive(param, "10"), null);
            case "midplane": return (c.Positive(param, "10"), null);
            case "throughAll": return (Through(c, frame, dir), null);
            case "upToVertex":
            {
                var p = c.Point(c.F.Ref(param == "distance" ? "upTo" : "upTo2") ?? throw new FeatureException("«Hasta vértice» necesita un vértice."));
                double d = Vec.Dot(Vec.Sub(p, frame.Origin), dir) + offset;
                return d > 1e-9 ? (d, null) : throw new FeatureException("El vértice queda detrás del boceto.");
            }
            case "upToFace":
                return (Through(c, frame, dir), c.Faces(c.F.Ref(param == "distance" ? "upTo" : "upTo2") ?? throw new FeatureException("«Hasta cara» necesita una cara."), c.RequireBody("«Hasta cara»"))[0]);
            case "upToNext":
            {
                var on = c.RequireBody("«Hasta el siguiente»");
                HashSet<int>? common = null;
                // De cada cara, lo más cerca y lo más lejos que la toca un rayo (su primer corte: una cara curva puede cortarlo dos veces).
                var near = new Dictionary<int, double>();
                var far = new Dictionary<int, double>();
                foreach (var p in sample)
                {
                    var hits = c.K.Ray(on.Shape, Vec.Add(p, Vec.Scale(dir, 1e-4)), dir).Where(h => h.T > 1e-6).ToList();
                    var faces = new HashSet<int>(hits.Select(h => h.Face));
                    common = common is null ? faces : [.. common.Intersect(faces)];
                    foreach (var g in hits.GroupBy(h => h.Face))
                    {
                        double t = g.Min(h => h.T);
                        near[g.Key] = Math.Min(near.GetValueOrDefault(g.Key, double.MaxValue), t);
                        far[g.Key] = Math.Max(far.GetValueOrDefault(g.Key), t);
                    }
                }
                if (common is not { Count: > 0 }) throw new FeatureException("«Hasta el siguiente»: ninguna cara corta todo el perfil.");
                int next = common.MinBy(f => far[f]);
                // Un plano de frente: basta el largo. Inclinada o curva: se atraviesa y se recorta por ella, como «hasta cara»
                // (con el largo solo, la tapa plana asomaría por el otro lado de una pared fina).
                // shortcut: con desfase y cara inclinada o curva sigue el largo hasta lo más lejano (no hay superficie desfasada); va cuando haga falta.
                if (far[next] - near[next] <= 1e-6 || offset != 0) return (far[next] + 1e-4 + offset, null);
                return (Through(c, frame, dir), next);
            }
            default: throw new FeatureException($"«{end}» no es una condición de fin.");
        }
    }

    /// <summary>Un largo que atraviesa toda la pieza desde el plano del boceto.</summary>
    private static double Through(BuildContext c, Frame3d frame, Point3d dir)
    {
        var on = c.RequireBody("«Por todo»");
        var b = c.K.Bounds(on.Shape);
        double reach = 0;
        foreach (var x in new[] { b.Min.X, b.Max.X })
            foreach (var y in new[] { b.Min.Y, b.Max.Y })
                foreach (var z in new[] { b.Min.Z, b.Max.Z })
                    reach = Math.Max(reach, Vec.Dot(Vec.Sub(new Point3d(x, y, z), frame.Origin), dir));
        if (reach <= 1e-9) throw new FeatureException("La pieza no está en esa dirección: la extrusión no la cruzaría.");
        return reach + 1;
    }

    /// <summary>Recorta la herramienta por la superficie (extendida) de la cara de destino; la cara del corte toma el papel de tapa.</summary>
    private static NamedShape TrimTo(BuildContext c, NamedShape tool, int face, Frame3d frame, string role)
    {
        var on = c.RequireBody("«Hasta cara»");
        double extent = Vec.Length(c.K.Bounds(on.Shape).Size) + Vec.Length(c.K.Bounds(tool.Shape).Size) + 10;
        using var half = c.K.HalfSpace(on.Shape, face, frame.Origin, extent);
        var halfNamed = new NamedShape(half, [.. Enumerable.Repeat(new TopoName(c.F.Id, role), c.K.Count(half, SubshapeKind.Face))]);
        var (shape, history) = c.K.CombineTracked(BooleanOp.Common, tool.Shape, half);
        using (history)
        {
            if (c.K.Count(shape, SubshapeKind.Solid) == 0) throw new FeatureException("La cara de destino no corta la extrusión.");
            return new NamedShape(shape, c.Finish(c.Trace(history, shape, tool, halfNamed)));
        }
    }

    private static NamedShape DraftSides(BuildContext c, NamedShape tool, Point3d dir, Frame3d frame)
    {
        int[] sides = [.. Enumerable.Range(1, tool.Names.Length).Where(i => tool.Names[i - 1].Role == "side" && c.K.Face(tool.Shape, i).Type is SurfaceType.Plane or SurfaceType.Cylinder)];
        if (sides.Length == 0) return tool;
        double angle = c.Angle("draft") * Math.PI / 180 * (c.Flag("draftOutward") ? -1 : 1);
        var (shape, history) = c.K.Draft(tool.Shape, sides, dir, angle, frame.Origin, dir);
        using (history) return new NamedShape(shape, c.Finish(c.Trace(history, shape, tool)));
    }

    // --- Revolución ---

    private static FeatureResult BuildRevolve(BuildContext c)
    {
        var axisRef = c.F.Ref("axis") ?? throw new FeatureException("La revolución necesita un eje.");
        string sketchId = c.F.Param("sketch") ?? "";
        var exclude = axisRef.Role == "sketch" && axisRef.Feature == sketchId && axisRef.Entity is { } e ? new HashSet<string>(StringComparer.Ordinal) { e } : null;
        var (sk, frame, _, regions) = SketchOf(c, exclude);
        if (regions.Count == 0) throw new FeatureException("El boceto no tiene contornos cerrados para revolucionar.");
        var (point, axis) = c.Axis(axisRef, sk.Sketch, frame);
        if (c.Flag("reverse")) axis = Vec.Scale(axis, -1);
        double a1 = c.Angle("angle", "360"), a2 = c.F.Param("angle2") is { Length: > 0 } ? c.Angle("angle2") : 0;
        if (c.Flag("symmetric")) (a1, a2) = (a1 / 2, a1 / 2);
        double total = a1 + a2;
        if (total <= 1e-9 || total > 360 + 1e-9) throw new FeatureException("El ángulo total de la revolución tiene que estar entre 0 y 360°.");
        var (loops, entities) = SketchProfiles.ToKernel(regions);
        using var profile = c.K.Profile(frame, loops, out int[] edges);
        using Solid start = a2 > 0 ? c.K.Transform(profile, Vec.RotationMatrix(point, axis, -a2 * Math.PI / 180)) : c.K.Copy(profile);
        var tool = c.Revolve(start, edges, entities, point, axis, Math.Min(total, 360) * Math.PI / 180);
        var op = OpOf(c, "add");
        return c.Done(Apply(c, op, tool), tool, op);
    }
}
