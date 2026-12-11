// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Vec3 = System.Numerics.Vector3;

namespace Unicomp.Core.Geometry;

/// <summary>Caja alineada con los ejes, en metros (con el Vector3 propio para que entre en el JSON del catálogo).</summary>
public readonly record struct Aabb(Vector3 Min, Vector3 Max)
{
    /// <summary>La caja girada sobre y y desplazada, vuelta a alinear con los ejes.</summary>
    public Aabb Placed(Vec3 position, float rotationDegrees)
    {
        var min = new Vec3(float.MaxValue);
        var max = new Vec3(float.MinValue);
        for (int i = 0; i < 8; i++)
        {
            var local = new Vector3((i & 1) == 0 ? Min.X : Max.X, (i & 2) == 0 ? Min.Y : Max.Y, (i & 4) == 0 ? Min.Z : Max.Z);
            var corner = local.RotateY(rotationDegrees).ToNumerics() + position;
            min = Vec3.Min(min, corner);
            max = Vec3.Max(max, corner);
        }
        return new Aabb(Vector3.From(min), Vector3.From(max));
    }

    /// <summary>La caja llevada por una matriz cualquiera (con el giro completo de la animación), vuelta a alinear con los ejes.</summary>
    public Aabb Placed(System.Numerics.Matrix4x4 world)
    {
        var min = new Vec3(float.MaxValue);
        var max = new Vec3(float.MinValue);
        for (int i = 0; i < 8; i++)
        {
            var corner = Vec3.Transform(new Vec3((i & 1) == 0 ? Min.X : Max.X, (i & 2) == 0 ? Min.Y : Max.Y, (i & 4) == 0 ? Min.Z : Max.Z), world);
            min = Vec3.Min(min, corner);
            max = Vec3.Max(max, corner);
        }
        return new Aabb(Vector3.From(min), Vector3.From(max));
    }

    /// <summary>Lo que la caja ocupa en la mesa una vez girada sobre y y desplazada: su rectángulo girado, no la envolvente alineada con los ejes.</summary>
    public FloorRect Floor(Vec3 position, float rotationDegrees)
    {
        var center = ((Min + Max) * 0.5f).RotateY(rotationDegrees);
        return new FloorRect(center.X + position.X, center.Z + position.Z, (Max.X - Min.X) / 2, (Max.Z - Min.Z) / 2, rotationDegrees);
    }

    /// <summary>Las dos cajas comparten volumen (tocarse por una cara no cuenta).</summary>
    public bool Intersects(Aabb other) =>
        Min.X < other.Max.X && other.Min.X < Max.X && Min.Y < other.Max.Y && other.Min.Y < Max.Y && Min.Z < other.Max.Z && other.Min.Z < Max.Z;
}

/// <summary>Rectángulo en planta (x, z) con su centro, sus medias medidas y su giro sobre y: lo que una pieza suelta o una placa ocupa en la mesa.</summary>
public readonly record struct FloorRect(float X, float Z, float HalfX, float HalfZ, float RotationDegrees = 0)
{
    /// <summary>Los dos rectángulos se pisan (tocarse por el borde no cuenta). Ejes separadores: basta uno de los cuatro lados en el que no se crucen.</summary>
    public bool Overlaps(FloorRect other)
    {
        const float touch = 0.0002f;
        var (u, v) = Axes();
        var (ou, ov) = other.Axes();
        float dx = other.X - X, dz = other.Z - Z;
        foreach (var n in new[] { u, v, ou, ov })
        {
            float reach = HalfX * MathF.Abs(Dot(u, n)) + HalfZ * MathF.Abs(Dot(v, n)) + other.HalfX * MathF.Abs(Dot(ou, n)) + other.HalfZ * MathF.Abs(Dot(ov, n));
            if (MathF.Abs(dx * n.X + dz * n.Z) >= reach - touch) return false;
        }
        return true;
    }

    private (Vector3 U, Vector3 V) Axes() => (new Vector3(1, 0, 0).RotateY(RotationDegrees), new Vector3(0, 0, 1).RotateY(RotationDegrees));

    private static float Dot(Vector3 a, Vector3 b) => a.X * b.X + a.Z * b.Z;
}

/// <summary>Rayo de picking: origen y dirección unitaria.</summary>
public readonly record struct Ray(Vec3 Origin, Vec3 Direction)
{
    public Vec3 At(float t) => Origin + Direction * t;

    /// <summary>Distancia a lo largo del rayo hasta el plano horizontal y = <paramref name="y"/>, o null si es paralelo o queda detrás.</summary>
    public float? HitPlaneY(float y)
    {
        if (MathF.Abs(Direction.Y) < 1e-8f) return null;
        float t = (y - Origin.Y) / Direction.Y;
        return t >= 0 ? t : null;
    }

    /// <summary>Distancia hasta la entrada en la caja (método de las losas), o null si no la toca.</summary>
    public float? HitAabb(Aabb box)
    {
        float tMin = 0, tMax = float.MaxValue;
        for (int axis = 0; axis < 3; axis++)
        {
            float o = Axis(Origin, axis), d = Axis(Direction, axis), lo = Axis(box.Min.ToNumerics(), axis), hi = Axis(box.Max.ToNumerics(), axis);
            if (MathF.Abs(d) < 1e-9f)
            {
                if (o < lo || o > hi) return null;
                continue;
            }
            float t1 = (lo - o) / d, t2 = (hi - o) / d;
            if (t1 > t2) (t1, t2) = (t2, t1);
            tMin = MathF.Max(tMin, t1);
            tMax = MathF.Min(tMax, t2);
            if (tMin > tMax) return null;
        }
        return tMin;
    }

    /// <summary>Distancia hasta la entrada en una caja girada sobre y y desplazada (la de una pieza colocada): el rayo se lleva al marco de la caja, así que no pica en las esquinas vacías de su envolvente.</summary>
    public float? HitBox(Aabb local, Vec3 position, float rotationDegrees) =>
        new Ray(Vector3.From(Origin - position).RotateY(-rotationDegrees).ToNumerics(), Vector3.From(Direction).RotateY(-rotationDegrees).ToNumerics()).HitAabb(local);

    /// <summary>Distancia mínima del punto al rayo (hacia delante).</summary>
    public float DistanceTo(Vec3 point)
    {
        float t = MathF.Max(0, Vec3.Dot(point - Origin, Direction));
        return Vec3.Distance(At(t), point);
    }

    /// <summary>Distancia mínima a un segmento, sin prolongarlo ni mirar detrás del origen del rayo.</summary>
    public float DistanceTo(Vec3 start, Vec3 end)
    {
        var span = end - start;
        float lengthSquared = span.LengthSquared();
        if (lengthSquared < 1e-16f) return DistanceTo(start);
        var offset = start - Origin;
        float along = Vec3.Dot(span, Direction);
        float projected = lengthSquared - along * along;
        float best = MathF.Min(DistanceTo(start), DistanceTo(end));
        float nearestOrigin = Math.Clamp(-Vec3.Dot(offset, span) / lengthSquared, 0, 1);
        best = MathF.Min(best, Vec3.Distance(Origin, start + nearestOrigin * span));
        if (projected > lengthSquared * 1e-6f)
        {
            float u = Math.Clamp((along * Vec3.Dot(offset, Direction) - Vec3.Dot(offset, span)) / projected, 0, 1);
            best = MathF.Min(best, DistanceTo(start + u * span));
        }
        return best;
    }

    private static float Axis(Vec3 v, int axis) => axis == 0 ? v.X : axis == 1 ? v.Y : v.Z;
}
