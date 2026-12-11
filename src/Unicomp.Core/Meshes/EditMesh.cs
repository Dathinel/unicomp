// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Numerics;
using Unicomp.Core.Cad.Kernel;

namespace Unicomp.Core.Meshes;

public readonly record struct HalfEdge(int Vertex, int Face, int Next, int Twin);

/// <summary>Polígonos orientados en mm y sus medias aristas. Cada operación devuelve una malla nueva.</summary>
public sealed class EditMesh
{
    public IReadOnlyList<Vector3> Vertices { get; }
    public IReadOnlyList<int[]> Faces { get; }
    public IReadOnlyList<HalfEdge> Edges { get; }
    public bool SmoothNormals { get; }

    public EditMesh(IEnumerable<Vector3> vertices, IEnumerable<int[]> faces, bool smoothNormals = false)
    {
        Vertices = vertices.ToArray();
        Faces = faces.Select(f => f.ToArray()).ToArray();
        SmoothNormals = smoothNormals;
        if (Vertices.Count > 500_000 || Faces.Count > 500_000 || Vertices.Any(p => !Finite(p)))
            throw new InvalidDataException("Malla demasiado grande o con posiciones no finitas.");
        var edges = new List<HalfEdge>();
        var directed = new Dictionary<(int, int), int>();
        for (int f = 0; f < Faces.Count; f++)
        {
            int[] face = Faces[f];
            if (face.Length < 3 || face.Distinct().Count() != face.Length || face.Any(v => v < 0 || v >= Vertices.Count))
                throw new InvalidDataException("Cara con índices inválidos o repetidos.");
            int start = edges.Count;
            for (int i = 0; i < face.Length; i++)
            {
                if (!directed.TryAdd((face[i], face[(i + 1) % face.Length]), edges.Count))
                    throw new InvalidDataException("Arista duplicada: la malla no está orientada o no es manifold.");
                edges.Add(new(face[i], f, start + (i + 1) % face.Length, -1));
            }
        }
        for (int e = 0; e < edges.Count; e++)
            if (directed.TryGetValue((edges[edges[e].Next].Vertex, edges[e].Vertex), out int twin))
                edges[e] = edges[e] with { Twin = twin };
        Edges = edges;
    }

    public static EditMesh Cube(float size)
    {
        if (!float.IsFinite(size) || size <= 0) throw new ArgumentOutOfRangeException(nameof(size));
        float h = size / 2;
        return new([new(-h, -h, -h), new(h, -h, -h), new(h, h, -h), new(-h, h, -h),
            new(-h, -h, h), new(h, -h, h), new(h, h, h), new(-h, h, h)],
            [[0, 3, 2, 1], [4, 5, 6, 7], [0, 1, 5, 4], [1, 2, 6, 5], [2, 3, 7, 6], [3, 0, 4, 7]]);
    }

    internal static bool Finite(Vector3 p) => float.IsFinite(p.X) && float.IsFinite(p.Y) && float.IsFinite(p.Z);
    public Vector3 Center(int face) => Faces[face].Aggregate(Vector3.Zero, (p, v) => p + Vertices[v]) / Faces[face].Length;
    public Vector3 Normal(int face)
    {
        Vector3 n = Vector3.Zero;
        int[] f = Faces[face];
        for (int i = 0; i < f.Length; i++) n += Vector3.Cross(Vertices[f[i]], Vertices[f[(i + 1) % f.Length]]);
        return n.LengthSquared() > 1e-16f ? Vector3.Normalize(n) : Vector3.UnitZ;
    }

    public IReadOnlySet<int> Linked(int vertex)
    {
        if (vertex < 0 || vertex >= Vertices.Count) throw new ArgumentOutOfRangeException(nameof(vertex));
        var adjacency = Enumerable.Range(0, Vertices.Count).Select(_ => new List<int>()).ToArray();
        foreach (var e in Edges)
        {
            int b = Edges[e.Next].Vertex;
            adjacency[e.Vertex].Add(b); adjacency[b].Add(e.Vertex);
        }
        var result = new HashSet<int> { vertex };
        var pending = new Queue<int>(); pending.Enqueue(vertex);
        while (pending.TryDequeue(out int v))
            foreach (int n in adjacency[v]) if (result.Add(n)) pending.Enqueue(n);
        return result;
    }

    public EditMesh Transform(IEnumerable<int> selection, Matrix4x4 matrix, bool mirrorX = false)
    {
        var selected = selection.ToHashSet();
        if (selected.Any(v => v < 0 || v >= Vertices.Count)) throw new InvalidDataException("Vértice fuera de la malla.");
        var positions = Vertices.ToArray();
        var original = selected.ToArray();
        foreach (int v in original)
        {
            var delta = Vector3.Transform(Vertices[v], matrix) - Vertices[v];
            positions[v] = Vertices[v] + delta;
            if (!mirrorX) continue;
            Vector3 opposite = Vertices[v] * new Vector3(-1, 1, 1);
            for (int j = 0; j < positions.Length; j++)
                if (!selected.Contains(j) && Vector3.DistanceSquared(Vertices[j], opposite) < 1e-10f)
                    positions[j] = Vertices[j] + delta * new Vector3(-1, 1, 1);
        }
        return new(positions, Faces, SmoothNormals);
    }

    public EditMesh Extrude(int face, float distance)
    {
        if (!float.IsFinite(distance) || distance == 0) throw new ArgumentOutOfRangeException(nameof(distance));
        return Ring(face, v => v + Normal(face) * distance);
    }

    public EditMesh Inset(int face, float fraction)
    {
        if (!float.IsFinite(fraction) || fraction <= 0 || fraction >= 1) throw new ArgumentOutOfRangeException(nameof(fraction));
        return Ring(face, v => Vector3.Lerp(v, Center(face), fraction));
    }

    private EditMesh Ring(int face, Func<Vector3, Vector3> position)
    {
        var vertices = Vertices.ToList(); var faces = Faces.Select(f => f.ToArray()).ToList();
        int[] old = Faces[face], top = new int[old.Length];
        for (int i = 0; i < old.Length; i++) { top[i] = vertices.Count; vertices.Add(position(Vertices[old[i]])); }
        faces[face] = top;
        for (int i = 0; i < old.Length; i++)
        {
            int j = (i + 1) % old.Length;
            faces.Add([old[i], old[j], top[j], top[i]]);
        }
        return new(vertices, faces, SmoothNormals);
    }

    public (EditMesh Remaining, EditMesh Detached) Separate(IEnumerable<int> selection)
    {
        var selected = selection.ToHashSet();
        if (selected.Any(f => f < 0 || f >= Faces.Count)) throw new InvalidDataException("Cara fuera de la malla.");
        return (Compact(Faces.Where((_, i) => !selected.Contains(i))), Compact(Faces.Where((_, i) => selected.Contains(i))));
    }

    private EditMesh Compact(IEnumerable<int[]> faces)
    {
        int[][] fs = faces.ToArray(); int[] used = fs.SelectMany(f => f).Distinct().ToArray();
        var map = used.Select((v, i) => (v, i)).ToDictionary(x => x.v, x => x.i);
        return new(used.Select(v => Vertices[v]), fs.Select(f => f.Select(v => map[v]).ToArray()), SmoothNormals);
    }

    public EditMesh Join(EditMesh other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return new(Vertices.Concat(other.Vertices), Faces.Concat(other.Faces.Select(f => f.Select(v => v + Vertices.Count).ToArray())), SmoothNormals);
    }
    public EditMesh Smooth(bool enabled = true) => new(Vertices, Faces, enabled);

    /// <summary>Corte medio por un anillo de cuadriláteros, también en una banda abierta.</summary>
    public EditMesh LoopCut(int edge)
    {
        if (edge < 0 || edge >= Edges.Count) throw new ArgumentOutOfRangeException(nameof(edge));
        var cuts = new Dictionary<int, int>();
        var pending = new Queue<int>(); pending.Enqueue(edge);
        while (pending.TryDequeue(out int e))
        {
            int f = Edges[e].Face;
            if (cuts.ContainsKey(f)) continue;
            if (Faces[f].Length != 4) throw new InvalidDataException("El corte en bucle requiere un anillo de cuadriláteros.");
            cuts.Add(f, e);
            foreach (int cross in new[] { e, Edges[Edges[e].Next].Next })
                if (Edges[cross].Twin >= 0) pending.Enqueue(Edges[cross].Twin);
        }
        var points = Vertices.ToList(); var mids = new Dictionary<(int, int), int>();
        int Mid(int a, int b)
        {
            var key = a < b ? (a, b) : (b, a);
            if (!mids.TryGetValue(key, out int id)) { id = points.Count; points.Add((Vertices[a] + Vertices[b]) / 2); mids.Add(key, id); }
            return id;
        }
        var faces = new List<int[]>();
        for (int f = 0; f < Faces.Count; f++)
        {
            if (!cuts.TryGetValue(f, out int e)) { faces.Add(Faces[f]); continue; }
            int a = Edges[e].Vertex, b = Edges[Edges[e].Next].Vertex;
            int c = Edges[Edges[Edges[e].Next].Next].Vertex, d = Edges[Edges[Edges[Edges[e].Next].Next].Next].Vertex;
            int ab = Mid(a, b), cd = Mid(c, d);
            faces.Add([a, ab, cd, d]); faces.Add([ab, b, c, cd]);
        }
        return new(points, faces, SmoothNormals);
    }

    public SolidMesh Triangulate()
    {
        var positions = new List<float>(); var normals = new List<float>(); var indices = new List<int>(); var ids = new List<int>();
        var smooth = new Vector3[Vertices.Count];
        if (SmoothNormals)
            for (int f = 0; f < Faces.Count; f++) foreach (int v in Faces[f]) smooth[v] += Normal(f);
        for (int f = 0; f < Faces.Count; f++)
        {
            int first = positions.Count / 3;
            foreach (int v in Faces[f])
            {
                Vector3 p = Vertices[v], n = SmoothNormals && smooth[v].LengthSquared() > 1e-16f ? Vector3.Normalize(smooth[v]) : Normal(f);
                positions.AddRange([p.X, p.Y, p.Z]); normals.AddRange([n.X, n.Y, n.Z]);
            }
            foreach (var (a, b, c) in Triangles(f)) { indices.AddRange([first + a, first + b, first + c]); ids.Add(f + 1); }
        }
        return new(positions.ToArray(), normals.ToArray(), indices.ToArray(), ids.ToArray());
    }

    private IEnumerable<(int A, int B, int C)> Triangles(int face)
    {
        int[] polygon = Faces[face];
        var normal = Normal(face);
        int axis = Math.Abs(normal.X) > Math.Abs(normal.Y) ? (Math.Abs(normal.X) > Math.Abs(normal.Z) ? 0 : 2) : (Math.Abs(normal.Y) > Math.Abs(normal.Z) ? 1 : 2);
        Vector2 Project(int i)
        {
            var p = Vertices[polygon[i]];
            return axis switch { 0 => new(p.Y, p.Z), 1 => new(p.Z, p.X), _ => new(p.X, p.Y) };
        }
        static float Cross(Vector2 a, Vector2 b) => a.X * b.Y - a.Y * b.X;
        float sign = Math.Sign(axis switch { 0 => normal.X, 1 => normal.Y, _ => normal.Z });
        var pending = Enumerable.Range(0, polygon.Length).ToList();
        while (pending.Count > 3)
        {
            bool found = false;
            for (int i = 0; i < pending.Count; i++)
            {
                int a = pending[(i + pending.Count - 1) % pending.Count], b = pending[i], c = pending[(i + 1) % pending.Count];
                Vector2 pa = Project(a), pb = Project(b), pc = Project(c);
                if (Cross(pb - pa, pc - pb) * sign <= 1e-10f) continue;
                bool inside = pending.Any(j => j != a && j != b && j != c && Cross(pb - pa, Project(j) - pa) * sign >= -1e-10f
                    && Cross(pc - pb, Project(j) - pb) * sign >= -1e-10f && Cross(pa - pc, Project(j) - pc) * sign >= -1e-10f);
                if (inside) continue;
                yield return (a, b, c); pending.RemoveAt(i); found = true; break;
            }
            if (!found) throw new InvalidDataException("La cara se cruza consigo misma o tiene área nula.");
        }
        if (pending.Count == 3) yield return (pending[0], pending[1], pending[2]);
    }

    public static EditMesh FromTriangles(float[] positions, uint[] triangles)
    {
        if (positions.Length % 3 != 0 || triangles.Length % 3 != 0) throw new InvalidDataException("Triángulos incompletos.");
        var vertices = new List<Vector3>(); var map = new Dictionary<Vector3, int>(); var remap = new int[positions.Length / 3];
        for (int i = 0; i < remap.Length; i++)
        {
            var p = new Vector3(positions[i * 3], positions[i * 3 + 1], positions[i * 3 + 2]);
            if (!map.TryGetValue(p, out int id)) { id = vertices.Count; vertices.Add(p); map.Add(p, id); }
            remap[i] = id;
        }
        if (triangles.Any(i => i >= remap.Length)) throw new InvalidDataException("Índice fuera de la malla.");
        return new(vertices, Enumerable.Range(0, triangles.Length / 3).Select(t => new[] { remap[triangles[t * 3]], remap[triangles[t * 3 + 1]], remap[triangles[t * 3 + 2]] }));
    }
}
