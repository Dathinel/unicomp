// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Numerics;
using Vec3 = System.Numerics.Vector3;

namespace Unicomp.Core.Geometry;

/// <summary>Triángulos de un modelo ya en el mundo, con el color base de su material: lo que la GPU pinta de una vez.</summary>
public sealed class TriangleMesh
{
    public TriangleMesh(IReadOnlyList<Vec3> positions, IReadOnlyList<Vec3> normals, IReadOnlyList<Vector4> colors, IReadOnlyList<uint> indices)
    {
        Positions = positions;
        Normals = normals;
        Colors = colors;
        Indices = indices;
        foreach (var p in positions)
        {
            Min = Vec3.Min(Min, p);
            Max = Vec3.Max(Max, p);
        }
    }

    public IReadOnlyList<Vec3> Positions { get; }
    public IReadOnlyList<Vec3> Normals { get; }
    public IReadOnlyList<Vector4> Colors { get; }
    public IReadOnlyList<uint> Indices { get; }
    public Meshes.PbrSurface? Surface { get; set; }
    public IReadOnlyList<System.Numerics.Vector2>? TextureCoordinates { get; init; }
    public Vec3 Min { get; } = new(float.MaxValue);
    public Vec3 Max { get; } = new(float.MinValue);

    /// <summary>Aplana la jerarquía de nodos (TRS acumulado) de un GLB. Las texturas se ignoran: solo el color base.</summary>
    /// <summary>Todo el modelo o, con <paramref name="includeNode"/>, solo las mallas de los nodos que pasan el filtro por nombre (las bandas de una resistencia); los hijos se recorren igual.</summary>
    public static TriangleMesh FromGlb(GlbModel model, Func<string, bool>? includeNode = null)
    {
        var b = new Builder(model, includeNode);
        foreach (int root in model.RootNodes) b.AddNode(root, Matrix4x4.Identity);
        return new TriangleMesh(b.Positions, b.Normals, b.Colors, b.Indices)
        { TextureCoordinates = b.Uvs };
    }

    /// <summary>Una sola malla con todas las piezas, cada una desplazada por su <c>Offset</c> (en metros).</summary>
    public static TriangleMesh Combine(IReadOnlyList<(TriangleMesh Mesh, Vec3 Offset)> parts)
    {
        var positions = new List<Vec3>();
        var normals = new List<Vec3>();
        var colors = new List<Vector4>();
        var indices = new List<uint>();
        foreach (var (mesh, offset) in parts)
        {
            uint first = (uint)positions.Count;
            foreach (var p in mesh.Positions) positions.Add(p + offset);
            normals.AddRange(mesh.Normals);
            colors.AddRange(mesh.Colors);
            foreach (uint i in mesh.Indices) indices.Add(first + i);
        }
        return new TriangleMesh(positions, normals, colors, indices);
    }

    private sealed class Builder(GlbModel model, Func<string, bool>? includeNode)
    {
        public readonly List<Vec3> Positions = [];
        public readonly List<Vec3> Normals = [];
        public readonly List<Vector4> Colors = [];
        public readonly List<uint> Indices = [];
        public readonly List<System.Numerics.Vector2> Uvs = [];

        public void AddNode(int index, Matrix4x4 parent)
        {
            var node = model.Nodes[index];
            var r = node.Rotation;
            var world = Matrix4x4.CreateScale(node.Scale.X, node.Scale.Y, node.Scale.Z)
                * Matrix4x4.CreateFromQuaternion(new Quaternion(r[0], r[1], r[2], r[3]))
                * Matrix4x4.CreateTranslation(node.Translation.X, node.Translation.Y, node.Translation.Z)
                * parent;
            if (node.Mesh >= 0 && (includeNode?.Invoke(node.Name) ?? true))
                foreach (var p in model.Meshes[node.Mesh].Primitives) AddPrimitive(p, world);
            foreach (int child in node.Children) AddNode(child, world);
        }

        private void AddPrimitive(GlbPrimitive p, Matrix4x4 world)
        {
            uint first = (uint)Positions.Count;
            IReadOnlyList<float> c = p.Material >= 0 ? model.Materials[p.Material].BaseColor : [0.6f, 0.6f, 0.6f, 1f];
            var color = new Vector4(c[0], c[1], c[2], c.Count > 3 ? c[3] : 1f);
            var pos = p.Positions.Span;
            var nor = p.Normals.Span;
            for (int i = 0; i < pos.Length; i++)
            {
                Positions.Add(Vec3.Transform(new Vec3(pos[i].X, pos[i].Y, pos[i].Z), world));
                var n = i < nor.Length ? new Vec3(nor[i].X, nor[i].Y, nor[i].Z) : Vec3.UnitY;
                Normals.Add(Vec3.Normalize(Vec3.TransformNormal(n, world)));
                Colors.Add(color);
                var uv = p.TexCoords.Span;
                Uvs.Add(uv.Length >= i * 2 + 2 ? new System.Numerics.Vector2(uv[i * 2], uv[i * 2 + 1]) : default);
            }
            if (p.Indices.IsEmpty)
                for (int i = 0; i < pos.Length; i++) Indices.Add(first + (uint)i);
            else
                foreach (uint i in p.Indices.Span) Indices.Add(first + i);
        }
    }
}
