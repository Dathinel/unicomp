// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Geometry;
using Vec3 = System.Numerics.Vector3;

namespace Unicomp.App.Services.Capture;

/// <summary>Cámaras de las capturas: la caja llena la imagen (<see cref="OrbitCamera.Frame"/> encuadra su esfera y deja la escena en un tercio del ancho).</summary>
public static class CaptureCamera
{
    /// <summary>Parte del alto y del ancho de la imagen que ocupa la caja.</summary>
    public const float Fill = 0.92f;

    /// <summary>Perspectiva con el giro y la elevación dados en grados (por omisión, los de la app al abrir).</summary>
    public static OrbitCamera Perspective(Aabb box, float aspect, float? azimuth = null, float? elevation = null) => Perspective([box], aspect, azimuth, elevation);

    /// <summary>Perspectiva ajustada a las cajas (las piezas y las placas por separado: su caja común está casi vacía en las esquinas).</summary>
    public static OrbitCamera Perspective(IReadOnlyList<Aabb> boxes, float aspect, float? azimuth = null, float? elevation = null)
    {
        var camera = new OrbitCamera();
        if (azimuth is { } a) camera.Yaw = a * MathF.PI / 180;
        if (elevation is { } e) camera.Pitch = e * MathF.PI / 180;
        Fit(camera, boxes, aspect);
        return camera;
    }

    /// <summary>Cenital ortográfica, con la protoboard a lo ancho.</summary>
    public static OrbitCamera Top(Aabb box, float aspect) => Top([box], aspect);

    public static OrbitCamera Top(IReadOnlyList<Aabb> boxes, float aspect)
    {
        var camera = new OrbitCamera();
        camera.TopView();
        Fit(camera, boxes, aspect);
        return camera;
    }

    public static void Fit(OrbitCamera camera, Aabb box, float aspect) => Fit(camera, [box], aspect);

    /// <summary>Encuadra las esquinas de las cajas: centra en la imagen lo que proyectan (no el centro de la caja, que en perspectiva queda corrido) y pone la cámara a la distancia mínima a la que todas entran en <see cref="Fill"/> de la imagen.</summary>
    public static void Fit(OrbitCamera camera, IReadOnlyList<Aabb> boxes, float aspect)
    {
        ArgumentNullException.ThrowIfNull(camera);
        ArgumentNullException.ThrowIfNull(boxes);
        var points = boxes.SelectMany(b => Enumerable.Range(0, 8).Select(i => Corner(b, i))).ToList();
        camera.Target = (points.Aggregate(Vec3.Min) + points.Aggregate(Vec3.Max)) / 2;
        // Con una sola caja (--acercar), su centro: el margen vacío de delante proyectaría grande y descentraría la pieza.
        for (int pass = 0; pass < (boxes.Count > 1 ? 4 : 0); pass++)
        {
            FitDistance(camera, points, aspect);
            var projection = camera.View * camera.Projection(aspect);
            var ndc = points.Select(p => System.Numerics.Vector4.Transform(new System.Numerics.Vector4(p, 1), projection)).Select(c => new System.Numerics.Vector2(c.X / c.W, c.Y / c.W)).ToList();
            var middle = (ndc.Aggregate(System.Numerics.Vector2.Min) + ndc.Aggregate(System.Numerics.Vector2.Max)) / 2;
            float halfHeight = camera.Distance * MathF.Tan(camera.FieldOfView / 2);
            var view = camera.View;
            var right = new Vec3(view.M11, view.M21, view.M31);
            var up = new Vec3(view.M12, view.M22, view.M32);
            camera.Target += right * (middle.X * halfHeight * aspect) + up * (middle.Y * halfHeight);
        }

        FitDistance(camera, points, aspect);
    }

    private static Vec3 Corner(Aabb box, int i)
    {
        var (min, max) = (box.Min.ToNumerics(), box.Max.ToNumerics());
        return new Vec3((i & 1) == 0 ? min.X : max.X, (i & 2) == 0 ? min.Y : max.Y, (i & 4) == 0 ? min.Z : max.Z);
    }

    /// <summary>Con el objetivo fijo, la distancia mínima a la que todos los puntos entran en <see cref="Fill"/> de la imagen.</summary>
    private static void FitDistance(OrbitCamera camera, List<Vec3> points, float aspect)
    {
        camera.Distance = 1;
        float tan = MathF.Tan(camera.FieldOfView / 2) * Fill;
        float distance = 0;
        foreach (var point in points)
        {
            var corner = Vec3.Transform(point, camera.View);
            // Con la cámara a 1 del objetivo, la esquina queda a -corner.Z del ojo: toward es lo que se le acerca desde el objetivo.
            float toward = 1 + corner.Z;
            float size = MathF.Max(MathF.Abs(corner.X) / aspect, MathF.Abs(corner.Y)) / tan;
            distance = MathF.Max(distance, MathF.Max(camera.Orthographic ? size : size + toward, toward + 2 * OrbitCamera.Near));
        }

        camera.Distance = Math.Clamp(distance, OrbitCamera.MinDistance, OrbitCamera.MaxDistance);
    }
}
