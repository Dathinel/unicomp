// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using Unicomp.Core.Cad.Kernel;
using Unicomp.Core.Mechanics;

namespace Unicomp.Core.Cad;

public sealed partial class PartRegenerator
{
    /// <summary>Lo que necesita una operación al construirse: sus parámetros evaluados, el cuerpo anterior y cómo resolver referencias (§4.3).</summary>
    private sealed class BuildContext(PartRegenerator owner, PartDefinition part, Feature feature, string key, NamedShape? body, List<FeatureResult> done, VariableValues values, CancellationToken cancel)
    {
        /// <summary>Las láminas de antes (de la última operación de lámina o chapa), o null.</summary>
        public SheetState? Sheet { get; init; }
        /// <summary>Las láminas que deja esta operación (las de lámina y chapa la ponen antes de <see cref="Done"/>).</summary>
        public SheetState? SheetOut { get; set; }
        public PartContext? Context { get; init; }
        public ISolidKernel K => owner._kernel;
        public PartDefinition Part => part;
        public Feature F => feature;
        public string Key => key;
        public NamedShape? Body => body;
        public VariableValues Values => values;
        public CancellationToken Cancel => cancel;
        /// <summary>Los archivos adjuntos del montaje (cuerpos importados de STEP).</summary>
        public IReadOnlyDictionary<string, byte[]>? Files { get; init; }
        /// <summary>Alguna referencia se resolvió por parecido: la operación queda en ámbar.</summary>
        public bool Amber { get; private set; }
        public List<string> Notes { get; } = [];

        public FeatureResult Done(NamedShape? newBody, NamedShape? tool = null, BooleanOp op = BooleanOp.Fuse) => new()
        {
            FeatureId = F.Id, Hash = Key, Body = newBody, Tool = tool, ToolOp = op, Notes = [.. Notes], Sheet = SheetOut,
            Status = Amber || Warning is not null ? FeatureStatus.Warning : FeatureStatus.Ok,
            Message = Warning ?? (Amber ? "Una referencia se reasignó por parecido: compruébelo." : null),
        };

        /// <summary>Un problema de fabricación que deja la operación en ámbar (radio menor que el mínimo, holgura fuera de la regla Slot).</summary>
        public string? Warning { get; set; }

        public NamedShape RequireBody(string what) => Body ?? throw new FeatureException($"{what} necesita un sólido antes en el árbol.");

        // --- Parámetros ---

        public Quantity Eval(string name, string? fallback)
        {
            string? text = F.Param(name) ?? fallback;
            if (string.IsNullOrWhiteSpace(text)) throw new FeatureException($"Falta el parámetro «{name}».");
            return Expression.Parse(text).Evaluate(values.Lookup);
        }

        public double Length(string name, string? fallback = null)
        {
            var q = Eval(name, fallback);
            if (q.Angle != 0 || q.Length is not (0 or 1)) throw new FeatureException($"«{name}» tiene que ser una longitud y vale {q.Value} {q.Unit}.");
            if (!double.IsFinite(q.Value)) throw new FeatureException($"«{name}» no da un número.");
            return q.Value;
        }

        public double Positive(string name, string? fallback = null)
        {
            double v = Length(name, fallback);
            if (v <= 0) throw new FeatureException($"«{name}» tiene que ser mayor que 0 (vale {Mm(v)}).");
            return v;
        }

        /// <summary>Un ángulo en grados.</summary>
        public double Angle(string name, string? fallback = null)
        {
            var q = Eval(name, fallback);
            if (q.Length != 0 || q.Angle is not (0 or 1) || !double.IsFinite(q.Value)) throw new FeatureException($"«{name}» tiene que ser un ángulo.");
            return q.Value;
        }

        /// <summary>Un número sin unidades (vueltas, escala).</summary>
        public double Number(string name, string? fallback = null)
        {
            var q = Eval(name, fallback);
            if (!q.IsPure || !double.IsFinite(q.Value)) throw new FeatureException($"«{name}» tiene que ser un número sin unidades.");
            return q.Value;
        }

        public int Count(string name, string fallback)
        {
            var q = Eval(name, fallback);
            if (!q.IsPure || !double.IsFinite(q.Value) || q.Value < 1 || q.Value > 10000 || Math.Abs(q.Value - Math.Round(q.Value)) > 1e-9) throw new FeatureException($"«{name}» tiene que ser un número entero de 1 a 10000.");
            return (int)Math.Round(q.Value);
        }

        public string Option(string name, string fallback) => F.Param(name) is { Length: > 0 } v ? v : fallback;

        public bool Flag(string name) => F.Param(name) is "true" or "1" or "sí";

        /// <summary>El resultado de una operación anterior (un boceto, una referencia o una operación a repetir).</summary>
        public FeatureResult Prior(string? id, string what)
        {
            if (string.IsNullOrEmpty(id)) throw new FeatureException($"Falta {what}.");
            var found = done.FindLast(r => r.FeatureId == id) ?? throw new FeatureException($"{what} ({id}) no está antes en el árbol.");
            if (found.Status is FeatureStatus.Error or FeatureStatus.Blocked) throw new FeatureException($"{what} ({Part.Find(id)?.Name ?? id}) está en rojo.");
            if (found.Status is FeatureStatus.Suppressed or FeatureStatus.RolledBack) throw new FeatureException($"{what} ({Part.Find(id)?.Name ?? id}) está suprimida.");
            return found;
        }

        // --- Referencias ---

        public int[] Faces(TopoRef r, NamedShape on)
        {
            var hits = Enumerable.Range(1, on.Names.Length).Where(i => on.Names[i - 1].Matches(r)).ToArray();
            if (hits.Length > 0) return hits;
            if (r.Signature is { Count: >= 8 } sig && owner.ClosestFace(on, sig) is int best)
            {
                Amber = true;
                return [best];
            }
            throw new FeatureException($"La referencia «{r}» ya no está en la pieza.");
        }

        public int[] Edges(TopoRef r, NamedShape on)
        {
            if (r.Faces is not { Count: 2 } pair) throw new FeatureException($"«{r}» no es una arista.");
            try
            {
                var a = Faces(pair[0], on).ToHashSet();
                var b = Faces(pair[1], on).ToHashSet();
                var edges = a.SelectMany(f => K.Adjacent(on.Shape, SubshapeKind.Face, f, SubshapeKind.Edge))
                    .Where(e => K.Adjacent(on.Shape, SubshapeKind.Edge, e, SubshapeKind.Face).Any(b.Contains)).Distinct().Order().ToArray();
                if (edges.Length > 0) return edges;
            }
            catch (FeatureException) when (r.Signature is { Count: >= 8 })
            {
            }
            if (r.Signature is { Count: >= 8 } sig && owner.ClosestEdge(on, sig) is int best)
            {
                Amber = true;
                return [best];
            }
            throw new FeatureException($"La arista «{r}» ya no está en la pieza.");
        }

        public int Vertex(TopoRef r, NamedShape on)
        {
            if (r.Faces is not { Count: 3 } faces) throw new FeatureException($"«{r}» no es un vértice.");
            var sets = faces.Select(f => Faces(f, on).ToHashSet()).ToList();
            int count = K.Count(on.Shape, SubshapeKind.Vertex);
            for (int v = 1; v <= count; v++)
            {
                var around = K.Adjacent(on.Shape, SubshapeKind.Vertex, v, SubshapeKind.Face);
                if (sets.All(s => around.Any(s.Contains))) return v;
            }
            throw new FeatureException($"El vértice «{r}» ya no está en la pieza.");
        }

        public Frame3d Plane(TopoRef r)
        {
            if (r.Feature == "origin")
                return r.Role switch
                {
                    "xy" => Frame3d.XY,
                    "xz" => Frame3d.XZ,
                    "yz" => Frame3d.YZ,
                    _ => throw new FeatureException($"«{r.Role}» no es un plano del origen."),
                };
            if (r.Faces is null && r.Role is "plane" or "sketch-plane" && r.Feature is { } id && Part.Find(id) is { } f && FeatureKinds.IsReference(f.Kind))
                return Prior(id, "El plano").Plane ?? throw new FeatureException($"{f.Name} no es un plano.");
            // Una lámina como plano de boceto: su cara de arriba con los ejes de la lámina (el boceto mide como su desarrollo).
            if (r.Faces is null && r.Role == "sheet-panel" && r.Entity is { } panel)
            {
                var region = (Sheet ?? throw new FeatureException("No hay láminas antes en el árbol.")).Region(panel);
                return region.Frame with { Origin = region.At(0, 0, region.Thickness) };
            }
            var on = RequireBody("Un plano sobre una cara");
            int face = Faces(r, on).OrderByDescending(i => K.Face(on.Shape, i).Area).First();
            var info = K.Face(on.Shape, face);
            if (info.Type != SurfaceType.Plane) throw new FeatureException($"La cara «{r}» no es plana.");
            return Frame3d.Stable(info.AxisPoint, info.AxisDirection);
        }

        public (Point3d Point, Point3d Direction) Axis(TopoRef r, Sketch? sketch = null, Frame3d? sketchFrame = null)
        {
            if (r.Feature == "origin")
                return r.Role switch
                {
                    "x" => (default, new Point3d(1, 0, 0)),
                    "y" => (default, new Point3d(0, 1, 0)),
                    "z" => (default, new Point3d(0, 0, 1)),
                    _ => throw new FeatureException($"«{r.Role}» no es un eje del origen."),
                };
            if (r.Role == "sketch" && r.Entity is { } entity)
            {
                var frame = sketchFrame ?? Prior(r.Feature, "El boceto del eje").Plane ?? Frame3d.XY;
                var s = sketch ?? Prior(r.Feature, "El boceto del eje").Sketch ?? throw new FeatureException("El eje no está en un boceto.");
                var line = s.Find(entity) is { Kind: SketchEntityKind.Line } l ? l : throw new FeatureException($"«{entity}» no es una línea del boceto.");
                var (ax, ay) = s.PointOf(line.A!);
                var (bx, by) = s.PointOf(line.B!);
                return (frame.At(ax, ay), Vec.Normalize(Vec.Sub(frame.At(bx, by), frame.At(ax, ay))));
            }
            if (r.Faces is null && r.Feature is { } id && Part.Find(id) is { } f && FeatureKinds.IsReference(f.Kind))
                return Prior(id, "El eje").Axis ?? throw new FeatureException($"{f.Name} no es un eje.");
            var on = RequireBody("Un eje sobre la pieza");
            if (r.Faces is { Count: 2 })
            {
                var e = K.Edge(on.Shape, Edges(r, on)[0]);
                return e.Type switch
                {
                    CurveType.Line => (e.Start, Vec.Normalize(Vec.Sub(e.End, e.Start))),
                    CurveType.Circle => (e.Center, e.Direction),
                    _ => throw new FeatureException("Esa arista no es recta ni circular."),
                };
            }
            var face = K.Face(on.Shape, Faces(r, on)[0]);
            if (face.Type is SurfaceType.Cylinder or SurfaceType.Cone or SurfaceType.Torus) return (face.AxisPoint, face.AxisDirection);
            throw new FeatureException("Esa cara no tiene eje.");
        }

        public Point3d Point(TopoRef r)
        {
            if (r.Feature == "origin") return default;
            if (r.Role == "sketch" && r.Entity is { } entity)
            {
                var res = Prior(r.Feature, "El boceto del punto");
                var s = res.Sketch ?? throw new FeatureException("El punto no está en un boceto.");
                var (x, y) = s.PointOf(entity);
                return (res.Plane ?? Frame3d.XY).At(x, y);
            }
            if (r.Faces is null && r.Feature is { } id && Part.Find(id) is { } f && FeatureKinds.IsReference(f.Kind))
                return Prior(id, "El punto").Point ?? throw new FeatureException($"{f.Name} no es un punto.");
            var on = RequireBody("Un punto de la pieza");
            if (r.Faces is { Count: 3 }) return K.SubshapeBounds(on.Shape, SubshapeKind.Vertex, Vertex(r, on)).Min;
            if (r.Faces is { Count: 2 }) return K.Edge(on.Shape, Edges(r, on)[0]).Mid;
            return K.Face(on.Shape, Faces(r, on)[0]).Centroid;
        }

        // --- Nombres ---

        /// <summary>«F1:side:S1.L2#0 | F1:cap-end:#0»: la arista por sus dos caras, ordenadas.</summary>
        public string EdgeKey(NamedShape on, int edge) =>
            string.Join(" | ", K.Adjacent(on.Shape, SubshapeKind.Edge, edge, SubshapeKind.Face).Select(f => on.Names[f - 1].ToString()).Order(StringComparer.Ordinal));

        public string VertexKey(NamedShape on, int vertex) =>
            string.Join(" | ", K.Adjacent(on.Shape, SubshapeKind.Vertex, vertex, SubshapeKind.Face).Select(f => on.Names[f - 1].ToString()).Distinct().Order(StringComparer.Ordinal));

        /// <summary>Nombra las caras de <paramref name="output"/> por el historial: las que siguen o se modificaron heredan el nombre de su entrada.</summary>
        public TopoName?[] Trace(KernelHistory history, Solid output, params NamedShape[] inputs)
        {
            var names = new TopoName?[K.Count(output, SubshapeKind.Face)];
            foreach (var input in inputs)
                for (int i = 1; i <= input.Names.Length; i++)
                {
                    K.Modified(history, input.Shape, SubshapeKind.Face, i, output, out var into);
                    foreach (int j in into) names[j - 1] ??= input.Names[i - 1];
                }
            return names;
        }

        /// <summary>Las caras sin nombre todavía se llaman «new» con su orden (no son estables, pero no deberían quedar).</summary>
        public TopoName[] Finish(TopoName?[] names)
        {
            int n = 0;
            return [.. names.Select(x => x ?? new TopoName(F.Id, "new", null, ++n))];
        }

        /// <summary>Booleana del cuerpo con una herramienta, con los nombres de las dos.</summary>
        public NamedShape Combine(BooleanOp op, NamedShape? on, NamedShape tool)
        {
            if (on is null)
            {
                if (op == BooleanOp.Fuse) return tool;
                throw new FeatureException(op == BooleanOp.Cut ? "No hay sólido que cortar: el corte necesita un sólido antes." : "No hay sólido con el que intersecar.");
            }
            var (shape, history) = K.CombineTracked(op, on.Shape, tool.Shape);
            using (history)
            {
                if (K.Count(shape, SubshapeKind.Solid) == 0)
                {
                    shape.Dispose();
                    throw new FeatureException(op == BooleanOp.Cut ? "El corte se lleva toda la pieza." : "La operación deja la pieza vacía.");
                }
                return new NamedShape(shape, Finish(Trace(history, shape, on, tool)));
            }
        }

        /// <summary>Extrusión del perfil con caras nombradas por su tramo de boceto (<c>side</c>) y tapas (<c>cap-start</c>, <c>cap-end</c>).</summary>
        public NamedShape Prism(Solid profile, int[] segmentEdges, IReadOnlyList<string> entities, Point3d vector, string? role = null)
        {
            var (shape, history) = K.PrismTracked(profile, vector);
            using (history) return new NamedShape(shape, Finish(SweepNames(history, profile, shape, segmentEdges, entities, role)));
        }

        public NamedShape Revolve(Solid profile, int[] segmentEdges, IReadOnlyList<string> entities, Point3d point, Point3d axis, double radians, string? role = null)
        {
            var (shape, history) = K.RevolveTracked(profile, point, axis, radians);
            using (history) return new NamedShape(shape, Finish(SweepNames(history, profile, shape, segmentEdges, entities, role)));
        }

        /// <summary>Barrido del perfil por la trayectoria, con caras nombradas como las de una extrusión (lados por su tramo y tapas).</summary>
        public NamedShape Sweep(Solid profile, int[] segmentEdges, IReadOnlyList<string> entities, Solid path, SweepOrientation orientation, Point3d binormal, SweepTransition transition, double endScale, string? role = null,
            Solid? guide = null, SweepGuideContact contact = SweepGuideContact.Orient, double twistRadians = 0)
        {
            Solid shape;
            KernelHistory history;
            try
            {
                (shape, history) = K.Sweep(profile, path, orientation, binormal, transition, endScale, guide, contact, twistRadians);
            }
            catch (KernelException e) when (e.Status == KernelStatus.InvalidArgument && e.Detail.Length > 0)
            {
                // «el perfil tiene que estar en el principio de la trayectoria»: el motivo del kernel dice más que «datos no válidos».
                throw new FeatureException(char.ToUpperInvariant(e.Detail[0]) + e.Detail[1..] + ".");
            }
            using (history) return new NamedShape(shape, Finish(SweepNames(history, profile, shape, segmentEdges, entities, role)));
        }

        private TopoName?[] SweepNames(KernelHistory history, Solid profile, Solid shape, int[] segmentEdges, IReadOnlyList<string> entities, string? role)
        {
            var names = new TopoName?[K.Count(shape, SubshapeKind.Face)];
            for (int s = 0; s < segmentEdges.Length; s++)
            {
                if (segmentEdges[s] == 0) continue;
                foreach (int j in K.Generated(history, profile, SubshapeKind.Edge, segmentEdges[s], shape, SubshapeKind.Face))
                    names[j - 1] ??= new TopoName(F.Id, role ?? "side", entities[s]);
            }
            foreach (int j in K.Caps(history, shape, last: false)) names[j - 1] ??= new TopoName(F.Id, "cap-start");
            foreach (int j in K.Caps(history, shape, last: true)) names[j - 1] ??= new TopoName(F.Id, "cap-end");
            return names;
        }

        public static string Mm(double v) => string.Create(SpanishNumbers.Culture, $"{v:0.###} mm");
    }

    // --- Firma geométrica (respaldo por parecido, §4.3) ---

    /// <summary>La consulta de una cara del cuerpo: su nombre más su firma (centroide, normal, área y tipo).</summary>
    public TopoRef FaceRef(NamedShape on, int face)
    {
        ArgumentNullException.ThrowIfNull(on);
        var f = _kernel.Face(on.Shape, face);
        return on.Names[face - 1].ToRef() with { Signature = [f.Centroid.X, f.Centroid.Y, f.Centroid.Z, f.Normal.X, f.Normal.Y, f.Normal.Z, f.Area, (double)f.Type] };
    }

    /// <summary>La consulta de una arista: sus dos caras y su firma (punto medio, dirección, longitud y tipo).</summary>
    public TopoRef EdgeRef(NamedShape on, int edge)
    {
        ArgumentNullException.ThrowIfNull(on);
        var faces = _kernel.Adjacent(on.Shape, SubshapeKind.Edge, edge, SubshapeKind.Face);
        if (faces.Length != 2) throw new FeatureException("La arista no separa dos caras.");
        var e = _kernel.Edge(on.Shape, edge);
        var d = e.Type == CurveType.Circle ? e.Direction : Vec.Normalize(Vec.Sub(e.End, e.Start));
        return new TopoRef { Faces = [FaceRef(on, faces[0]), FaceRef(on, faces[1])], Signature = [e.Mid.X, e.Mid.Y, e.Mid.Z, d.X, d.Y, d.Z, e.Length, (double)e.Type] };
    }

    /// <summary>La consulta de un vértice: sus tres primeras caras.</summary>
    public TopoRef VertexRef(NamedShape on, int vertex)
    {
        ArgumentNullException.ThrowIfNull(on);
        var faces = _kernel.Adjacent(on.Shape, SubshapeKind.Vertex, vertex, SubshapeKind.Face);
        if (faces.Length < 3) throw new FeatureException("El vértice no está entre tres caras.");
        return new TopoRef { Faces = [.. faces.Take(3).Select(f => FaceRef(on, f))] };
    }

    /// <summary>La cara (desde 1) de una consulta en el cuerpo: por su nombre o, si ya no está, por su firma; null si no hay ninguna.</summary>
    public int? FindFace(NamedShape on, TopoRef r)
    {
        ArgumentNullException.ThrowIfNull(on);
        ArgumentNullException.ThrowIfNull(r);
        for (int i = 1; i <= on.Names.Length; i++) if (on.Names[i - 1].Matches(r)) return i;
        return r.Signature is { Count: >= 8 } sig ? ClosestFace(on, sig) : null;
    }

    private int? ClosestFace(NamedShape on, IReadOnlyList<double> sig)
    {
        var c = new Point3d(sig[0], sig[1], sig[2]);
        var n = new Point3d(sig[3], sig[4], sig[5]);
        double area = sig[6], scale = Math.Max(1, Math.Sqrt(area));
        int? best = null;
        double bestScore = 1.0;
        for (int i = 1; i <= on.Names.Length; i++)
        {
            var f = _kernel.Face(on.Shape, i);
            if ((int)f.Type != (int)sig[7]) continue;
            double score = Vec.Distance(f.Centroid, c) / scale + (1 - Vec.Dot(f.Normal, n)) + Math.Abs(f.Area - area) / Math.Max(Math.Max(f.Area, area), 1e-9);
            if (score < bestScore) (best, bestScore) = (i, score);
        }
        return best;
    }

    private int? ClosestEdge(NamedShape on, IReadOnlyList<double> sig)
    {
        var m = new Point3d(sig[0], sig[1], sig[2]);
        var d = new Point3d(sig[3], sig[4], sig[5]);
        double length = sig[6], scale = Math.Max(1, length);
        int? best = null;
        double bestScore = 1.0;
        int count = _kernel.Count(on.Shape, SubshapeKind.Edge);
        for (int i = 1; i <= count; i++)
        {
            var e = _kernel.Edge(on.Shape, i);
            if ((int)e.Type != (int)sig[7] || e.Degenerated) continue;
            var dir = e.Type == CurveType.Circle ? e.Direction : Vec.Normalize(Vec.Sub(e.End, e.Start));
            double score = Vec.Distance(e.Mid, m) / scale + (1 - Math.Abs(Vec.Dot(dir, d))) + Math.Abs(e.Length - length) / Math.Max(Math.Max(e.Length, length), 1e-9);
            if (score < bestScore) (best, bestScore) = (i, score);
        }
        return best;
    }

    internal static string Format(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);
}
