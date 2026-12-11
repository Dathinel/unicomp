// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Numerics;
using Vec3 = System.Numerics.Vector3;

namespace Unicomp.Core.Geometry;

/// <summary>Cámara que orbita alrededor de un punto (y arriba, mano derecha); matrices listas para Direct3D con <c>row_major</c> en HLSL.</summary>
public sealed class OrbitCamera
{
    public const float MinDistance = 0.02f;
    public const float MaxDistance = 5f;
    public const float Near = 0.005f;
    public const float Far = 20f;
    private const float MaxPitch = MathF.PI / 2 - 0.01f;

    public Vec3 Target { get; set; }

    /// <summary>Giro horizontal en radianes.</summary>
    public float Yaw { get; set; } = 0.6f;

    /// <summary>Elevación en radianes, acotada para no pasar por el cenit.</summary>
    public float Pitch { get; set; } = 0.5f;

    public float Distance { get; set; } = 0.3f;

    public float FieldOfView { get; set; } = MathF.PI / 4;

    /// <summary>Proyección ortográfica (vista cenital para el informe); cualquier giro vuelve a perspectiva.</summary>
    public bool Orthographic { get; set; }

    /// <summary>
    /// «Mirar por la cámara» (F6, §6.1): la vista de una cámara virtual (matriz de vista) y su campo de visión vertical en radianes; mientras
    /// esté puesta la cámara no orbita: manda esta vista, con la proporción del sensor. null vuelve a la órbita de siempre.
    /// </summary>
    public (Matrix4x4 View, float VerticalFov, float Aspect)? Through { get; set; }

    public Vec3 Position => Through is { } t && Matrix4x4.Invert(t.View, out var inverse) ? inverse.Translation : Target + Distance * Direction;

    private Vec3 Direction => new(MathF.Cos(Pitch) * MathF.Sin(Yaw), MathF.Sin(Pitch), MathF.Cos(Pitch) * MathF.Cos(Yaw));

    private Vec3 Right => Vec3.Normalize(Vec3.Cross(Vec3.UnitY, Direction));

    private Vec3 Up => Vec3.Cross(Direction, Right);

    /// <summary>Gira con el arrastre del ratón, en radianes.</summary>
    public void Orbit(float deltaYaw, float deltaPitch)
    {
        Orthographic = false;
        Yaw += deltaYaw;
        Pitch = Math.Clamp(Pitch + deltaPitch, -MaxPitch, MaxPitch);
    }

    /// <summary>Acerca (<paramref name="steps"/> &gt; 0) o aleja; cada paso es un 10 %.</summary>
    public void Zoom(float steps) =>
        Distance = Math.Clamp(Distance * MathF.Pow(0.9f, steps), MinDistance, MaxDistance);

    /// <summary>Rueda sobre el lienzo: acerca o aleja dejando quieto en pantalla <paramref name="anchor"/> (el punto bajo el ratón), en perspectiva y en ortográfica.</summary>
    public void ZoomAt(float steps, Vec3 anchor)
    {
        float before = Distance;
        Zoom(steps);
        Target = anchor + (Target - anchor) * (Distance / before);
    }

    /// <summary>Tecla 7: cenital ortográfica, con la protoboard alineada con la pantalla.</summary>
    public void TopView()
    {
        Orthographic = true;
        Yaw = 0;
        Pitch = MaxPitch;
    }

    /// <summary>Tecla F: centra la caja y la aleja lo justo para que entre entera.</summary>
    public void Frame(Aabb box)
    {
        var (min, max) = (box.Min.ToNumerics(), box.Max.ToNumerics());
        Target = (min + max) / 2;
        Distance = Math.Clamp(Vec3.Distance(min, max) / 2 / MathF.Sin(FieldOfView / 2), MinDistance, MaxDistance);
    }

    /// <summary>Desplaza el objetivo en el plano de la pantalla; las deltas van en fracción del alto visible.</summary>
    public void Pan(float deltaX, float deltaY)
    {
        float visibleHeight = 2 * Distance * MathF.Tan(FieldOfView / 2);
        Target += (-deltaX * Right + deltaY * Up) * visibleHeight;
    }

    /// <summary>Rayo que sale del ojo por un punto de la pantalla en coordenadas normalizadas (-1..1, y arriba).</summary>
    public Ray Ray(float ndcX, float ndcY, float aspect)
    {
        Matrix4x4.Invert(View * Projection(aspect), out var inverse);
        var near = Vector4.Transform(new Vector4(ndcX, ndcY, 0, 1), inverse);
        var far = Vector4.Transform(new Vector4(ndcX, ndcY, 1, 1), inverse);
        var start = new Vec3(near.X, near.Y, near.Z) / near.W;
        var target = new Vec3(far.X, far.Y, far.Z) / far.W - start;
        // En ortográfica los rayos son paralelos: el origen es el punto del plano cercano, no el ojo.
        return new Ray(Orthographic ? start : Position, Vec3.Normalize(target));
    }

    public Matrix4x4 View => Through?.View ?? Matrix4x4.CreateLookAt(Position, Target, Vec3.UnitY);

    public Matrix4x4 Projection(float aspect)
    {
        if (Through is { } through)
        {
            // El marco del sensor cabe entero en la vista: si la ventana es más estrecha que el sensor, el campo vertical crece para que el ancho entre.
            float fov = aspect >= through.Aspect ? through.VerticalFov : 2 * MathF.Atan(MathF.Tan(through.VerticalFov / 2) * through.Aspect / aspect);
            return Matrix4x4.CreatePerspectiveFieldOfView(fov, aspect, Near, Far);
        }

        if (!Orthographic) return Matrix4x4.CreatePerspectiveFieldOfView(FieldOfView, aspect, Near, Far);
        float height = 2 * Distance * MathF.Tan(FieldOfView / 2);
        return Matrix4x4.CreateOrthographic(height * aspect, height, Near, Far);
    }
}
