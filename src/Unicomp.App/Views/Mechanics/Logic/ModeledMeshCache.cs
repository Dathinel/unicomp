// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Runtime.CompilerServices;
using Unicomp.Core.Cad.Kernel;
using Unicomp.Core.Geometry;
using Unicomp.Core.Meshes;

namespace Unicomp.App.Views.Mechanics.Logic;

internal sealed class ModeledMeshCache
{
    private readonly ConditionalWeakTable<SolidMesh, TriangleMesh> _meshes = new();

    public TriangleMesh Get(SolidMesh mesh, PbrSurface? surface, Func<SolidMesh, TriangleMesh> create)
    {
        if (_meshes.TryGetValue(mesh, out var previous) && Equals(previous.Surface, surface)) return previous;
        var result = create(mesh);
        result.Surface = surface;
        _meshes.Remove(mesh);
        _meshes.Add(mesh, result);
        return result;
    }
}
