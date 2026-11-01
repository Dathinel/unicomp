using System.Numerics;
using Unicomp.Core.Layout3D;
using Vec3 = System.Numerics.Vector3;

namespace Unicomp.Core.Geometry;

/// <summary>Tubo de un color a lo largo de la bezier de un cable: anillos de <c>sides</c> vértices en <c>segments</c> tramos.</summary>
public static class TubeMesh
{
    public static TriangleMesh Build(WireRoute route, float radius, Vector4 color, int segments = 24, int sides = 8)
    {
        ArgumentNullException.ThrowIfNull(route);
        var positions = new List<Vec3>((segments + 1) * sides);
        var normals = new List<Vec3>(positions.Capacity);
        var indices = new List<uint>(segments * sides * 6);
        for (int s = 0; s <= segments; s++)
        {
            float t = (float)s / segments;
            var center = route.At(t).ToNumerics();
            var tangent = (route.At(MathF.Min(1, t + 0.01f)) - route.At(MathF.Max(0, t - 0.01f))).ToNumerics();
            tangent = tangent.Length() < 1e-9f ? Vec3.UnitY : Vec3.Normalize(tangent);
            var helper = MathF.Abs(tangent.Y) < 0.9f ? Vec3.UnitY : Vec3.UnitX;
            var n = Vec3.Normalize(Vec3.Cross(helper, tangent));
            var b = Vec3.Cross(tangent, n);
            for (int k = 0; k < sides; k++)
            {
                float a = k * 2 * MathF.PI / sides;
                var normal = n * MathF.Cos(a) + b * MathF.Sin(a);
                positions.Add(center + normal * radius);
                normals.Add(normal);
            }
            if (s == 0) continue;
            uint ring = (uint)((s - 1) * sides), next = (uint)(s * sides);
            for (int k = 0; k < sides; k++)
            {
                uint k1 = (uint)((k + 1) % sides);
                indices.AddRange([ring + (uint)k, next + (uint)k, next + k1, ring + (uint)k, next + k1, ring + k1]);
            }
        }
        return new TriangleMesh(positions, normals, Enumerable.Repeat(color, positions.Count).ToList(), indices);
    }
}
