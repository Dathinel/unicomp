// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Runtime.InteropServices;

namespace Unicomp.Core.Cad.Kernel;

/// <summary>Estado de una malla de Manifold (ManifoldError).</summary>
public enum MeshStatus
{
    Ok = 0,
    NonFiniteVertex = 1,
    NotManifold = 2,
    VertexIndexOutOfBounds = 3,
    PropertiesWrongLength = 4,
    MissingPositionProperties = 5,
    MergeVectorsDifferentLength = 6,
    MergeIndexOutOfBounds = 7,
    TransformWrongLength = 8,
    RunIndexWrongLength = 9,
    FaceIdWrongLength = 10,
    InvalidConstruction = 11,
    ResultTooLarge = 12,
    InvalidTangents = 13,
    Cancelled = 14,
}

/// <summary>
/// Un sólido de malla estanca de Manifold (diseno-cad.md decisión 2): para STL, 3MF y OBJ importados. Las booleanas siempre dan una malla estanca.
/// </summary>
public sealed class MeshSolid : SafeHandle
{
    public MeshSolid() : base(0, ownsHandle: true) { }

    public override bool IsInvalid => handle == 0;

    protected override bool ReleaseHandle()
    {
        ManifoldNative.DeleteManifold(handle);
        return true;
    }

    /// <summary>Comprueba que manifoldc.dll se puede cargar; null si sí, o el motivo en español.</summary>
    public static string? Availability() => NativeLibraries.Ensure(NativeLibraries.Manifold);

    /// <summary>
    /// Malla desde triángulos sueltos (3 floats por vértice; como sale de un STL). Funde los vértices que coinciden (la «reparación» de Manifold)
    /// antes de construirla. Si no queda estanca, <see cref="Status"/> lo dice.
    /// </summary>
    public static MeshSolid FromTriangles(ReadOnlySpan<float> positions, ReadOnlySpan<uint> triangles)
    {
        if (positions.Length % 3 != 0 || triangles.Length % 3 != 0) throw new ArgumentException("Las posiciones y los triángulos van de 3 en 3.");
        if (Availability() is { } reason) throw new KernelException(KernelStatus.NotAvailable, reason, "");
        nint mesh = ManifoldNative.MeshGL(ManifoldNative.AllocMeshGL(), positions, (nuint)(positions.Length / 3), 3, triangles, (nuint)(triangles.Length / 3));
        nint merged = 0;
        try
        {
            merged = ManifoldNative.MeshGLMerge(ManifoldNative.AllocMeshGL(), mesh);
            return Wrap(ManifoldNative.OfMeshGL(ManifoldNative.AllocManifold(), merged));
        }
        finally
        {
            ManifoldNative.DeleteMeshGL(mesh);
            if (merged != 0) ManifoldNative.DeleteMeshGL(merged);
        }
    }

    public MeshStatus Status => (MeshStatus)Call(ManifoldNative.Status);
    public bool IsEmpty => Call(ManifoldNative.IsEmpty) != 0;
    public int Genus => Call(ManifoldNative.Genus);
    public double Volume => Call(ManifoldNative.Volume);
    public double SurfaceArea => Call(ManifoldNative.SurfaceArea);
    public int TriangleCount => (int)Call(ManifoldNative.NumTri);

    public MeshSolid Union(MeshSolid other) => Binary(other, ManifoldNative.Union);
    public MeshSolid Difference(MeshSolid other) => Binary(other, ManifoldNative.Difference);
    public MeshSolid Intersection(MeshSolid other) => Binary(other, ManifoldNative.Intersection);

    public MeshSolid Simplify(double tolerance)
    {
        if (!double.IsFinite(tolerance) || tolerance < 0) throw new ArgumentOutOfRangeException(nameof(tolerance));
        bool added = false;
        try
        {
            DangerousAddRef(ref added);
            return Wrap(ManifoldNative.Simplify(ManifoldNative.AllocManifold(), handle, tolerance));
        }
        finally
        {
            if (added) DangerousRelease();
        }
    }

    public MeshSolid Translate(double x, double y, double z)
    {
        bool added = false;
        try
        {
            DangerousAddRef(ref added);
            return Wrap(ManifoldNative.Translate(ManifoldNative.AllocManifold(), handle, x, y, z));
        }
        finally
        {
            if (added) DangerousRelease();
        }
    }

    /// <summary>Vértices compartidos (3 floats cada uno) y triángulos (3 índices cada uno) de la malla.</summary>
    public (float[] Positions, uint[] Triangles) ToTriangles()
    {
        bool added = false;
        nint mesh = 0;
        try
        {
            DangerousAddRef(ref added);
            mesh = ManifoldNative.GetMeshGL(ManifoldNative.AllocMeshGL(), handle);
            int props = (int)ManifoldNative.MeshNumProp(mesh);
            int verts = (int)ManifoldNative.MeshNumVert(mesh);
            int tris = (int)ManifoldNative.MeshNumTri(mesh);
            float[] all = new float[verts * props];
            uint[] triangles = new uint[tris * 3];
            ManifoldNative.MeshVertProperties(all, mesh);
            ManifoldNative.MeshTriVerts(triangles, mesh);
            float[] positions = new float[verts * 3];
            for (int v = 0; v < verts; v++) all.AsSpan(v * props, 3).CopyTo(positions.AsSpan(v * 3));
            return (positions, triangles);
        }
        finally
        {
            if (mesh != 0) ManifoldNative.DeleteMeshGL(mesh);
            if (added) DangerousRelease();
        }
    }

    private T Call<T>(Func<nint, T> query)
    {
        bool added = false;
        try
        {
            DangerousAddRef(ref added);
            return query(handle);
        }
        finally
        {
            if (added) DangerousRelease();
        }
    }

    private MeshSolid Binary(MeshSolid other, Func<nint, nint, nint, nint> op)
    {
        ArgumentNullException.ThrowIfNull(other);
        bool a = false, b = false;
        try
        {
            DangerousAddRef(ref a);
            other.DangerousAddRef(ref b);
            return Wrap(op(ManifoldNative.AllocManifold(), handle, other.handle));
        }
        finally
        {
            if (b) other.DangerousRelease();
            if (a) DangerousRelease();
        }
    }

    private static MeshSolid Wrap(nint manifold)
    {
        var solid = new MeshSolid();
        solid.SetHandle(manifold);
        return solid;
    }
}
