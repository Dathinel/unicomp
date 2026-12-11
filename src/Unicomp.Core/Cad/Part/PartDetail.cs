// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Cad.Kernel;

namespace Unicomp.Core.Cad;

/// <summary>Operaciones de detalle (C2.5): redondeo, chaflán, vaciado, salida y agujero con asistente.</summary>
public sealed partial class PartRegenerator
{
    /// <summary>Las aristas elegidas: por arista, por cara (todas las suyas) y, si se pide, la cadena tangente de cada una.</summary>
    private static int[] EdgeSelection(BuildContext c, NamedShape on)
    {
        var edges = new SortedSet<int>();
        foreach (var r in c.F.RefList("edges")) edges.UnionWith(c.Edges(r, on));
        foreach (var r in c.F.RefList("faces"))
            foreach (int f in c.Faces(r, on)) edges.UnionWith(c.K.Adjacent(on.Shape, SubshapeKind.Face, f, SubshapeKind.Edge));
        if (edges.Count == 0) throw new FeatureException("Elija aristas o caras.");
        if (c.Option("tangentChain", "true") == "true") TangentChain(c.K, on.Shape, edges);
        return [.. edges];
    }

    /// <summary>Añade las aristas que siguen tangentes a las elegidas (selección por cadena tangente, como en SolidWorks).</summary>
    private static void TangentChain(ISolidKernel k, Solid shape, SortedSet<int> edges)
    {
        var queue = new Queue<int>(edges);
        while (queue.Count > 0)
        {
            int e = queue.Dequeue();
            var info = k.Edge(shape, e);
            foreach (int v in k.Adjacent(shape, SubshapeKind.Edge, e, SubshapeKind.Vertex))
            {
                var p = k.SubshapeBounds(shape, SubshapeKind.Vertex, v).Min;
                var t = Tangent(info, p);
                foreach (int n in k.Adjacent(shape, SubshapeKind.Vertex, v, SubshapeKind.Edge))
                {
                    if (edges.Contains(n)) continue;
                    var other = k.Edge(shape, n);
                    if (other.Degenerated || t is not { } a || Tangent(other, p) is not { } b || Math.Abs(Vec.Dot(a, b)) < 0.9999) continue;
                    edges.Add(n);
                    queue.Enqueue(n);
                }
            }
        }
    }

    private static Point3d? Tangent(EdgeInfo e, Point3d at) => e.Type switch
    {
        CurveType.Line => Vec.Normalize(Vec.Sub(e.End, e.Start)),
        CurveType.Circle => Vec.Normalize(Vec.Cross(e.Direction, Vec.Sub(at, e.Center))),
        _ => null,
    };

    private static FeatureResult BuildFillet(BuildContext c)
    {
        var on = c.RequireBody("El redondeo");
        int[] edges = EdgeSelection(c, on);
        double r1 = c.Positive("radius", "1");
        double r2 = c.F.Param("radius2") is { Length: > 0 } ? c.Positive("radius2") : r1;
        try
        {
            var (shape, history) = c.K.FilletTracked(on.Shape, edges, r1, r2);
            using (history) return c.Done(new NamedShape(shape, c.Finish(Generated(c, history, on, shape, edges, "fillet"))));
        }
        catch (KernelException)
        {
            // Como SolidWorks: decir hasta dónde cabe.
            double lo = 0, hi = r1;
            for (int i = 0; i < 10; i++)
            {
                double mid = (lo + hi) / 2;
                try
                {
                    var (s, h) = c.K.FilletTracked(on.Shape, edges, mid, r2 == r1 ? mid : Math.Min(mid, r2));
                    s.Dispose();
                    h.Dispose();
                    lo = mid;
                }
                catch (KernelException)
                {
                    hi = mid;
                }
            }
            throw new FeatureException(lo > 1e-3
                ? $"El redondeo de {BuildContext.Mm(r1)} no cabe en las aristas elegidas: el radio máximo es {BuildContext.Mm(Math.Floor(lo * 100) / 100)}."
                : $"El redondeo de {BuildContext.Mm(r1)} no se puede hacer en esas aristas.");
        }
    }

    private static FeatureResult BuildChamfer(BuildContext c)
    {
        var on = c.RequireBody("El chaflán");
        int[] edges = EdgeSelection(c, on);
        var mode = c.Option("mode", "distance") switch
        {
            "distance" => ChamferMode.Distance,
            "twoDistances" => ChamferMode.TwoDistances,
            "distanceAngle" => ChamferMode.DistanceAngle,
            var m => throw new FeatureException($"«{m}» no es un tipo de chaflán (distance, twoDistances, distanceAngle)."),
        };
        double d1 = c.Positive("distance", "1");
        double d2 = mode switch
        {
            ChamferMode.TwoDistances => c.Positive("distance2"),
            ChamferMode.DistanceAngle => c.Angle("angle", "45") * Math.PI / 180,
            _ => d1,
        };
        if (mode == ChamferMode.DistanceAngle && (d2 <= 0 || d2 >= Math.PI / 2)) throw new FeatureException("El ángulo del chaflán tiene que estar entre 0 y 90°.");
        var (shape, history) = c.K.ChamferTracked(on.Shape, edges, mode, d1, d2);
        using (history) return c.Done(new NamedShape(shape, c.Finish(Generated(c, history, on, shape, edges, "chamfer"))));
    }

    /// <summary>Nombres tras un redondeo o chaflán: lo que sigue hereda; la cara nueva de cada arista se llama por esa arista, y las de esquina por su vértice.</summary>
    private static TopoName?[] Generated(BuildContext c, KernelHistory history, NamedShape on, Solid shape, int[] edges, string role)
    {
        var names = c.Trace(history, shape, on);
        foreach (int e in edges)
            foreach (int j in c.K.Generated(history, on.Shape, SubshapeKind.Edge, e, shape, SubshapeKind.Face))
                names[j - 1] ??= new TopoName(c.F.Id, role, c.EdgeKey(on, e));
        foreach (int v in edges.SelectMany(e => c.K.Adjacent(on.Shape, SubshapeKind.Edge, e, SubshapeKind.Vertex)).Distinct())
            foreach (int j in c.K.Generated(history, on.Shape, SubshapeKind.Vertex, v, shape, SubshapeKind.Face))
                names[j - 1] ??= new TopoName(c.F.Id, role + "-corner", c.VertexKey(on, v));
        return names;
    }

    private static FeatureResult BuildShell(BuildContext c)
    {
        var on = c.RequireBody("El vaciado");
        int[] open = [.. c.F.RefList("faces").SelectMany(r => c.Faces(r, on)).Distinct().Order()];
        double t = c.Positive("thickness", "2") * (c.Flag("outward") ? -1 : 1);
        var special = c.F.RefList("faceThickness");
        var exprs = (c.F.Param("faceThickness") ?? "").Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (exprs.Length != special.Count) throw new FeatureException("Cada cara con espesor propio necesita su espesor.");
        var faces = new List<int>();
        var values = new List<double>();
        for (int i = 0; i < special.Count; i++)
        {
            var q = Expression.Parse(exprs[i]).Evaluate(c.Values.Lookup);
            if (q.Value <= 0 || q.Angle != 0) throw new FeatureException("Los espesores por cara tienen que ser longitudes positivas.");
            foreach (int f in c.Faces(special[i], on))
            {
                faces.Add(f);
                values.Add(q.Value * Math.Sign(t));
            }
        }
        var (shape, history) = c.K.ShellTracked(on.Shape, open, t, [.. faces], [.. values]);
        using (history)
        {
            var names = c.Trace(history, shape, on);
            for (int i = 1; i <= on.Names.Length; i++)
                foreach (int j in c.K.Generated(history, on.Shape, SubshapeKind.Face, i, shape, SubshapeKind.Face))
                    names[j - 1] ??= new TopoName(c.F.Id, "shell-inner", on.Names[i - 1].ToString());
            int edgeCount = c.K.Count(on.Shape, SubshapeKind.Edge);
            if (names.Any(n => n is null))
                for (int e = 1; e <= edgeCount; e++)
                    foreach (int j in c.K.Generated(history, on.Shape, SubshapeKind.Edge, e, shape, SubshapeKind.Face))
                        names[j - 1] ??= new TopoName(c.F.Id, "shell-rim", c.EdgeKey(on, e));
            return c.Done(new NamedShape(shape, c.Finish(names)));
        }
    }

    private static FeatureResult BuildDraft(BuildContext c)
    {
        var on = c.RequireBody("La salida");
        int[] faces = [.. c.F.RefList("faces").SelectMany(r => c.Faces(r, on)).Distinct().Order()];
        if (faces.Length == 0) throw new FeatureException("Elija las caras a las que dar salida.");
        var neutral = c.Plane(c.F.Ref("neutral") ?? throw new FeatureException("La salida necesita la cara o el plano neutro."));
        var pull = c.Flag("reverse") ? Vec.Scale(neutral.Normal, -1) : neutral.Normal;
        double angle = c.Angle("angle", "1");
        if (Math.Abs(angle) <= 1e-9 || Math.Abs(angle) >= 85) throw new FeatureException("El ángulo de salida tiene que estar entre 0 y 85°.");
        if (c.Option("sides", "one") == "both") return c.Done(DraftBothSides(c, on, neutral, angle));
        var (shape, history) = c.K.Draft(on.Shape, faces, pull, angle * Math.PI / 180, neutral.Origin, neutral.Normal);
        using (history) return c.Done(new NamedShape(shape, c.Finish(c.Trace(history, shape, on))));
    }

    /// <summary>
    /// Salida a los dos lados del plano neutro (línea de partición de un molde, C3): la pieza se parte por el plano, cada mitad
    /// sale hacia su lado con el mismo ángulo y se vuelven a unir; las caras conservan su nombre en las dos mitades.
    /// </summary>
    private static NamedShape DraftBothSides(BuildContext c, NamedShape on, Frame3d neutral, double angle)
    {
        using var half = c.K.HalfSpace(neutral.Origin, neutral.Normal);
        int count = c.K.Count(half, SubshapeKind.Face);
        var split = new NamedShape(half, [.. Enumerable.Repeat(new TopoName(c.F.Id, "parting"), count)]);
        var upper = TryCombine(c, BooleanOp.Cut, on, split);
        var lower = TryCombine(c, BooleanOp.Common, on, split);
        if (upper is null || lower is null) throw new FeatureException("El plano neutro no corta la pieza: para salida a los dos lados tiene que atravesarla.");
        NamedShape Side(NamedShape part, Point3d pull)
        {
            int[] faces = [.. Enumerable.Range(1, part.Names.Length).Where(i => c.F.RefList("faces").Any(r => part.Names[i - 1].Matches(r)))];
            if (faces.Length == 0) return part;
            var (shape, history) = c.K.Draft(part.Shape, faces, pull, angle * Math.PI / 180, neutral.Origin, neutral.Normal);
            using (history) return new NamedShape(shape, c.Finish(c.Trace(history, shape, part)));
        }
        return c.Combine(BooleanOp.Fuse, Side(upper, neutral.Normal), Side(lower, Vec.Scale(neutral.Normal, -1)));
    }

    // --- Agujero con asistente ---

    private static FeatureResult BuildHole(BuildContext c)
    {
        var on = c.RequireBody("El agujero");
        var sk = c.Prior(c.F.Param("sketch"), "El boceto con los centros");
        var frame = sk.Plane ?? throw new FeatureException("El agujero necesita un boceto.");
        var points = SketchProfiles.Build(sk.Sketch!).Points;
        if (points.Count == 0) throw new FeatureException("El boceto del agujero no tiene puntos: ponga un punto en cada centro.");
        string size = c.Option("size", "M3"), type = c.Option("type", "clearance"), fit = c.Option("fit", "medium");
        var spec = HoleTable.Default.Find(size) ?? throw new FeatureException($"«{size}» no está en agujeros.json.");
        var dir = c.Flag("reverse") ? frame.Normal : Vec.Scale(frame.Normal, -1);
        bool through = c.Option("end", "throughAll") == "throughAll";
        double depth = through ? Through(c, frame, dir) : c.Positive("depth", "10");
        string thread = c.Option("thread", "cosmetic");
        // Impresas (C7): la rosca modelada lleva la holgura radial de la impresora («holgura_rosca») y el alojamiento de tuerca, la suya.
        double nutClearance = c.F.Param("nutClearance") is { Length: > 0 } ? c.Length("nutClearance") : HoleTable.NutClearance;
        if (nutClearance < 0 || nutClearance > 2) throw new FeatureException("La holgura de la tuerca tiene que estar entre 0 y 2 mm.");
        var geometry = HoleTable.Geometry(spec, type, fit, depth, !through, thread, nutClearance);
        c.Notes.AddRange(geometry.Notes);

        var tools = new List<NamedShape>();
        foreach (var (entity, x, y) in points)
        {
            var center = frame.At(x, y);
            var radial = frame.XDir;
            var plane = new Frame3d(center, radial, Vec.Cross(radial, dir));
            var segs = geometry.Profile;
            using var profile = c.K.Profile(plane, [new ProfileLoop([.. segs.Select(s => s.Segment)])], out int[] edges);
            var tool = c.Revolve(profile, edges, [.. segs.Select(s => entity + "/" + s.Entity)], center, dir, 2 * Math.PI, role: "hole");
            if (geometry.NutAcrossFlats is { } s)
            {
                // Alojamiento de tuerca: hexágono con un vértice en x, del alto de la tuerca más la holgura.
                double r = s / Math.Sqrt(3);
                var hex = Enumerable.Range(0, 6).Select(k => (X: x + r * Math.Cos(k * Math.PI / 3), Y: y + r * Math.Sin(k * Math.PI / 3))).ToList();
                var hexSegs = Enumerable.Range(0, 6).Select(k => ProfileSegment.Line(hex[k].X, hex[k].Y, hex[(k + 1) % 6].X, hex[(k + 1) % 6].Y)).ToList();
                var hexFrame = frame with { Origin = Vec.Add(frame.Origin, Vec.Scale(dir, -0.01)) };
                using var hexProfile = c.K.Profile(hexFrame, [new ProfileLoop(hexSegs)], out int[] hexEdges);
                var pocket = c.Prism(hexProfile, hexEdges, [.. Enumerable.Range(1, 6).Select(k => $"{entity}/nut{k}")], Vec.Scale(dir, geometry.NutDepth + 0.01), role: "hole");
                tool = c.Combine(BooleanOp.Fuse, tool, pocket);
            }
            tools.Add(tool);
        }
        var all = tools.Count == 1 ? tools[0] : new NamedShape(c.K.Compound([.. tools.Select(t => t.Shape)]), [.. tools.SelectMany(t => t.Names)]);
        if (type == "tapped" && thread == "modeled")
        {
            // La rosca modelada (C3): el surco ISO 68-1 en la pared, desde la boca (libre) hasta el fondo o la profundidad de rosca.
            double length = through ? depth : c.F.Param("threadDepth") is { Length: > 0 } ? c.Positive("threadDepth") : Math.Max(spec.Pitch, depth - 1.5 * spec.Pitch);
            if (length > depth + 1e-9) throw new FeatureException("La rosca es más profunda que el agujero.");
            double clearance = c.F.Param("clearance") is { Length: > 0 } ? c.Length("clearance") : 0;
            if (clearance < 0) throw new FeatureException("La holgura radial de la rosca no puede ser negativa.");
            // La de la impresora (0,25) pasa de P/4 en las roscas finas (M3: 0,125): se queda en P/4 y se dice; la imprimibilidad ya avisa por debajo de M6.
            if (clearance > spec.Pitch / 4)
            {
                c.Notes.Add($"Holgura de rosca {BuildContext.Mm(clearance)} limitada a P/4 = {BuildContext.Mm(spec.Pitch / 4)}");
                clearance = spec.Pitch / 4;
            }
            if (clearance > 0) c.Notes.Add($"Rosca impresa: holgura radial {BuildContext.Mm(clearance)}");
            var grooves = points.Select(p => ThreadGroove(c, frame.At(p.X, p.Y), dir, frame.XDir, spec.D, spec.Pitch, internalThread: true, 0, length,
                overshootStart: true, overshootEnd: through, leftHanded: c.Flag("leftHand"), clearance: clearance, entity: p.Entity)).ToList();
            var groove = grooves.Count == 1 ? grooves[0] : new NamedShape(c.K.Compound([.. grooves.Select(g => g.Shape)]), [.. grooves.SelectMany(g => g.Names)]);
            all = c.Combine(BooleanOp.Fuse, all, groove); // la herramienta lleva la rosca: un patrón la repite
        }
        return c.Done(c.Combine(BooleanOp.Cut, on, all), all, BooleanOp.Cut);
    }
}
