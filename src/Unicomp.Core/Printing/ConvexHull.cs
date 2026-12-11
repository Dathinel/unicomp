// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Numerics;
using Unicomp.Core.Mechanics;

namespace Unicomp.Core.Printing;

/// <summary>Una cara plana de la envolvente convexa (los triángulos coplanarios juntos): su normal hacia fuera, su área y si la pieza se sostiene sobre ella.</summary>
public readonly record struct HullFace(Vector3 Normal, double Area, bool Stable);

/// <summary>
/// Envolvente convexa de una malla (incremental, sobre los puntos extremos en 512 direcciones: basta para hallar las caras en que la
/// pieza se apoya). Las caras coplanarias se juntan; una es estable si el centro de masas, proyectado sobre ella, cae dentro.
/// </summary>
public static class ConvexHull
{
    public static List<HullFace> Faces(PartMesh mesh)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        var pts = Extremes(mesh);
        var tris = Build(pts);
        var centroid = mesh.Centroid;
        var result = new List<(Vector3 N, double D, double Area, List<(Vector3, Vector3, Vector3)> Tris)>();
        foreach (var (a, b, c) in tris)
        {
            Vector3 pa = pts[a], pb = pts[b], pc = pts[c];
            var n = Vector3.Cross(pb - pa, pc - pa);
            float twice = n.Length();
            if (twice < 1e-9f) continue;
            n /= twice;
            float dist = Vector3.Dot(n, pa);
            int k = result.FindIndex(f => Vector3.Dot(f.N, n) > 0.9998f && MathF.Abs((float)f.D - dist) < 0.05f);
            if (k < 0) result.Add((n, dist, twice / 2, [(pa, pb, pc)]));
            else
            {
                result[k].Tris.Add((pa, pb, pc));
                result[k] = result[k] with { Area = result[k].Area + twice / 2 };
            }
        }

        return [.. result.Select(f =>
        {
            var q = centroid - (Vector3.Dot(f.N, centroid) - (float)f.D) * f.N;
            return new HullFace(f.N, f.Area, f.Tris.Any(t => InTriangle(q, t.Item1, t.Item2, t.Item3, f.N)));
        }).OrderByDescending(f => f.Area)];
    }

    private static bool InTriangle(Vector3 q, Vector3 a, Vector3 b, Vector3 c, Vector3 n) =>
        Vector3.Dot(Vector3.Cross(b - a, q - a), n) >= -1e-4f && Vector3.Dot(Vector3.Cross(c - b, q - b), n) >= -1e-4f && Vector3.Dot(Vector3.Cross(a - c, q - c), n) >= -1e-4f;

    /// <summary>Los vértices más lejanos en 512 direcciones repartidas (espiral de Fibonacci), sin repetir.</summary>
    private static List<Vector3> Extremes(PartMesh mesh)
    {
        const int n = 512;
        if (mesh.VertexCount == 0) return [];
        var dirs = new Vector3[n];
        double golden = Math.PI * (3 - Math.Sqrt(5));
        for (int i = 0; i < n; i++)
        {
            double y = 1 - 2 * (i + 0.5) / n, r = Math.Sqrt(1 - y * y), th = golden * i;
            dirs[i] = new Vector3((float)(r * Math.Cos(th)), (float)y, (float)(r * Math.Sin(th)));
        }

        var best = new int[n];
        var bestDot = new float[n];
        Array.Fill(bestDot, float.MinValue);
        for (int v = 0; v < mesh.VertexCount; v++)
        {
            var p = mesh.Vertex(v);
            for (int i = 0; i < n; i++)
            {
                float d = Vector3.Dot(p, dirs[i]);
                if (d > bestDot[i])
                {
                    bestDot[i] = d;
                    best[i] = v;
                }
            }
        }

        return [.. best.Distinct().Select(mesh.Vertex)];
    }

    /// <summary>Envolvente incremental: triángulos (índices de <paramref name="pts"/>) con la normal hacia fuera.</summary>
    private static List<(int A, int B, int C)> Build(List<Vector3> pts)
    {
        if (pts.Count < 4) return [];
        var center = pts.Aggregate(Vector3.Zero, (s, p) => s + p) / pts.Count;
        float size = pts.Max(p => Vector3.Distance(p, center));
        float eps = 1e-5f * Math.Max(size, 1);
        // Tetraedro inicial: dos puntos lejanos, el más lejano a su recta y el más lejano a su plano.
        int i0 = 0, i1 = Enumerable.Range(0, pts.Count).MaxBy(i => Vector3.Distance(pts[i], pts[0]));
        if (!(Vector3.Distance(pts[i1], pts[i0]) > eps)) return []; // todos en un punto (o NaN): sin envolvente
        var line = Vector3.Normalize(pts[i1] - pts[i0]);
        int i2 = Enumerable.Range(0, pts.Count).MaxBy(i => Vector3.Cross(pts[i] - pts[i0], line).Length());
        var normal = Vector3.Cross(pts[i1] - pts[i0], pts[i2] - pts[i0]);
        if (normal.LengthSquared() < eps * eps) return [];
        normal = Vector3.Normalize(normal);
        int i3 = Enumerable.Range(0, pts.Count).MaxBy(i => MathF.Abs(Vector3.Dot(pts[i] - pts[i0], normal)));
        if (MathF.Abs(Vector3.Dot(pts[i3] - pts[i0], normal)) < eps) return [];
        var faces = new List<(int A, int B, int C)>();
        var inner = (pts[i0] + pts[i1] + pts[i2] + pts[i3]) / 4;
        void Add(int a, int b, int c)
        {
            var n = Vector3.Cross(pts[b] - pts[a], pts[c] - pts[a]);
            faces.Add(Vector3.Dot(n, pts[a] - inner) >= 0 ? (a, b, c) : (a, c, b));
        }

        Add(i0, i1, i2);
        Add(i0, i1, i3);
        Add(i0, i2, i3);
        Add(i1, i2, i3);
        for (int p = 0; p < pts.Count; p++)
        {
            if (p == i0 || p == i1 || p == i2 || p == i3) continue;
            var visible = new List<int>();
            for (int f = 0; f < faces.Count; f++)
            {
                var (a, b, c) = faces[f];
                var n = Vector3.Normalize(Vector3.Cross(pts[b] - pts[a], pts[c] - pts[a]));
                if (Vector3.Dot(n, pts[p] - pts[a]) > eps) visible.Add(f);
            }
            if (visible.Count == 0) continue;
            var edges = new HashSet<(int, int)>();
            foreach (int f in visible)
            {
                var (a, b, c) = faces[f];
                edges.Add((a, b));
                edges.Add((b, c));
                edges.Add((c, a));
            }
            var horizon = edges.Where(e => !edges.Contains((e.Item2, e.Item1))).ToList();
            foreach (int f in visible.OrderByDescending(x => x)) faces.RemoveAt(f);
            foreach (var (u, v) in horizon) faces.Add((u, v, p));
        }

        return faces;
    }
}
