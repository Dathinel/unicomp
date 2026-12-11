// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Vec3 = System.Numerics.Vector3;

namespace Unicomp.Core.Physics;

/// <summary>
/// Masa, centro de masa e inercia (en el centro) de un sólido homogéneo, en kg, m y kg·m². Inertia va como xx, yy, zz, xy, xz, yz:
/// el orden de <see cref="BodySpec.Inertia"/>.
/// </summary>
public readonly record struct BodyMass(double Mass, Vec3 Center, double[] Inertia)
{
    /// <summary>
    /// De una malla cerrada (triángulos con la normal hacia fuera, en metros) con densidad <paramref name="density"/> (kg/m³), por la
    /// suma de tetraedros con el origen (covarianza canónica, Blow y Binstock 2004). Null si la malla no encierra volumen.
    /// </summary>
    public static BodyMass? OfMesh(IReadOnlyList<Vec3> positions, IReadOnlyList<uint> indices, double density)
    {
        ArgumentNullException.ThrowIfNull(positions);
        ArgumentNullException.ThrowIfNull(indices);
        double volume = 0, cx = 0, cy = 0, cz = 0;
        Span<double> c = stackalloc double[6]; // ∫xx, ∫yy, ∫zz, ∫xy, ∫xz, ∫yz
        for (int t = 0; t + 2 < indices.Count; t += 3)
        {
            var (a, b, d) = (positions[(int)indices[t]], positions[(int)indices[t + 1]], positions[(int)indices[t + 2]]);
            double ax = a.X, ay = a.Y, az = a.Z, bx = b.X, by = b.Y, bz = b.Z, dx = d.X, dy = d.Y, dz = d.Z;
            double v = (ax * (by * dz - bz * dy) - ay * (bx * dz - bz * dx) + az * (bx * dy - by * dx)) / 6;
            volume += v;
            double sx = ax + bx + dx, sy = ay + by + dy, sz = az + bz + dz;
            cx += v * sx / 4;
            cy += v * sy / 4;
            cz += v * sz / 4;
            // Tetraedro (0, a, b, d): ∫ x_i x_j dV = v/20 · (Σ_k p_k,i p_k,j + s_i s_j).
            double f = v / 20;
            c[0] += f * (ax * ax + bx * bx + dx * dx + sx * sx);
            c[1] += f * (ay * ay + by * by + dy * dy + sy * sy);
            c[2] += f * (az * az + bz * bz + dz * dz + sz * sz);
            c[3] += f * (ax * ay + bx * by + dx * dy + sx * sy);
            c[4] += f * (ax * az + bx * bz + dx * dz + sx * sz);
            c[5] += f * (ay * az + by * bz + dy * dz + sy * sz);
        }
        // Una malla abierta o plana no tiene volumen fiable.
        if (!(volume > 1e-15)) return null;
        double m = volume * density;
        var center = new Vec3((float)(cx / volume), (float)(cy / volume), (float)(cz / volume));
        double gx = cx / volume, gy = cy / volume, gz = cz / volume;
        // Covarianza en el centro (masa): C − m·g·gᵀ; inercia: tr(C)·E − C.
        double xx = density * c[0] - m * gx * gx, yy = density * c[1] - m * gy * gy, zz = density * c[2] - m * gz * gz;
        double xy = density * c[3] - m * gx * gy, xz = density * c[4] - m * gx * gz, yz = density * c[5] - m * gy * gz;
        return new BodyMass(m, center, [yy + zz, xx + zz, xx + yy, -xy, -xz, -yz]);
    }

    /// <summary>Lo mismo con la masa cambiada (la de la lista de materiales): la inercia escala igual.</summary>
    public BodyMass WithMass(double mass)
    {
        double k = Mass > 0 ? mass / Mass : 0;
        return new BodyMass(mass, Center, [.. Inertia.Select(i => i * k)]);
    }

    /// <summary>La suma de varias, con su inercia llevada al centro común (Steiner).</summary>
    public static BodyMass Combine(IReadOnlyList<BodyMass> parts)
    {
        ArgumentNullException.ThrowIfNull(parts);
        double m = parts.Sum(p => p.Mass);
        if (!(m > 0)) throw new ArgumentException("Sin masa.", nameof(parts));
        double gx = parts.Sum(p => p.Mass * p.Center.X) / m, gy = parts.Sum(p => p.Mass * p.Center.Y) / m, gz = parts.Sum(p => p.Mass * p.Center.Z) / m;
        var inertia = new double[6];
        foreach (var p in parts)
        {
            double dx = p.Center.X - gx, dy = p.Center.Y - gy, dz = p.Center.Z - gz;
            inertia[0] += p.Inertia[0] + p.Mass * (dy * dy + dz * dz);
            inertia[1] += p.Inertia[1] + p.Mass * (dx * dx + dz * dz);
            inertia[2] += p.Inertia[2] + p.Mass * (dx * dx + dy * dy);
            inertia[3] += p.Inertia[3] - p.Mass * dx * dy;
            inertia[4] += p.Inertia[4] - p.Mass * dx * dz;
            inertia[5] += p.Inertia[5] - p.Mass * dy * dz;
        }
        return new BodyMass(m, new Vec3((float)gx, (float)gy, (float)gz), inertia);
    }
}
