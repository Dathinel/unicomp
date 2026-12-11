// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Cad.Kernel;

namespace Unicomp.Core.Cad;

/// <summary>Qué se elige con el ratón en el 3D del contexto Pieza.</summary>
public enum PickKind { Face, Edge, Vertex }

/// <summary>
/// Elegir caras, aristas y vértices en el 3D (diseno-cad.md §8.5): un rayo en milímetros, en el marco de la pieza, contra su
/// cuerpo. La cara es la primera que corta el rayo; la arista y el vértice, los de esa cara más cercanos al punto del clic.
/// Devuelve la consulta topológica (§4.3), nunca un índice: la referencia sobrevive a regenerar.
/// </summary>
public static class PartPick
{
    public static (TopoRef Ref, int Index, Point3d At)? Pick(PartRegenerator regenerator, NamedShape body, Point3d origin, Point3d direction, PickKind kind)
    {
        ArgumentNullException.ThrowIfNull(regenerator);
        ArgumentNullException.ThrowIfNull(body);
        var k = regenerator.Kernel;
        var dir = Vec.Normalize(direction);
        var hits = k.Ray(body.Shape, origin, dir);
        if (hits.Length == 0) return null;
        var (face, t) = hits[0];
        var at = Vec.Add(origin, Vec.Scale(dir, t));
        switch (kind)
        {
            case PickKind.Face:
                return (regenerator.FaceRef(body, face), face, at);
            case PickKind.Vertex:
            {
                int best = k.Adjacent(body.Shape, SubshapeKind.Face, face, SubshapeKind.Vertex)
                    .OrderBy(v => Vec.Distance(k.SubshapeBounds(body.Shape, SubshapeKind.Vertex, v).Min, at)).FirstOrDefault();
                return best > 0 ? (regenerator.VertexRef(body, best), best, at) : null;
            }
            default:
            {
                using var probe = k.Sphere(at, 1e-3);
                int best = k.Adjacent(body.Shape, SubshapeKind.Face, face, SubshapeKind.Edge)
                    .Where(e => !k.Edge(body.Shape, e).Degenerated)
                    .OrderBy(e => k.Distance(body.Shape, SubshapeKind.Edge, e, probe, SubshapeKind.Face, 0).Distance).FirstOrDefault();
                return best > 0 ? (regenerator.EdgeRef(body, best), best, at) : null;
            }
        }
    }
}
