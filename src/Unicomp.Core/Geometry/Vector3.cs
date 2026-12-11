// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

namespace Unicomp.Core.Geometry;

/// <summary>Vector en metros, y arriba.</summary>
public readonly record struct Vector3(float X, float Y, float Z)
{
    public static readonly Vector3 Zero = new(0, 0, 0);
    public static readonly Vector3 Up = new(0, 1, 0);

    /// <summary>Calculada: no se escribe en el JSON (cada cambio de posición movía una línea más en el diff, ronda E0).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public float Length => MathF.Sqrt(X * X + Y * Y + Z * Z);

    public static Vector3 operator +(Vector3 a, Vector3 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static Vector3 operator -(Vector3 a, Vector3 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    public static Vector3 operator *(Vector3 a, float s) => new(a.X * s, a.Y * s, a.Z * s);
    public static Vector3 Add(Vector3 a, Vector3 b) => a + b;
    public static Vector3 Subtract(Vector3 a, Vector3 b) => a - b;
    public static Vector3 Multiply(Vector3 a, float s) => a * s;

    public System.Numerics.Vector3 ToNumerics() => new(X, Y, Z);

    public static Vector3 From(System.Numerics.Vector3 v) => new(v.X, v.Y, v.Z);

    /// <summary>Gira alrededor del eje y (grados, sentido antihorario visto desde arriba).</summary>
    public Vector3 RotateY(float degrees)
    {
        var r = degrees * MathF.PI / 180f;
        var (s, c) = (MathF.Sin(r), MathF.Cos(r));
        return new(X * c + Z * s, Y, -X * s + Z * c);
    }
}
