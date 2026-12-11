// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Cad.Kernel;

namespace Unicomp.Core.Mechanics;

/// <summary>Transformación rígida en mm y en doble precisión: giro (matriz 3 × 3 por filas) y traslación. x ↦ R·x + T.</summary>
public readonly struct Rigid : IEquatable<Rigid>
{
    private readonly double[]? _r;

    public Rigid(double[] rotation, Point3d translation)
    {
        ArgumentNullException.ThrowIfNull(rotation);
        if (rotation.Length != 9) throw new ArgumentException("El giro va en 9 números por filas.", nameof(rotation));
        _r = rotation;
        T = translation;
    }

    private double[] R => _r ?? IdentityRotation;

    private static readonly double[] IdentityRotation = [1, 0, 0, 0, 1, 0, 0, 0, 1];

    public static Rigid Identity => new(IdentityRotation, default);

    public Point3d T { get; }

    /// <summary>El elemento (fila, columna) del giro.</summary>
    public double this[int row, int column] => R[row * 3 + column];

    public Point3d Rotate(Point3d v)
    {
        var r = R;
        return new Point3d(r[0] * v.X + r[1] * v.Y + r[2] * v.Z, r[3] * v.X + r[4] * v.Y + r[5] * v.Z, r[6] * v.X + r[7] * v.Y + r[8] * v.Z);
    }

    public Point3d Apply(Point3d p) => Vec.Add(Rotate(p), T);

    /// <summary>Primero esta y después <paramref name="outer"/>: x ↦ outer(this(x)).</summary>
    public Rigid Then(Rigid outer)
    {
        var a = outer.R;
        var b = R;
        var m = new double[9];
        for (int i = 0; i < 3; i++)
            for (int j = 0; j < 3; j++)
                m[i * 3 + j] = a[i * 3] * b[j] + a[i * 3 + 1] * b[3 + j] + a[i * 3 + 2] * b[6 + j];
        return new Rigid(m, outer.Apply(T));
    }

    public Rigid Inverse()
    {
        var r = R;
        double[] t = [r[0], r[3], r[6], r[1], r[4], r[7], r[2], r[5], r[8]];
        var inv = new Rigid(t, default);
        return new Rigid(t, Vec.Scale(inv.Rotate(T), -1));
    }

    public static Rigid Translation(Point3d offset) => new(IdentityRotation, offset);

    /// <summary>Giro de |ω| radianes alrededor del eje ω que pasa por <paramref name="center"/> (Rodrigues).</summary>
    public static Rigid Rotation(Point3d omega, Point3d center)
    {
        double angle = Vec.Length(omega);
        if (angle < 1e-300) return Identity;
        var k = Vec.Scale(omega, 1 / angle);
        double c = Math.Cos(angle), s = Math.Sin(angle), v = 1 - c;
        double[] m =
        [
            c + k.X * k.X * v, k.X * k.Y * v - k.Z * s, k.X * k.Z * v + k.Y * s,
            k.Y * k.X * v + k.Z * s, c + k.Y * k.Y * v, k.Y * k.Z * v - k.X * s,
            k.Z * k.X * v - k.Y * s, k.Z * k.Y * v + k.X * s, c + k.Z * k.Z * v,
        ];
        var rot = new Rigid(m, default);
        return new Rigid(m, Vec.Sub(center, rot.Rotate(center)));
    }

    /// <summary>La Pose del ensamble (mm y cuaternión).</summary>
    public static Rigid FromPose(Pose pose)
    {
        double x = pose.Qx, y = pose.Qy, z = pose.Qz, w = pose.Qw;
        double n = Math.Sqrt(x * x + y * y + z * z + w * w);
        if (n < 1e-12) (x, y, z, w, n) = (0, 0, 0, 1, 1);
        (x, y, z, w) = (x / n, y / n, z / n, w / n);
        double[] m =
        [
            1 - 2 * (y * y + z * z), 2 * (x * y - z * w), 2 * (x * z + y * w),
            2 * (x * y + z * w), 1 - 2 * (x * x + z * z), 2 * (y * z - x * w),
            2 * (x * z - y * w), 2 * (y * z + x * w), 1 - 2 * (x * x + y * y),
        ];
        return new Rigid(m, new Point3d(pose.Position.X, pose.Position.Y, pose.Position.Z));
    }

    public Pose ToPose()
    {
        var m = R;
        double tr = m[0] + m[4] + m[8], x, y, z, w;
        if (tr > 0)
        {
            double s = Math.Sqrt(tr + 1) * 2;
            (w, x, y, z) = (s / 4, (m[7] - m[5]) / s, (m[2] - m[6]) / s, (m[3] - m[1]) / s);
        }
        else if (m[0] > m[4] && m[0] > m[8])
        {
            double s = Math.Sqrt(1 + m[0] - m[4] - m[8]) * 2;
            (w, x, y, z) = ((m[7] - m[5]) / s, s / 4, (m[1] + m[3]) / s, (m[2] + m[6]) / s);
        }
        else if (m[4] > m[8])
        {
            double s = Math.Sqrt(1 + m[4] - m[0] - m[8]) * 2;
            (w, x, y, z) = ((m[2] - m[6]) / s, (m[1] + m[3]) / s, s / 4, (m[5] + m[7]) / s);
        }
        else
        {
            double s = Math.Sqrt(1 + m[8] - m[0] - m[4]) * 2;
            (w, x, y, z) = ((m[3] - m[1]) / s, (m[2] + m[6]) / s, (m[5] + m[7]) / s, s / 4);
        }

        return new Pose(new Geometry.Vector3((float)T.X, (float)T.Y, (float)T.Z), (float)x, (float)y, (float)z, (float)w);
    }

    /// <summary>Matriz de mundo en metros para el visor (System.Numerics, filas como vectores).</summary>
    public System.Numerics.Matrix4x4 ToWorldMeters()
    {
        var m = R;
        return new System.Numerics.Matrix4x4(
            (float)m[0], (float)m[3], (float)m[6], 0,
            (float)m[1], (float)m[4], (float)m[7], 0,
            (float)m[2], (float)m[5], (float)m[8], 0,
            (float)(T.X * 0.001), (float)(T.Y * 0.001), (float)(T.Z * 0.001), 1);
    }

    /// <summary>Matriz 3×4 por filas, como la pide <see cref="ISolidKernel.Transform"/>.</summary>
    public double[] ToMatrix12()
    {
        var m = R;
        return [m[0], m[1], m[2], T.X, m[3], m[4], m[5], T.Y, m[6], m[7], m[8], T.Z];
    }

    public bool Equals(Rigid other) => R.AsSpan().SequenceEqual(other.R) && T == other.T;

    public override bool Equals(object? obj) => obj is Rigid r && Equals(r);

    public override int GetHashCode() => HashCode.Combine(T, R[0], R[4], R[8]);

    public static bool operator ==(Rigid a, Rigid b) => a.Equals(b);

    public static bool operator !=(Rigid a, Rigid b) => !a.Equals(b);
}
