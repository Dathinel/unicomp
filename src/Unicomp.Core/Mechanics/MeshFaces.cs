// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Cad.Kernel;
using Unicomp.Core.Geometry;

namespace Unicomp.Core.Mechanics;

/// <summary>Una cara de una malla: sus triángulos y lo que es (plano con su normal, o cilindro con su eje y su radio), en mm y en el marco de la pieza.</summary>
public sealed record MeshFace(int Index, IReadOnlyList<int> Triangles, MateGeometry Kind, Point3d Origin, Point3d Direction, double Radius, double Area)
{
    /// <summary>Un trozo de una superficie de doble curvatura (esfera, toro) que no ajusta a plano ni a cilindro: no sirve de referencia.</summary>
    public bool Rough { get; init; }
}

/// <summary>
/// Caras de las mallas de las piezas que no tienen B-rep (láminas, perfiles, comerciales, importadas), para elegirlas con el ratón y
/// para las relaciones (C4): primero los trozos planos (vecinos que comparten arista con la normal de la semilla) y luego, entre trozos
/// a menos de 30°, los que forman un mismo cilindro (sus normales cortan el mismo eje a la misma distancia), ajustado por mínimos
/// cuadrados (el eje es el vector propio menor de Σ n·nᵀ). Un plano no se une a su redondeo ni una esfera pasa por cilindro. Las
/// piezas modeladas dan sus caras exactas desde el kernel.
/// </summary>
public static class MeshFaces
{
    private const double SmoothCos = 0.866; // 30°
    private const double PlanarCos = 0.9999;

    /// <summary>La cara de cada triángulo (desde 0) y las caras, de una malla del visor (metros).</summary>
    public static (int[] FaceOf, List<MeshFace> Faces) Segment(TriangleMesh mesh)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        int count = mesh.Indices.Count / 3;
        var p = new Point3d[mesh.Positions.Count];
        for (int i = 0; i < p.Length; i++) p[i] = new Point3d(mesh.Positions[i].X * 1000.0, mesh.Positions[i].Y * 1000.0, mesh.Positions[i].Z * 1000.0);
        var normals = new Point3d[count];
        var areas = new double[count];
        // Vértices por posición (las mallas de láminas e importadas son sopas de triángulos).
        var key = new Dictionary<(long, long, long), int>();
        var vertex = new int[p.Length];
        for (int i = 0; i < p.Length; i++)
        {
            var k = ((long)Math.Round(p[i].X * 1e4), (long)Math.Round(p[i].Y * 1e4), (long)Math.Round(p[i].Z * 1e4));
            if (!key.TryGetValue(k, out int v)) key[k] = v = key.Count;
            vertex[i] = v;
        }
        var edges = new Dictionary<(int, int), List<int>>();
        for (int t = 0; t < count; t++)
        {
            int a = (int)mesh.Indices[t * 3], b = (int)mesh.Indices[t * 3 + 1], c = (int)mesh.Indices[t * 3 + 2];
            var n = Vec.Cross(Vec.Sub(p[b], p[a]), Vec.Sub(p[c], p[a]));
            areas[t] = Vec.Length(n) / 2;
            normals[t] = Vec.Normalize(n);
            foreach (var (x, y) in new[] { (vertex[a], vertex[b]), (vertex[b], vertex[c]), (vertex[c], vertex[a]) })
            {
                var e = x < y ? (x, y) : (y, x);
                if (!edges.TryGetValue(e, out var list)) edges[e] = list = [];
                list.Add(t);
            }
        }
        IEnumerable<int> Neighbors(int t)
        {
            int a = vertex[(int)mesh.Indices[t * 3]], b = vertex[(int)mesh.Indices[t * 3 + 1]], c = vertex[(int)mesh.Indices[t * 3 + 2]];
            foreach (var (x, y) in new[] { (a, b), (b, c), (c, a) })
                foreach (int o in edges[x < y ? (x, y) : (y, x)])
                    if (o != t && areas[o] > 0) yield return o;
        }

        // 1) Trozos planos: triángulos vecinos con la normal de la semilla (una cara plana no se come el redondeo de al lado).
        var patchOf = Enumerable.Repeat(-1, count).ToArray();
        var patches = new List<(List<int> Tris, Point3d Normal, Point3d Centroid)>();
        for (int seed = 0; seed < count; seed++)
        {
            if (patchOf[seed] >= 0 || areas[seed] <= 0) continue;
            var tris = new List<int> { seed };
            patchOf[seed] = patches.Count;
            for (int k = 0; k < tris.Count; k++)
                foreach (int o in Neighbors(tris[k]))
                    if (patchOf[o] < 0 && Vec.Dot(normals[o], normals[seed]) > PlanarCos)
                    {
                        patchOf[o] = patches.Count;
                        tris.Add(o);
                    }
            double area = tris.Sum(t => areas[t]);
            var centroid = Vec.Scale(tris.Aggregate(default(Point3d), (s, t) => Vec.Add(s, Vec.Scale(Center(t), areas[t]))), 1 / Math.Max(area, 1e-300));
            patches.Add((tris, normals[seed], centroid));
        }

        // 2) Cilindros: trozos vecinos a menos de 30° cuyas normales cortan un mismo eje a la misma distancia (una esfera o un toro no
        //    encajan: sus trozos quedan sueltos y, si apenas forman un arco, se marcan para no usarlos como referencia).
        var faceOfPatch = Enumerable.Repeat(-1, patches.Count).ToArray();
        var faces = new List<MeshFace>();
        for (int seed = 0; seed < patches.Count; seed++)
        {
            if (faceOfPatch[seed] >= 0) continue;
            int id = faces.Count;
            var region = new List<int> { seed };
            faceOfPatch[seed] = id;
            Point3d dir = default, axisPoint = default;
            double radius = 0, side = 0;
            bool rough = false;
            for (int k = 0; k < region.Count; k++)
            {
                var near = region[k];
                foreach (int q in patches[near].Tris.SelectMany(Neighbors).Select(t => patchOf[t]).Distinct().ToList())
                {
                    if (faceOfPatch[q] >= 0 || Vec.Dot(patches[q].Normal, patches[near].Normal) < SmoothCos) continue;
                    var (nq, cq) = (patches[q].Normal, patches[q].Centroid);
                    if (region.Count == 1)
                    {
                        var (np, cp) = (patches[seed].Normal, patches[seed].Centroid);
                        var d = Vec.Cross(np, nq);
                        if (Vec.Length(d) < 1e-6) continue;
                        d = Vec.Normalize(d);
                        // Las rectas c + s·n de los dos trozos, en el plano normal al eje: se cortan en el eje.
                        var v = Vec.Cross(d, np);
                        var gap = Vec.Sub(cq, cp);
                        double nqv = Vec.Dot(nq, v);
                        double t = -Vec.Dot(gap, v) / nqv, s = Vec.Dot(gap, np) + t * Vec.Dot(nq, np);
                        if (Math.Sign(s) != Math.Sign(t) || Math.Abs(Math.Abs(s) - Math.Abs(t)) > 0.1 * Math.Max(Math.Abs(s), Math.Abs(t)) + 0.05) continue;
                        // Dos facetas de un cilindro miden de ancho la cuerda 2·r·sen(θ/2); un plano tangente al redondeo, mucho más.
                        double r0 = (Math.Abs(s) + Math.Abs(t)) / 2, chord = 2 * r0 * Math.Sin(Math.Acos(Math.Clamp(Vec.Dot(np, nq), -1, 1)) / 2);
                        if (!Chord(seed, d, chord) || !Chord(q, d, chord)) continue;
                        (dir, axisPoint, radius, side) = (d, Vec.Add(cp, Vec.Scale(np, s)), r0, Math.Sign(s));
                    }
                    else
                    {
                        if (Math.Abs(Vec.Dot(nq, dir)) > 0.02)
                        {
                            rough = true;
                            continue;
                        }
                        var toAxis = Vec.Sub(axisPoint, cq);
                        double s = Vec.Dot(toAxis, nq);
                        var miss = Vec.Sub(toAxis, Vec.Scale(nq, s));
                        miss = Vec.Sub(miss, Vec.Scale(dir, Vec.Dot(miss, dir)));
                        double tol = 0.1 * radius + 0.05;
                        if (Math.Sign(s) != side || Math.Abs(Math.Abs(s) - radius) > tol || Vec.Length(miss) > tol) continue;
                        if (!Chord(q, dir, 2 * radius * Math.Sin(Math.Acos(Math.Clamp(Vec.Dot(nq, patches[near].Normal), -1, 1)) / 2))) continue;
                    }
                    faceOfPatch[q] = id;
                    region.Add(q);
                }
            }
            var all = region.SelectMany(r => patches[r].Tris).ToList();
            faces.Add(Fit(id, all, mesh, p, normals, areas, curved: region.Count > 1) with { Rough = rough && region.Count <= 2 });
        }
        var faceOf = new int[count];
        for (int t = 0; t < count; t++) faceOf[t] = patchOf[t] < 0 ? -1 : faceOfPatch[patchOf[t]];
        return (faceOf, faces);

        // ¿Mide el trozo de ancho (a través del eje) lo que una faceta de ese cilindro? Con holgura: las teselaciones no son exactas.
        bool Chord(int patch, Point3d axis, double chord)
        {
            var tangent = Vec.Normalize(Vec.Cross(axis, patches[patch].Normal));
            double lo = double.MaxValue, hi = double.MinValue;
            foreach (int t in patches[patch].Tris)
                for (int c = 0; c < 3; c++)
                {
                    double x = Vec.Dot(p[(int)mesh.Indices[t * 3 + c]], tangent);
                    (lo, hi) = (Math.Min(lo, x), Math.Max(hi, x));
                }
            return hi - lo <= 1.3 * chord + 0.05;
        }

        Point3d Center(int t) => Vec.Scale(Vec.Add(Vec.Add(p[(int)mesh.Indices[t * 3]], p[(int)mesh.Indices[t * 3 + 1]]), p[(int)mesh.Indices[t * 3 + 2]]), 1.0 / 3);
    }

    private static MeshFace Fit(int id, List<int> tris, TriangleMesh mesh, Point3d[] p, Point3d[] normals, double[] areas, bool curved)
    {
        double area = 0;
        var centroid = default(Point3d);
        var mean = default(Point3d);
        var m = new double[3, 3];
        foreach (int t in tris)
        {
            var c = Vec.Scale(Vec.Add(Vec.Add(p[(int)mesh.Indices[t * 3]], p[(int)mesh.Indices[t * 3 + 1]]), p[(int)mesh.Indices[t * 3 + 2]]), 1.0 / 3);
            centroid = Vec.Add(centroid, Vec.Scale(c, areas[t]));
            mean = Vec.Add(mean, Vec.Scale(normals[t], areas[t]));
            area += areas[t];
            var n = normals[t];
            double[] v = [n.X, n.Y, n.Z];
            for (int i = 0; i < 3; i++) for (int j = 0; j < 3; j++) m[i, j] += areas[t] * v[i] * v[j];
        }
        centroid = Vec.Scale(centroid, 1 / Math.Max(area, 1e-300));
        var normal = Vec.Normalize(mean);
        if (!curved) return new MeshFace(id, tris, MateGeometry.Plane, centroid, normal, 0, area);

        // Cilindro: el eje es el vector propio de menor valor de Σ n·nᵀ (las normales no tienen componente a lo largo del eje).
        var axis = Smallest(m);
        var (center, radius) = FitCircle(tris, mesh, p, normals, axis);
        // El origen del eje a la altura del centroide de la cara.
        return new MeshFace(id, tris, MateGeometry.Axis, Vec.Add(center, Vec.Scale(axis, Vec.Dot(centroid, axis))), axis, radius, area);
    }

    /// <summary>
    /// Centro (en el plano normal al eje, sin componente a lo largo de él) y radio por mínimos cuadrados: el centro de cada triángulo
    /// es c = O + r·n. Un agujero tiene las normales hacia dentro y da r negativo: se devuelve su valor absoluto.
    /// </summary>
    private static (Point3d Center, double Radius) FitCircle(List<int> tris, TriangleMesh mesh, Point3d[] p, Point3d[] normals, Point3d axis)
    {
        var u = AssemblySolver.Perpendicular(axis);
        var v = Vec.Cross(axis, u);
        double k = 0, sc0 = 0, sc1 = 0, sn0 = 0, sn1 = 0, snn = 0, scn = 0;
        foreach (int t in tris)
        {
            var c = Vec.Scale(Vec.Add(Vec.Add(p[(int)mesh.Indices[t * 3]], p[(int)mesh.Indices[t * 3 + 1]]), p[(int)mesh.Indices[t * 3 + 2]]), 1.0 / 3);
            double cx = Vec.Dot(c, u), cy = Vec.Dot(c, v), nx = Vec.Dot(normals[t], u), ny = Vec.Dot(normals[t], v);
            sc0 += cx; sc1 += cy; sn0 += nx; sn1 += ny; snn += nx * nx + ny * ny; scn += cx * nx + cy * ny;
            k++;
        }
        // O = (Σc − r·Σn)/k; la derivada en r de Σ|c − r·n − O|² da r·(Σ|n|² − |Σn|²/k) = Σc·n − Σc·Σn/k.
        double den = snn - (sn0 * sn0 + sn1 * sn1) / k;
        double r = den < 1e-12 ? 0 : (scn - (sc0 * sn0 + sc1 * sn1) / k) / den;
        double ox = (sc0 - r * sn0) / k, oy = (sc1 - r * sn1) / k;
        return (Vec.Add(Vec.Scale(u, ox), Vec.Scale(v, oy)), Math.Abs(r));
    }

    /// <summary>El vector propio del menor valor propio de una matriz simétrica 3 × 3 (Jacobi).</summary>
    private static Point3d Smallest(double[,] m)
    {
        var (values, vectors) = AssemblySolver.Eigen(m);
        int min = values[0] <= values[1] && values[0] <= values[2] ? 0 : values[1] <= values[2] ? 1 : 2;
        return Vec.Normalize(new Point3d(vectors[0, min], vectors[1, min], vectors[2, min]));
    }

    /// <summary>La referencia de relación de una cara (en el marco de la pieza), con su número para rehacerla (<see cref="MateRefresh"/>); null si la cara no ajusta.</summary>
    public static MateRef? Ref(string partId, MeshFace face)
    {
        ArgumentNullException.ThrowIfNull(face);
        if (face.Rough) return null;
        return new MateRef(partId, face.Kind, face.Origin, face.Direction) { Radius = face.Radius, Face = $"cara {face.Index + 1}", MeshFace = face.Index + 1 };
    }
}
