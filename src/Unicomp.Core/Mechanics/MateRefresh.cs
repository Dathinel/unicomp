// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Geometry;

namespace Unicomp.Core.Mechanics;

/// <summary>
/// Las referencias de las relaciones y de los motores al día con sus piezas (D-001): un <see cref="MateRef"/> guarda la cara (Topo
/// en una modelada, MeshFace en las demás) y una copia de su geometría para resolver rápido; cuando la pieza cambia (una cota, la T
/// del material, otra lámina), la copia se rehace desde la cara. Si la cara ya no está, la referencia queda Lost y la relación en rojo.
/// </summary>
public static class MateRefresh
{
    /// <summary>
    /// Rehace las referencias con cara de las relaciones y de los motores: <paramref name="resolve"/> da la referencia de ahora
    /// (null si la cara ya no está). Las que no tienen cara (los ejes propios de los comerciales) no se tocan. Devuelve cuántas cambiaron.
    /// </summary>
    public static int Apply(MechanicsModel model, Func<MateRef, MateRef?> resolve)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(resolve);
        int changed = 0;
        MateRef Fresh(MateRef r)
        {
            if (r.Topo is null && r.MeshFace <= 0) return r;
            var now = resolve(r);
            var next = now is null || now.Kind != r.Kind
                ? r with { Lost = true }
                : r with { Origin = now.Origin, Direction = now.Direction, Radius = now.Radius, Lost = false };
            if (next == r) return r;
            changed++;
            return next;
        }

        for (int i = 0; i < model.Mates.Count; i++)
        {
            var m = model.Mates[i];
            var (a, b) = (Fresh(m.A), m.B is null ? null : Fresh(m.B));
            if (!ReferenceEquals(a, m.A) || !ReferenceEquals(b, m.B)) model.Mates[i] = m with { A = a, B = b };
        }
        for (int i = 0; i < model.MotionStudies.Count; i++)
        {
            var s = model.MotionStudies[i];
            var motors = s.Motors.Select(mo => mo with { Axis = Fresh(mo.Axis) }).ToList();
            if (motors.Where((mo, k) => !ReferenceEquals(mo.Axis, s.Motors[k].Axis)).Any()) model.MotionStudies[i] = s with { Motors = motors };
        }
        for (int i = 0; i < model.FemStudies.Count; i++)
        {
            var s = model.FemStudies[i];
            var conditions = s.Conditions.Select(c => c with { Face = Fresh(c.Face) }).ToList();
            if (conditions.Where((c, k) => !ReferenceEquals(c.Face, s.Conditions[k].Face)).Any()) model.FemStudies[i] = s with { Conditions = conditions };
        }
        return changed;
    }

    /// <summary>
    /// El que resuelve las caras de malla (MeshFace) de las piezas sin B-rep: su malla de ahora (la de <paramref name="meshOf"/> o
    /// <c>MechanicsMesh.Build</c>) segmentada con <see cref="MeshFaces.Segment"/>; null si esa cara ya no está. Las modeladas (Topo)
    /// las resuelve quien tiene el kernel: con <paramref name="modeled"/>, o se dejan como están.
    /// </summary>
    // shortcut: la cara de malla va por su número en la segmentación; si un cambio de la lámina (otro agujero) reordena las caras, puede caer en otra del mismo tipo. Pasar a una firma (centroide y normal), como TopoRef, si se ve en la práctica.
    public static Func<MateRef, MateRef?> Resolver(MechanicsModel model, CommercialLibrary commercials, Func<MechPart, TriangleMesh?>? meshOf = null,
        Func<MechPart, MateRef, MateRef?>? modeled = null, Func<TriangleMesh, List<MeshFace>?>? segment = null)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(commercials);
        var parts = model.Parts.DistinctBy(p => p.Id).ToDictionary(p => p.Id, StringComparer.Ordinal);
        var faces = new Dictionary<string, List<MeshFace>?>(StringComparer.Ordinal);
        var failed = new HashSet<string>(StringComparer.Ordinal);
        return r =>
        {
            if (!parts.TryGetValue(r.PartId, out var part)) return null;
            if (r.Topo is not null) return modeled is null ? r : modeled(part, r);
            if (!faces.TryGetValue(part.Id, out var list))
            {
                TriangleMesh? mesh;
                try
                {
                    mesh = meshOf?.Invoke(part) ?? MechanicsMesh.Build(part, model, commercials);
                }
                catch (Exception ex) when (ex is KeyNotFoundException or ArgumentException or FormatException)
                {
                    mesh = null;
                    failed.Add(part.Id);
                }
                faces[part.Id] = list = mesh is null || mesh.Indices.Count == 0 ? null : segment is null ? MeshFaces.Segment(mesh).Faces : segment(mesh);
            }
            // La pieza sigue pero ya no tiene malla (o está vacía): su cara no está. Si la malla no se pudo hacer (no está en la biblioteca), no se sabe y se deja.
            if (list is null) return failed.Contains(part.Id) ? r : null;
            return r.MeshFace - 1 < list.Count && MeshFaces.Ref(part.Id, list[r.MeshFace - 1]) is { } fresh ? fresh : null;
        };
    }
}
