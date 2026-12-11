// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Numerics;
using Unicomp.Core.Fabrication;
using Unicomp.Core.Geometry;
using Vec3 = System.Numerics.Vector3;

namespace Unicomp.Core.Mechanics;

/// <summary>
/// Mallas de las piezas mecánicas para el 3D (en metros, como el resto de la escena): la lámina es su perfil extruido T (contorno exterior
/// y agujeros, con los arcos en tramos de 5°) en +z de su marco, el perfil es CommercialMesh.Profile y el comercial, su malla de
/// comerciales.json. <see cref="World"/> pone cada una en el ensamble con su Pose (mm, y hacia arriba).
/// </summary>
public static class MechanicsMesh
{
    private static readonly Vector4 Mdf = new(0.72f, 0.56f, 0.38f, 1);
    private static readonly Vector4 Cardboard = new(0.80f, 0.67f, 0.48f, 1);
    private static readonly Vector4 Paper = new(0.93f, 0.93f, 0.9f, 1);
    private static readonly Vector4 Bought = new(0.96f, 0.96f, 0.96f, 1);
    private static readonly Vector4 Pla = new(0.93f, 0.91f, 0.84f, 1);
    private static readonly Vector4 Petg = new(0.55f, 0.75f, 0.85f, 1);
    private static readonly Vector4 Abs = new(0.35f, 0.35f, 0.38f, 1);

    /// <summary>El color con que se pinta (y va al 3MF) una pieza de ese material.</summary>
    public static Vector4 ColorOf(string? materialId) => materialId switch
    {
        "pla-fdm" => Pla,
        "petg-fdm" => Petg,
        "abs-fdm" => Abs,
        "mdf" or "triplex" => Mdf,
        "carton-corrugado-c" or "carton-paja" => Cardboard,
        "cartulina" => Paper,
        _ => Bought,
    };

    /// <summary>«#EDE8D6»: el color de <see cref="ColorOf"/> en hexadecimal.</summary>
    public static string HexOf(string? materialId)
    {
        var c = ColorOf(materialId);
        return string.Create(System.Globalization.CultureInfo.InvariantCulture, $"#{(int)Math.Round(c.X * 255):X2}{(int)Math.Round(c.Y * 255):X2}{(int)Math.Round(c.Z * 255):X2}");
    }

    /// <summary>La malla importada (mm, vértices compartidos) como triángulos sueltos con normal plana, en metros.</summary>
    public static TriangleMesh FromPartMesh(PartMesh mesh, Vector4 color)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        // La misma malla y el mismo color dan la misma instancia: la escena no se rehace y el 3D no vuelve a subirla a la GPU en cada cambio.
        var byColor = SceneMeshes.GetOrCreateValue(mesh);
        return byColor.GetOrAdd(color, c => Triangulate(mesh, c));
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<PartMesh, System.Collections.Concurrent.ConcurrentDictionary<Vector4, TriangleMesh>> SceneMeshes = new();

    private static TriangleMesh Triangulate(PartMesh mesh, Vector4 color)
    {
        var positions = new List<Vec3>(mesh.Triangles.Length);
        var normals = new List<Vec3>(mesh.Triangles.Length);
        for (int t = 0; t < mesh.Triangles.Length; t += 3)
        {
            Vec3 a = mesh.Vertex((int)mesh.Triangles[t]), b = mesh.Vertex((int)mesh.Triangles[t + 1]), c = mesh.Vertex((int)mesh.Triangles[t + 2]);
            var n = Vec3.Cross(b - a, c - a);
            if (n.LengthSquared() < 1e-20f) continue;
            n = Vec3.Normalize(n);
            positions.AddRange([a * 0.001f, b * 0.001f, c * 0.001f]);
            normals.AddRange([n, n, n]);
        }

        var indices = Enumerable.Range(0, positions.Count).Select(i => (uint)i).ToList();
        return new TriangleMesh(positions, normals, Enumerable.Repeat(color, positions.Count).ToList(), indices);
    }

    /// <summary>La malla de la pieza, o null si no tiene geometría (un comprado sin perfil).</summary>
    public static TriangleMesh? Build(MechPart part, MechanicsModel model, CommercialLibrary commercials)
    {
        ArgumentNullException.ThrowIfNull(part);
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(commercials);
        switch (part.Kind)
        {
            case PartKind.Sheet when part.Profile is { } profile:
            {
                var d = profile.Evaluate(StrengthChecks.Variables(model, part));
                double t = StrengthChecks.RealThickness(model, part);
                var color = part.MaterialId switch
                {
                    "mdf" or "triplex" => Mdf,
                    "carton-corrugado-c" or "carton-paja" => Cardboard,
                    "cartulina" => Paper,
                    _ => Bought,
                };
                return Extrude(d, t, color);
            }

            case PartKind.Stock when part.Section is { Shape: SectionShape.Rect or SectionShape.RectTube } r:
                return CommercialMesh.RectProfile(r.B, r.H, r.Shape == SectionShape.RectTube ? r.Wall : 0, part.Length, part.MaterialId ?? "");
            case PartKind.Stock when part.Section is { } s:
                return CommercialMesh.Profile(new StockProfile(part.Id, part.Name, s.Shape == SectionShape.Rod ? ProfileShape.Rod : ProfileShape.Tube, s.D, s.Wall, part.MaterialId ?? ""), part.Length);
            case PartKind.Stock or PartKind.Commercial when part.DefinitionId is { } id:
                return CommercialMesh.Build(commercials, id, part.Length);
            case PartKind.Imported when model.MeshOf(part) is { } mesh:
                return FromPartMesh(mesh, part.MaterialId is "pla-fdm" or "petg-fdm" or "abs-fdm" ? ColorOf(part.MaterialId) : Bought);
            default:
                return null;
        }
    }

    /// <summary>Matriz de mundo (metros) de la Pose.</summary>
    public static Matrix4x4 World(Pose pose)
    {
        var q = new Quaternion(pose.Qx, pose.Qy, pose.Qz, pose.Qw);
        if (q.LengthSquared() < 1e-12f) q = Quaternion.Identity;
        return Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(q)) * Matrix4x4.CreateTranslation(pose.Position.X * 0.001f, pose.Position.Y * 0.001f, pose.Position.Z * 0.001f);
    }

    /// <summary>Pose en (x, y, z) mm con los giros dados (grados alrededor de cada eje, en orden) (para escribir Poses a mano).</summary>
    public static Pose PoseOf(double x, double y, double z, params (Vec3 Axis, double Degrees)[] turns)
    {
        ArgumentNullException.ThrowIfNull(turns);
        var q = Quaternion.Identity;
        foreach (var (axis, deg) in turns) q = Quaternion.Concatenate(q, Quaternion.CreateFromAxisAngle(Vec3.Normalize(axis), (float)(deg * Math.PI / 180)));
        return new Pose(new Geometry.Vector3((float)x, (float)y, (float)z), q.X, q.Y, q.Z, q.W);
    }

    /// <summary>Extrusión de los contornos de corte cerrados (exteriores y agujeros por inclusión) entre z = 0 y z = t mm.</summary>
    public static TriangleMesh Extrude(Drawing2D d, double t, Vector4 color)
    {
        ArgumentNullException.ThrowIfNull(d);
        var loops = d.Polylines.Where(p => p.Layer == Layer.Cut && p.Closed).Select(p => Geometry2D.Flatten(p, Math.PI / 36))
            .Concat(d.Circles.Where(c => c.Layer == Layer.Cut).Select(c => Geometry2D.Flatten(Geometry2D.CircleAsPolyline(c), Math.PI / 18)))
            .Select(Ccw).Select(Simplify).Where(l => l.Count >= 3).ToList();
        var positions = new List<Vec3>();
        var normals = new List<Vec3>();
        void Tri(Vec3 a, Vec3 b, Vec3 c)
        {
            var n = Vec3.Cross(b - a, c - a);
            if (n.LengthSquared() < 1e-14f) return;
            n = Vec3.Normalize(n);
            positions.AddRange([a * 0.001f, b * 0.001f, c * 0.001f]);
            normals.AddRange([n, n, n]);
        }

        Vec3 P(Pt p, double z) => new((float)p.X, (float)p.Y, (float)z);
        for (int i = 0; i < loops.Count; i++)
        {
            int depth = loops.Count(o => !ReferenceEquals(o, loops[i]) && Geometry2D.Contains(o, loops[i][0]));
            if (depth % 2 != 0) continue;
            var holes = loops.Where(h => !ReferenceEquals(h, loops[i]) && Geometry2D.Contains(loops[i], h[0])
                && loops.Count(o => !ReferenceEquals(o, h) && Geometry2D.Contains(o, h[0])) == depth + 1).ToList();
            var tris = Triangulate(loops[i], holes);
            foreach (var (a, b, c) in tris)
            {
                Tri(P(a, t), P(b, t), P(c, t));
                Tri(P(a, 0), P(c, 0), P(b, 0));
            }

            foreach (var loop in holes.Select(h => h.AsEnumerable().Reverse().ToList()).Prepend(loops[i]))
                for (int k = 0; k < loop.Count; k++)
                {
                    Pt a = loop[k], b = loop[(k + 1) % loop.Count];
                    Tri(P(a, 0), P(b, 0), P(b, t));
                    Tri(P(a, 0), P(b, t), P(a, t));
                }
        }

        var indices = Enumerable.Range(0, positions.Count).Select(i => (uint)i).ToList();
        return new TriangleMesh(positions, normals, Enumerable.Repeat(color, positions.Count).ToList(), indices);
    }

    /// <summary>
    /// Sin puntos repetidos ni alineados (las pestañas dejan muchos en un mismo canto): el recorte de orejas no encuentra oreja en
    /// un vértice llano, lo saltaba y la tapa quedaba con una grieta respecto a los costados (malla no estanca, sin volumen para C4.4).
    /// </summary>
    private static List<Pt> Simplify(List<Pt> loop)
    {
        var pts = new List<Pt>(loop);
        bool changed = true;
        while (changed && pts.Count > 3)
        {
            changed = false;
            for (int i = 0; i < pts.Count && pts.Count > 3; i++)
            {
                Pt a = pts[(i - 1 + pts.Count) % pts.Count], b = pts[i], c = pts[(i + 1) % pts.Count];
                double ab = (b - a).Length, bc = (c - b).Length;
                if (ab < 1e-9 || Math.Abs(Pt.Cross(b - a, c - b)) <= 1e-9 * ab * bc && Pt.Dot(b - a, c - b) > 0)
                {
                    pts.RemoveAt(i);
                    changed = true;
                    i--;
                }
            }
        }
        return pts;
    }

    private static List<Pt> Ccw(List<Pt> loop)
    {
        double a = 0;
        for (int i = 0; i < loop.Count; i++) a += Pt.Cross(loop[i], loop[(i + 1) % loop.Count]);
        if (a < 0) loop.Reverse();
        return loop;
    }

    /// <summary>Recorte de orejas con los agujeros unidos al contorno por un puente (de su punto más a la derecha a un vértice visible).</summary>
    public static List<(Pt A, Pt B, Pt C)> Triangulate(List<Pt> outer, IReadOnlyList<List<Pt>> holes)
    {
        ArgumentNullException.ThrowIfNull(outer);
        ArgumentNullException.ThrowIfNull(holes);
        var poly = new List<Pt>(outer);
        foreach (var hole in holes.Select(h => h.AsEnumerable().Reverse().ToList()).OrderByDescending(h => h.Max(p => p.X)))
        {
            int hi = hole.IndexOf(hole.MaxBy(p => p.X));
            var m = hole[hi];
            // El vértice del contorno más cercano a la derecha cuyo segmento no corta nada.
            int best = -1;
            double bestD = double.MaxValue;
            for (int i = 0; i < poly.Count; i++)
            {
                double dd = (poly[i] - m).Length;
                if (dd >= bestD || Crosses(poly, m, poly[i]) || Crosses(hole, m, poly[i])) continue;
                best = i;
                bestD = dd;
            }

            if (best < 0) best = poly.IndexOf(poly.MinBy(p => (p - m).Length));
            var merged = new List<Pt>(poly.Count + hole.Count + 2);
            merged.AddRange(poly.Take(best + 1));
            for (int k = 0; k <= hole.Count; k++) merged.Add(hole[(hi + k) % hole.Count]);
            merged.AddRange(poly.Skip(best));
            poly = merged;
        }

        var result = new List<(Pt, Pt, Pt)>();
        var idx = Enumerable.Range(0, poly.Count).ToList();
        int guard = 0;
        while (idx.Count > 3 && guard++ < 100_000)
        {
            bool cut = false;
            for (int i = 0; i < idx.Count; i++)
            {
                Pt a = poly[idx[(i - 1 + idx.Count) % idx.Count]], b = poly[idx[i]], c = poly[idx[(i + 1) % idx.Count]];
                if (Pt.Cross(b - a, c - b) <= 1e-12) continue;
                bool inside = false;
                for (int k = 0; k < idx.Count && !inside; k++)
                {
                    var p = poly[idx[k]];
                    if (p == a || p == b || p == c) continue;
                    // Un vértice sobre la diagonal nueva a–c también la bloquea: si no, queda una unión en T (malla no estanca).
                    inside = Pt.Cross(b - a, p - a) > 0 && Pt.Cross(c - b, p - b) > 0 && Pt.Cross(a - c, p - c) >= -1e-9;
                }

                if (inside) continue;
                result.Add((a, b, c));
                idx.RemoveAt(i);
                cut = true;
                break;
            }

            // Sin oreja (vértices colineales o un puente degenerado): se quita el más plano y se sigue.
            if (!cut) idx.RemoveAt(0);
        }

        if (idx.Count == 3) result.Add((poly[idx[0]], poly[idx[1]], poly[idx[2]]));
        return result;
    }

    private static bool Crosses(List<Pt> loop, Pt p, Pt q)
    {
        for (int i = 0; i < loop.Count; i++)
        {
            Pt a = loop[i], b = loop[(i + 1) % loop.Count];
            if (a == p || b == p || a == q || b == q) continue;
            double d1 = Pt.Cross(q - p, a - p), d2 = Pt.Cross(q - p, b - p), d3 = Pt.Cross(b - a, p - a), d4 = Pt.Cross(b - a, q - a);
            if (d1 * d2 < 0 && d3 * d4 < 0) return true;
        }

        return false;
    }
}
