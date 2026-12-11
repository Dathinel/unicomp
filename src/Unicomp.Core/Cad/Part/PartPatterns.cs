// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Cad.Kernel;

namespace Unicomp.Core.Cad;

/// <summary>Copias (C2.6): patrón lineal y circular de operaciones o del cuerpo, simetría y nervio.</summary>
public sealed partial class PartRegenerator
{
    private static FeatureResult BuildPattern(BuildContext c)
    {
        var on = c.RequireBody(FeatureKinds.Label(c.F.Kind));
        var skip = (c.F.Param("skip") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(t => int.TryParse(t, out int k) ? k : -1).ToHashSet();

        // Cada copia es una transformación que conserva el orden de las caras: la cara i de la copia es la i del original.
        var copies = new List<(int Instance, Func<Solid, Solid> Move)>();
        switch (c.F.Kind)
        {
            case FeatureKinds.LinearPattern:
            {
                var d1 = Direction(c, "direction");
                int n1 = c.Count("count", "2");
                double s1 = c.Length("spacing", "10");
                var d2 = c.F.Ref("direction2") is not null ? Direction(c, "direction2") : default;
                int n2 = c.F.Ref("direction2") is not null ? c.Count("count2", "1") : 1;
                double s2 = n2 > 1 ? c.Length("spacing2", "10") : 0;
                for (int j = 0; j < n2; j++)
                    for (int i = 0; i < n1; i++)
                    {
                        if (i == 0 && j == 0) continue;
                        var offset = Vec.Add(Vec.Scale(d1, i * s1), Vec.Scale(d2, j * s2));
                        copies.Add((j * n1 + i, s => c.K.Transform(s, Vec.TranslationMatrix(offset))));
                    }
                break;
            }
            case FeatureKinds.CircularPattern:
            {
                var (p, axis) = c.Axis(c.F.Ref("axis") ?? throw new FeatureException("El patrón circular necesita un eje."));
                if (c.Flag("reverse")) axis = Vec.Scale(axis, -1);
                int n = c.Count("count", "4");
                double total = c.Angle("angle", "360");
                double step = Math.Abs(total - 360) < 1e-9 ? 360.0 / n : n > 1 ? total / (n - 1) : 0;
                for (int i = 1; i < n; i++)
                {
                    double a = i * step * Math.PI / 180;
                    copies.Add((i, s => c.K.Transform(s, Vec.RotationMatrix(p, axis, a))));
                }
                break;
            }
            default:
            {
                var plane = c.Plane(c.F.Ref("plane") ?? throw new FeatureException("La simetría necesita un plano."));
                copies.Add((1, s => c.K.Mirror(s, plane.Origin, plane.Normal)));
                break;
            }
        }
        copies.RemoveAll(x => skip.Contains(x.Instance));
        if (copies.Count == 0) return c.Done(on);

        // Qué se repite: las operaciones dadas (su herramienta, con su suma o resta) o el cuerpo entero.
        var sources = new List<(string Id, NamedShape Tool, BooleanOp Op)>();
        if (c.Flag("body") || c.F.Param("features") is not { Length: > 0 })
            sources.Add((c.F.Id + "-body", on, BooleanOp.Fuse));
        else
            foreach (var id in c.F.Param("features")!.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var r = c.Prior(id, "La operación a repetir");
                if (r.Tool is not { } tool) throw new FeatureException($"{c.Part.Find(id)?.Name ?? id} no se puede repetir: solo extrusiones, revoluciones, agujeros y nervios.");
                sources.Add((id, tool, r.ToolOp));
            }

        var body = on;
        NamedShape? lastTool = null;
        foreach (var (id, tool, op) in sources)
        {
            var parts = new List<NamedShape>();
            foreach (var (k, move) in copies)
            {
                c.Cancel.ThrowIfCancellationRequested();
                var moved = move(tool.Shape);
                parts.Add(new NamedShape(moved, [.. tool.Names.Select(n => new TopoName(c.F.Id, "copy", n.ToString(), k))]));
            }
            var all = parts.Count == 1 ? parts[0] : new NamedShape(c.K.Compound([.. parts.Select(x => x.Shape)]), [.. parts.SelectMany(x => x.Names)]);
            body = c.Combine(op, body, all);
            lastTool = all;
        }
        return c.Done(body, lastTool, sources[^1].Op);
    }

    private static Point3d Direction(BuildContext c, string key)
    {
        var (_, d) = c.Axis(c.F.Ref(key) ?? throw new FeatureException("El patrón lineal necesita una dirección (arista o eje)."));
        return c.Flag(key == "direction" ? "reverse" : "reverse2") ? Vec.Scale(d, -1) : d;
    }

    // --- Nervio ---

    /// <summary>
    /// Nervio desde una línea abierta (diseno-cad.md §4.1): la banda de espesor alrededor de la línea, prolongada hasta la pieza.
    /// «parallel» crece en el plano del boceto hacia el lado del material (el refuerzo de una escuadra); «normal» crece normal al
    /// boceto. Lo que queda entre la línea y la pieza es el nervio; si no se cierra contra ella, falla.
    /// </summary>
    private static FeatureResult BuildRib(BuildContext c)
    {
        var on = c.RequireBody("El nervio");
        var (_, frame, profiles, _) = SketchOf(c);
        if (profiles.Chains.Count == 0) throw new FeatureException("El nervio necesita una línea abierta en el boceto.");
        double t = c.Positive("thickness", "3");
        string side = c.Option("side", "mid");
        bool normal = c.Option("direction", "parallel") == "normal";
        bool flip = c.Flag("flip");
        var bounds = c.K.Bounds(on.Shape);
        double big = 2 * Vec.Length(bounds.Size) + 10;
        NamedShape body = on;
        foreach (var chain in profiles.Chains)
        {
            NamedShape slab;
            Point3d probe;
            var (m, left) = ThinStrip.Middle(chain);
            (double X, double Y) LeftOf(double d) => (left.X * d, left.Y * d);
            if (!normal)
            {
                // Banda ancha a un lado de la línea (prolongada), en el plano del boceto, con el espesor normal a él.
                var wide = ThinStrip.Build(Extend(chain, big), big, flip ? "right" : "left");
                var (offset, length) = side switch { "mid" => (-t / 2, t), "left" => (0.0, t), "right" => (-t, t), _ => throw new FeatureException($"«{side}» no es un lado (mid, left o right).") };
                var start = frame with { Origin = Vec.Add(frame.Origin, Vec.Scale(frame.Normal, offset)) };
                using var profile = c.K.Profile(start, [new ProfileLoop([.. wide.Select(s => s.Segment)])], out int[] edges);
                slab = c.Prism(profile, edges, [.. wide.Select(s => s.Entity)], Vec.Scale(frame.Normal, length));
                var (lx, ly) = LeftOf(flip ? -1e-3 : 1e-3);
                probe = Vec.Add(frame.At(m.X + lx, m.Y + ly), Vec.Scale(frame.Normal, offset + length / 2));
            }
            else
            {
                var strip = ThinStrip.Build(chain, t, side);
                using var profile = c.K.Profile(frame, [new ProfileLoop([.. strip.Select(s => s.Segment)])], out int[] edges);
                var dir = flip ? Vec.Scale(frame.Normal, -1) : frame.Normal;
                slab = c.Prism(profile, edges, [.. strip.Select(s => s.Entity)], Vec.Scale(dir, big));
                var (lx, ly) = side switch { "left" => LeftOf(t / 2), "right" => LeftOf(-t / 2), _ => (0.0, 0.0) };
                probe = Vec.Add(frame.At(m.X + lx, m.Y + ly), Vec.Scale(dir, 1e-3));
            }

            var gap = c.Combine(BooleanOp.Cut, slab, on);
            int solids = c.K.Count(gap.Shape, SubshapeKind.Solid);
            NamedShape? piece = null;
            for (int k = 1; k <= solids && piece is null; k++)
            {
                var solid = c.K.Subshape(gap.Shape, SubshapeKind.Solid, k);
                if (c.K.Classify(solid, probe) == PointState.Inside)
                {
                    var faces = c.K.Adjacent(gap.Shape, SubshapeKind.Solid, k, SubshapeKind.Face);
                    piece = new NamedShape(solid, [.. faces.Select(f => gap.Names[f - 1])]);
                }
                else solid.Dispose();
            }
            if (piece is null) throw new FeatureException("El nervio no toca la pieza por ese lado: cambie el lado o la dirección.");
            // Cerrado contra la pieza: no llega más allá de la pieza y de la propia línea (con su espesor).
            var pb = c.K.Bounds(piece.Shape);
            var ends = chain.Segments.SelectMany(s => new[] { frame.At(s.Segment.X1, s.Segment.Y1), frame.At(s.Segment.X2, s.Segment.Y2) }).ToList();
            double slack = t + 1;
            var lo = new Point3d(Math.Min(bounds.Min.X, ends.Min(p => p.X)) - slack, Math.Min(bounds.Min.Y, ends.Min(p => p.Y)) - slack, Math.Min(bounds.Min.Z, ends.Min(p => p.Z)) - slack);
            var hi = new Point3d(Math.Max(bounds.Max.X, ends.Max(p => p.X)) + slack, Math.Max(bounds.Max.Y, ends.Max(p => p.Y)) + slack, Math.Max(bounds.Max.Z, ends.Max(p => p.Z)) + slack);
            if (pb.Min.X < lo.X || pb.Min.Y < lo.Y || pb.Min.Z < lo.Z || pb.Max.X > hi.X || pb.Max.Y > hi.Y || pb.Max.Z > hi.Z)
                throw new FeatureException("El nervio no se cierra contra la pieza: prolongue la línea hasta las paredes o cambie el lado.");
            body = c.Combine(BooleanOp.Fuse, body, piece);
        }
        return c.Done(body);
    }

    /// <summary>La cadena con sus extremos rectos prolongados <paramref name="by"/> mm.</summary>
    private static SketchChain Extend(SketchChain chain, double by)
    {
        var segs = chain.Segments.ToList();
        if (segs.Count == 1 && segs[0].Segment.Kind == ProfileSegmentKind.Line)
        {
            var s = segs[0].Segment;
            var (dx, dy) = Unit(s);
            segs[0] = segs[0] with { Segment = ProfileSegment.Line(s.X1 - dx * by, s.Y1 - dy * by, s.X2 + dx * by, s.Y2 + dy * by) };
            return new SketchChain(segs);
        }
        // Con varios tramos se prolonga el extremo libre de cada punta.
        segs[0] = segs[0] with { Segment = Stretch(segs[0].Segment, segs[1].Segment, by) };
        segs[^1] = segs[^1] with { Segment = Stretch(segs[^1].Segment, segs[^2].Segment, by) };
        return new SketchChain(segs);
    }

    private static ProfileSegment Stretch(ProfileSegment s, ProfileSegment neighbor, double by)
    {
        if (s.Kind != ProfileSegmentKind.Line) return s;
        var (dx, dy) = Unit(s);
        bool startFree = Math.Min(Dist((s.X2, s.Y2), (neighbor.X1, neighbor.Y1)), Dist((s.X2, s.Y2), (neighbor.X2, neighbor.Y2)))
            < Math.Min(Dist((s.X1, s.Y1), (neighbor.X1, neighbor.Y1)), Dist((s.X1, s.Y1), (neighbor.X2, neighbor.Y2)));
        return startFree
            ? ProfileSegment.Line(s.X1 - dx * by, s.Y1 - dy * by, s.X2, s.Y2)
            : ProfileSegment.Line(s.X1, s.Y1, s.X2 + dx * by, s.Y2 + dy * by);
    }

    private static (double X, double Y) Unit(ProfileSegment s)
    {
        double dx = s.X2 - s.X1, dy = s.Y2 - s.Y1, l = Math.Sqrt(dx * dx + dy * dy);
        return (dx / l, dy / l);
    }

    private static double Dist((double X, double Y) a, (double X, double Y) b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));
}
