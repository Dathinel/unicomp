// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Numerics;
using Unicomp.Core.Cad.Kernel;

namespace Unicomp.Core.Meshes;

/// <summary>Datos editables de detalle, serializados junto a la pieza CAD (sin hornear la pila).</summary>
public sealed class MeshDetail
{
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<SolidMesh, SolidMesh> _combined = new();
    public float[] Positions { get; set; } = [];
    public int[][] Faces { get; set; } = [];
    public bool SmoothNormals { get; set; }
    public List<MeshModifierData> Modifiers { get; set; } = [];

    public static MeshDetail FromMesh(EditMesh mesh)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        return new() { Positions = mesh.Vertices.SelectMany(p => new[] { p.X, p.Y, p.Z }).ToArray(), Faces = mesh.Faces.Select(f => f.ToArray()).ToArray(), SmoothNormals = mesh.SmoothNormals };
    }

    public EditMesh BaseMesh()
    {
        if (Positions is null || Faces is null || Modifiers is null || Faces.Contains(null!) || Modifiers.Contains(null!)
            || Positions.Length % 3 != 0 || Modifiers.Count > 64)
            throw new InvalidDataException("Datos de malla incompletos o pila demasiado larga.");
        return new(Enumerable.Range(0, Positions.Length / 3).Select(i => new Vector3(Positions[i * 3], Positions[i * 3 + 1], Positions[i * 3 + 2])), Faces, SmoothNormals);
    }

    public EditMesh Evaluate()
    {
        var pipeline = new MeshPipeline(BaseMesh());
        pipeline.Modifiers.AddRange(Modifiers.Select(m => new MeshModifier(m.Kind, m.Amount, m.Count, m.Enabled) { Operand = m.Operand?.Evaluate() }));
        return pipeline.Evaluate();
    }

    public MeshDetail Copy() => new() { Positions = Positions.ToArray(), Faces = Faces.Select(f => f.ToArray()).ToArray(), SmoothNormals = SmoothNormals,
        Modifiers = Modifiers.Select(m => m with { Operand = m.Operand?.Copy() }).ToList() };

    public SolidMesh Combine(SolidMesh body)
    {
        ArgumentNullException.ThrowIfNull(body);
        return _combined.GetValue(body, CombineCore);
    }

    private SolidMesh CombineCore(SolidMesh body)
    {
        var detail = Evaluate().Triangulate();
        int faceOffset = body.TriangleFaces.DefaultIfEmpty().Max();
        return new([.. body.Positions, .. detail.Positions], [.. body.Normals, .. detail.Normals],
            [.. body.Indices, .. detail.Indices.Select(i => i + body.VertexCount)],
            [.. body.TriangleFaces, .. detail.TriangleFaces.Select(f => f + faceOffset)]);
    }
}

public sealed record MeshModifierData(MeshModifierKind Kind, float Amount = 1, int Count = 2, bool Enabled = true)
{
    public MeshDetail? Operand { get; init; }
}
