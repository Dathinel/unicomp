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
        if (_meshes.TryGetValue(mesh, out var previous) && ReferenceEquals(previous.Surface, surface)) return previous;
        var result = create(mesh);
        result.Surface = surface;
        _meshes.Remove(mesh);
        _meshes.Add(mesh, result);
        return result;
    }
}
