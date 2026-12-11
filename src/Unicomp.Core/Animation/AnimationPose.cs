// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Numerics;

namespace Unicomp.Core.Animation;

/// <summary>
/// Lo que la animación manda sobre un objeto en un instante: la posición en mm (solo los ejes con canal: <see cref="LocationMask"/>),
/// el giro si hay los cuatro canales del cuaternión (o los tres Euler), si se ve y su opacidad. Lo que no manda se queda como en el montaje.
/// </summary>
public sealed class TargetPose
{
    public Vector3 Location { get; internal set; }
    /// <summary>Bits 0, 1 y 2: los ejes x, y, z con canal.</summary>
    public int LocationMask { get; internal set; }
    public Quaternion Rotation { get; internal set; } = Quaternion.Identity;
    public bool HasRotation { get; internal set; }
    public bool? Visible { get; internal set; }
    public double? Opacity { get; internal set; }
    /// <summary>De un cable: la parte de su recorrido que se ve (0–1).</summary>
    public double? Grow { get; internal set; }

    /// <summary>La posición en mm: la animada en los ejes con canal y <paramref name="baseline"/> en los demás.</summary>
    public Vector3 LocationOver(Vector3 baseline) => new(
        (LocationMask & 1) != 0 ? Location.X : baseline.X,
        (LocationMask & 2) != 0 ? Location.Y : baseline.Y,
        (LocationMask & 4) != 0 ? Location.Z : baseline.Z);

    public bool HasLocation => LocationMask != 0;
}

/// <summary>Desde dónde se mira: el ojo y el punto al que se mira, en metros (y arriba), y la apertura vertical en radianes.</summary>
public readonly record struct ViewPoint(Vector3 Eye, Vector3 Target, float Fov)
{
    /// <summary>La vista de una cámara orbital.</summary>
    public static ViewPoint From(Geometry.OrbitCamera camera)
    {
        ArgumentNullException.ThrowIfNull(camera);
        return new ViewPoint(camera.Position, camera.Target, camera.FieldOfView);
    }

    /// <summary>
    /// El giro de una cámara en el montaje (cuaternión): mira por −Z local, con y arriba, como las de Blender. Sin alabeo: la orbital de
    /// Unicomp siempre tiene el cenit arriba.
    /// </summary>
    public Quaternion Orientation()
    {
        var forward = Target - Eye;
        if (forward.LengthSquared() < 1e-12f) return Quaternion.Identity;
        forward = Vector3.Normalize(forward);
        // Mirando recto arriba o abajo no hay horizonte: se toma -Z como «arriba» auxiliar.
        var up = MathF.Abs(forward.Y) > 0.9999f ? -Vector3.UnitZ * MathF.Sign(forward.Y) : Vector3.UnitY;
        return Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(Matrix4x4.CreateWorld(Vector3.Zero, forward, up)));
    }

    /// <summary>La dirección en que mira una cámara con ese giro.</summary>
    public static Vector3 Forward(Quaternion orientation) => Vector3.Transform(-Vector3.UnitZ, orientation);

    /// <summary>Apertura vertical de una lente: la altura del sensor sobre la distancia focal.</summary>
    public static float FovOf(CameraLens lens) => 2 * MathF.Atan((float)(lens.Sensor / (2 * Math.Max(1e-3, lens.FocalLength))));

    /// <summary>Pone esta vista en la cámara orbital (lo que hace «mirar por la cámara»).</summary>
    public void ApplyTo(Geometry.OrbitCamera camera)
    {
        ArgumentNullException.ThrowIfNull(camera);
        var v = Eye - Target;
        float d = Math.Clamp(v.Length(), Geometry.OrbitCamera.MinDistance, Geometry.OrbitCamera.MaxDistance);
        var dir = v.LengthSquared() < 1e-12f ? Vector3.UnitZ : Vector3.Normalize(v);
        camera.Orthographic = false;
        camera.Target = Target;
        camera.Distance = d;
        camera.Pitch = Math.Clamp(MathF.Asin(Math.Clamp(dir.Y, -1f, 1f)), -MathF.PI / 2 + 0.01f, MathF.PI / 2 - 0.01f);
        camera.Yaw = MathF.Atan2(dir.X, dir.Z);
        camera.FieldOfView = Math.Clamp(Fov, 0.05f, 2.8f);
    }
}
