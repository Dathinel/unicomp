// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Numerics;
using Unicomp.Core.Cad.Kernel;

namespace Unicomp.Core.Meshes;

public enum MeshModifierKind { Mirror, LinearArray, CircularArray, Subdivide, Solidify, BooleanUnion, BooleanDifference, BooleanIntersection, Bevel, Decimate }

public sealed record MeshModifier(MeshModifierKind Kind, float Amount = 1, int Count = 2, bool Enabled = true)
{
    public EditMesh? Operand { get; init; }
}

public sealed class MeshPipeline(EditMesh source)
{
    public EditMesh Source { get; } = source;
    public List<MeshModifier> Modifiers { get; } = [];

    public EditMesh Evaluate()
    {
        var mesh = Source;
        foreach (var modifier in Modifiers.Where(m => m.Enabled))
        {
            if (!float.IsFinite(modifier.Amount) || modifier.Count < 1 || modifier.Count > 64)
                throw new InvalidDataException("Parámetros del modificador fuera de rango.");
            mesh = modifier.Kind switch
            {
                MeshModifierKind.Mirror => mesh.Join(new EditMesh(mesh.Vertices.Select(p => p * new Vector3(-1, 1, 1)), mesh.Faces.Select(f => f.Reverse().ToArray()), mesh.SmoothNormals)),
                MeshModifierKind.LinearArray => Array(mesh, modifier, false),
                MeshModifierKind.CircularArray => Array(mesh, modifier, true),
                MeshModifierKind.Subdivide => Subdivide(mesh),
                MeshModifierKind.Solidify => Solidify(mesh, modifier.Amount),
                MeshModifierKind.Bevel => Bevel(mesh, modifier.Amount),
                MeshModifierKind.Decimate => Decimate(mesh, modifier.Amount),
                MeshModifierKind.BooleanUnion or MeshModifierKind.BooleanDifference or MeshModifierKind.BooleanIntersection => Boolean(mesh, modifier),
                _ => throw new InvalidDataException("Modificador desconocido."),
            };
        }
        return mesh;
    }

    private static EditMesh Array(EditMesh source, MeshModifier m, bool circular)
    {
        if ((long)source.Vertices.Count * m.Count > 500_000 || (long)source.Faces.Count * m.Count > 500_000)
            throw new InvalidDataException("La matriz supera el límite de la malla.");
        var result = source;
        for (int i = 1; i < m.Count; i++)
        {
            var transform = circular ? Matrix4x4.CreateRotationZ(i * MathF.Tau / m.Count) : Matrix4x4.CreateTranslation(i * m.Amount, 0, 0);
            result = result.Join(source.Transform(Enumerable.Range(0, source.Vertices.Count), transform));
        }
        return result;
    }

    /// <summary>Catmull-Clark, con la regla cúbica de borde en superficies abiertas.</summary>
    public static EditMesh Subdivide(EditMesh mesh)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        if (mesh.Edges.Count > 500_000) throw new InvalidDataException("La subdivisión supera el límite de la malla.");
        Vector3[] centers = Enumerable.Range(0, mesh.Faces.Count).Select(mesh.Center).ToArray();
        var edgeIds = new Dictionary<(int, int), int>(); var edges = new List<(int A, int B, int F, int G)>();
        foreach (var e in mesh.Edges)
        {
            int a = e.Vertex, b = mesh.Edges[e.Next].Vertex;
            var key = a < b ? (a, b) : (b, a);
            if (!edgeIds.ContainsKey(key)) { edgeIds.Add(key, edges.Count); edges.Add((a, b, e.Face, e.Twin < 0 ? -1 : mesh.Edges[e.Twin].Face)); }
        }
        var points = mesh.Vertices.ToArray();
        var incident = Enumerable.Range(0, points.Length).Select(_ => new List<int>()).ToArray();
        var neighbors = Enumerable.Range(0, points.Length).Select(_ => new List<int>()).ToArray();
        var boundary = Enumerable.Range(0, points.Length).Select(_ => new List<int>()).ToArray();
        for (int f = 0; f < mesh.Faces.Count; f++) foreach (int v in mesh.Faces[f]) incident[v].Add(f);
        foreach (var (a, b, _, g) in edges)
        {
            neighbors[a].Add(b); neighbors[b].Add(a);
            if (g < 0) { boundary[a].Add(b); boundary[b].Add(a); }
        }
        for (int v = 0; v < points.Length; v++)
        {
            if (boundary[v].Count == 2) points[v] = mesh.Vertices[v] * .75f + (mesh.Vertices[boundary[v][0]] + mesh.Vertices[boundary[v][1]]) * .125f;
            else if (incident[v].Count > 0 && neighbors[v].Count > 0)
            {
                float n = incident[v].Count;
                var f = incident[v].Aggregate(Vector3.Zero, (s, i) => s + centers[i]) / n;
                var r = neighbors[v].Aggregate(Vector3.Zero, (s, i) => s + (mesh.Vertices[v] + mesh.Vertices[i]) / 2) / neighbors[v].Count;
                points[v] = (f + 2 * r + (n - 3) * mesh.Vertices[v]) / n;
            }
        }
        var vertices = points.ToList();
        foreach (var (a, b, f, g) in edges)
            vertices.Add(g < 0 ? (mesh.Vertices[a] + mesh.Vertices[b]) / 2 : (mesh.Vertices[a] + mesh.Vertices[b] + centers[f] + centers[g]) / 4);
        int faceStart = vertices.Count; vertices.AddRange(centers);
        int Edge(int a, int b) => points.Length + edgeIds[a < b ? (a, b) : (b, a)];
        var faces = new List<int[]>();
        for (int f = 0; f < mesh.Faces.Count; f++)
        {
            int[] old = mesh.Faces[f];
            for (int i = 0; i < old.Length; i++)
                faces.Add([old[i], Edge(old[i], old[(i + 1) % old.Length]), faceStart + f, Edge(old[(i + old.Length - 1) % old.Length], old[i])]);
        }
        return new(vertices, faces, mesh.SmoothNormals);
    }

    private static EditMesh Solidify(EditMesh mesh, float thickness)
    {
        if (thickness <= 0) throw new InvalidDataException("El espesor debe ser positivo.");
        var normals = new Vector3[mesh.Vertices.Count];
        for (int f = 0; f < mesh.Faces.Count; f++) foreach (int v in mesh.Faces[f]) normals[v] += mesh.Normal(f);
        var inner = mesh.Vertices.Select((p, i) => p - (normals[i].LengthSquared() > 1e-16f ? Vector3.Normalize(normals[i]) : Vector3.UnitZ) * thickness);
        int n = mesh.Vertices.Count;
        var faces = mesh.Faces.Select(f => f.ToArray()).Concat(mesh.Faces.Select(f => f.Reverse().Select(i => i + n).ToArray())).ToList();
        foreach (var e in mesh.Edges.Where(e => e.Twin < 0))
        {
            int a = e.Vertex, b = mesh.Edges[e.Next].Vertex;
            faces.Add([b, a, a + n, b + n]);
        }
        return new(mesh.Vertices.Concat(inner), faces, mesh.SmoothNormals);
    }

    /// <summary>Bisel de todas las aristas de una malla cerrada; Amount es la fracción de cada cara que se retira.</summary>
    public static EditMesh Bevel(EditMesh mesh, float fraction)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        if (fraction <= 0 || fraction >= 1 || mesh.Edges.Any(e => e.Twin < 0)) throw new InvalidDataException("El bisel requiere una malla cerrada y una fracción entre 0 y 1.");
        var points = new List<Vector3>(); var corners = new Dictionary<(int, int), int>(); var faces = new List<int[]>();
        for (int f = 0; f < mesh.Faces.Count; f++)
        {
            var inset = new List<int>();
            foreach (int v in mesh.Faces[f]) { corners.Add((f, v), points.Count); inset.Add(points.Count); points.Add(Vector3.Lerp(mesh.Vertices[v], mesh.Center(f), fraction)); }
            faces.Add(inset.ToArray());
        }
        for (int i = 0; i < mesh.Edges.Count; i++)
        {
            var e = mesh.Edges[i]; if (e.Twin < i) continue;
            int b = mesh.Edges[e.Next].Vertex, g = mesh.Edges[e.Twin].Face;
            faces.Add([corners[(e.Face, b)], corners[(e.Face, e.Vertex)], corners[(g, e.Vertex)], corners[(g, b)]]);
        }
        for (int v = 0; v < mesh.Vertices.Count; v++)
        {
            int start = -1;
            for (int i = 0; i < mesh.Edges.Count; i++) if (mesh.Edges[i].Vertex == v) { start = i; break; }
            if (start < 0) continue;
            var cap = new List<int>(); int edge = start;
            do { cap.Add(corners[(mesh.Edges[edge].Face, v)]); edge = mesh.Edges[mesh.Edges[edge].Twin].Next; } while (edge != start && cap.Count <= mesh.Edges.Count);
            cap.Reverse(); faces.Add(cap.ToArray());
        }
        return new(points, faces, mesh.SmoothNormals);
    }

    private static EditMesh Boolean(EditMesh mesh, MeshModifier modifier)
    {
        if (modifier.Operand is null) throw new InvalidDataException("Falta la malla herramienta de la booleana.");
        static MeshSolid Solid(EditMesh m)
        {
            var t = m.Triangulate(); var s = MeshSolid.FromTriangles(t.Positions, t.Indices.Select(i => (uint)i).ToArray());
            if (s.Status == MeshStatus.Ok) return s;
            s.Dispose(); throw new InvalidDataException("La booleana requiere mallas estancas.");
        }
        using var a = Solid(mesh); using var b = Solid(modifier.Operand);
        using var result = modifier.Kind switch { MeshModifierKind.BooleanUnion => a.Union(b), MeshModifierKind.BooleanDifference => a.Difference(b), _ => a.Intersection(b) };
        if (result.Status != MeshStatus.Ok) throw new InvalidDataException("Manifold no pudo resolver la booleana.");
        var (p, t) = result.ToTriangles(); return EditMesh.FromTriangles(p, t).Smooth(mesh.SmoothNormals);
    }

    private static EditMesh Decimate(EditMesh mesh, float ratio)
    {
        if (ratio <= 0 || ratio > 1) throw new InvalidDataException("La proporción de diezmado debe estar entre 0 y 1.");
        var tri = mesh.Triangulate(); var result = EditMesh.FromTriangles(tri.Positions, tri.Indices.Select(i => (uint)i).ToArray());
        int target = Math.Max(4, (int)(result.Faces.Count * ratio));
        if (result.Faces.Count <= target) return result.Smooth(mesh.SmoothNormals);
        using var solid = MeshSolid.FromTriangles(tri.Positions, tri.Indices.Select(i => (uint)i).ToArray());
        if (solid.Status == MeshStatus.Ok)
        {
            var min = mesh.Vertices.Aggregate(Vector3.Min);
            var max = mesh.Vertices.Aggregate(Vector3.Max);
            double low = 0, high = Vector3.Distance(min, max);
            (float[] Positions, uint[] Indices)? best = null;
            for (int step = 0; step < 16; step++)
            {
                double tolerance = (low + high) / 2;
                using var candidate = solid.Simplify(tolerance);
                int count = candidate.TriangleCount;
                if (candidate.Status != MeshStatus.Ok || count == 0) { high = tolerance; continue; }
                if (count > target) { low = tolerance; continue; }
                high = tolerance;
                best = candidate.ToTriangles();
            }
            if (best is { } reduced) return EditMesh.FromTriangles(reduced.Positions, reduced.Indices).Smooth(mesh.SmoothNormals);
        }
        return CollapseEdges(result, target).Smooth(mesh.SmoothNormals);
    }

    private static EditMesh CollapseEdges(EditMesh mesh, int target)
    {
        var points = mesh.Vertices.ToArray();
        var faces = mesh.Faces.Select(f => (int[]?)f.ToArray()).ToArray();
        var incident = Enumerable.Range(0, points.Length).Select(_ => new HashSet<int>()).ToArray();
        var boundary = new bool[points.Length];
        var versions = new int[points.Length];
        for (int f = 0; f < faces.Length; f++) foreach (int v in faces[f]!) incident[v].Add(f);
        foreach (var e in mesh.Edges.Where(e => e.Twin < 0))
            boundary[e.Vertex] = boundary[mesh.Edges[e.Next].Vertex] = true;
        var queue = new PriorityQueue<(int A, int B, int Av, int Bv), float>();
        void Enqueue(int a, int b)
        {
            if (a == b || boundary[a] || boundary[b]) return;
            if (a > b) (a, b) = (b, a);
            queue.Enqueue((a, b, versions[a], versions[b]), Vector3.DistanceSquared(points[a], points[b]));
        }
        foreach (var e in mesh.Edges) if (e.Twin >= 0) Enqueue(e.Vertex, mesh.Edges[e.Next].Vertex);
        int remaining = faces.Length;
        while (remaining > target && queue.TryDequeue(out var edge, out _))
        {
            var (a, b, av, bv) = edge;
            if (versions[a] != av || versions[b] != bv || incident[a].Count == 0 || incident[b].Count == 0) continue;
            var shared = incident[a].Intersect(incident[b]).ToArray();
            if (shared.Length != 2 || remaining - 2 < target) continue;
            var neighborsA = incident[a].SelectMany(f => faces[f]!).Where(v => v != a).ToHashSet();
            var neighborsB = incident[b].SelectMany(f => faces[f]!).Where(v => v != b).ToHashSet();
            var opposite = shared.SelectMany(f => faces[f]!).Where(v => v != a && v != b).ToHashSet();
            neighborsA.IntersectWith(neighborsB);
            if (!neighborsA.SetEquals(opposite)) continue;
            var affected = incident[a].Union(incident[b]).ToArray();
            var changed = affected.Except(shared).Select(f => (Face: f, Vertices: faces[f]!.Select(v => v == b ? a : v).ToArray())).ToArray();
            if (changed.Select(f => string.Join(",", f.Vertices.Order())).Distinct().Count() != changed.Length) continue;
            var midpoint = (points[a] + points[b]) / 2;
            bool flipped = changed.Any(f =>
            {
                var old = faces[f.Face]!;
                Vector3 Position(int v) => v == a ? midpoint : points[v];
                var normal = Vector3.Cross(points[old[1]] - points[old[0]], points[old[2]] - points[old[0]]);
                var next = Vector3.Cross(Position(f.Vertices[1]) - Position(f.Vertices[0]), Position(f.Vertices[2]) - Position(f.Vertices[0]));
                return Vector3.Dot(normal, next) <= 0;
            });
            if (flipped) continue;
            var touched = affected.SelectMany(f => faces[f]!).ToHashSet();
            foreach (int f in affected)
            {
                foreach (int v in faces[f]!) incident[v].Remove(f);
                faces[f] = null;
            }
            foreach (var f in changed)
            {
                faces[f.Face] = f.Vertices;
                foreach (int v in f.Vertices) incident[v].Add(f.Face);
            }
            points[a] = midpoint;
            remaining -= 2;
            foreach (int v in touched) versions[v]++;
            foreach (int f in touched.SelectMany(v => incident[v]).Distinct())
            {
                var face = faces[f]!;
                for (int i = 0; i < 3; i++) Enqueue(face[i], face[(i + 1) % 3]);
            }
        }
        return new EditMesh(points, faces.OfType<int[]>());
    }
}
