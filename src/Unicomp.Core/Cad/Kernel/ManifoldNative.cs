// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Runtime.InteropServices;

namespace Unicomp.Core.Cad.Kernel;

/// <summary>Lo que se usa de manifoldc.dll (Manifold 3.5.5, bindings/c/include/manifold/manifoldc.h). Cada objeto se reserva con alloc y se construye en esa memoria.</summary>
internal static partial class ManifoldNative
{
    private const string Lib = NativeLibraries.Manifold;

    [LibraryImport(Lib, EntryPoint = "manifold_alloc_meshgl")] internal static partial nint AllocMeshGL();
    [LibraryImport(Lib, EntryPoint = "manifold_alloc_manifold")] internal static partial nint AllocManifold();
    [LibraryImport(Lib, EntryPoint = "manifold_meshgl")] internal static partial nint MeshGL(nint mem, ReadOnlySpan<float> vertProps, nuint nVerts, nuint nProps, ReadOnlySpan<uint> triVerts, nuint nTris);
    [LibraryImport(Lib, EntryPoint = "manifold_meshgl_merge")] internal static partial nint MeshGLMerge(nint mem, nint mesh);
    [LibraryImport(Lib, EntryPoint = "manifold_of_meshgl")] internal static partial nint OfMeshGL(nint mem, nint mesh);
    [LibraryImport(Lib, EntryPoint = "manifold_get_meshgl")] internal static partial nint GetMeshGL(nint mem, nint manifold);
    [LibraryImport(Lib, EntryPoint = "manifold_union")] internal static partial nint Union(nint mem, nint a, nint b);
    [LibraryImport(Lib, EntryPoint = "manifold_difference")] internal static partial nint Difference(nint mem, nint a, nint b);
    [LibraryImport(Lib, EntryPoint = "manifold_intersection")] internal static partial nint Intersection(nint mem, nint a, nint b);
    [LibraryImport(Lib, EntryPoint = "manifold_simplify")] internal static partial nint Simplify(nint mem, nint m, double tolerance);
    [LibraryImport(Lib, EntryPoint = "manifold_translate")] internal static partial nint Translate(nint mem, nint m, double x, double y, double z);
    [LibraryImport(Lib, EntryPoint = "manifold_status")] internal static partial int Status(nint m);
    [LibraryImport(Lib, EntryPoint = "manifold_is_empty")] internal static partial int IsEmpty(nint m);
    [LibraryImport(Lib, EntryPoint = "manifold_genus")] internal static partial int Genus(nint m);
    [LibraryImport(Lib, EntryPoint = "manifold_volume")] internal static partial double Volume(nint m);
    [LibraryImport(Lib, EntryPoint = "manifold_surface_area")] internal static partial double SurfaceArea(nint m);
    [LibraryImport(Lib, EntryPoint = "manifold_num_tri")] internal static partial nuint NumTri(nint m);
    [LibraryImport(Lib, EntryPoint = "manifold_meshgl_num_prop")] internal static partial nuint MeshNumProp(nint mesh);
    [LibraryImport(Lib, EntryPoint = "manifold_meshgl_num_vert")] internal static partial nuint MeshNumVert(nint mesh);
    [LibraryImport(Lib, EntryPoint = "manifold_meshgl_num_tri")] internal static partial nuint MeshNumTri(nint mesh);
    [LibraryImport(Lib, EntryPoint = "manifold_meshgl_vert_properties")] internal static partial nint MeshVertProperties(Span<float> mem, nint mesh);
    [LibraryImport(Lib, EntryPoint = "manifold_meshgl_tri_verts")] internal static partial nint MeshTriVerts(Span<uint> mem, nint mesh);
    [LibraryImport(Lib, EntryPoint = "manifold_delete_meshgl")] internal static partial void DeleteMeshGL(nint mesh);
    [LibraryImport(Lib, EntryPoint = "manifold_delete_manifold")] internal static partial void DeleteManifold(nint m);
}
