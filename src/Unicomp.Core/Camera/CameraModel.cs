// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using System.Numerics;
using Vec3 = System.Numerics.Vector3;

namespace Unicomp.Core.Camera;

/// <summary>
/// La cámara virtual (§6.1): la lente de un modelo de agujero con la distorsión de Brown–Conrady de OpenCV y el sensor con su
/// resolución, sus fps, su ruido y la compresión JPEG. Las medidas del sensor y de la focal van en mm como en las hojas de
/// datos; los píxeles son cuadrados si el sensor y la resolución guardan la misma proporción.
/// </summary>
public sealed record CameraSpec
{
    /// <summary>Distancia focal (mm).</summary>
    public double FocalMm { get; init; } = 4.0;

    public double SensorWidthMm { get; init; } = 3.63;

    public double SensorHeightMm { get; init; } = 2.04;

    public int Width { get; init; } = 1280;

    public int Height { get; init; } = 720;

    /// <summary>Cuadros por segundo del tiempo virtual.</summary>
    public double Fps { get; init; } = 30;

    /// <summary>Distorsión radial (k1, k2) y tangencial (p1, p2), como las que da <c>cv2.calibrateCamera</c>.</summary>
    public double K1 { get; init; }

    public double K2 { get; init; }

    public double P1 { get; init; }

    public double P2 { get; init; }

    /// <summary>Calidad JPEG (1–100).</summary>
    public int JpegQuality { get; init; } = 85;

    /// <summary>Ruido de lectura del sensor, en niveles de 0 a 255 (σ de una gaussiana); 0 = sensor ideal.</summary>
    public double ReadNoise { get; init; }

    /// <summary>Ruido de disparo: σ² = ShotNoise · nivel (en niveles de 0 a 255); 0 = sin él.</summary>
    public double ShotNoise { get; init; }

    /// <summary>Ganancia de exposición (1 = la escena tal cual).</summary>
    public double Exposure { get; init; } = 1;

    /// <summary>Submuestreo por lado para suavizar los bordes (2 = 4 muestras por píxel).</summary>
    public int Supersample { get; init; } = 2;

    /// <summary>Distancias focales en píxeles.</summary>
    public double Fx => FocalMm / SensorWidthMm * Width;

    public double Fy => FocalMm / SensorHeightMm * Height;

    /// <summary>Campo de visión horizontal (grados).</summary>
    public double HorizontalFovDegrees => 2 * Math.Atan(SensorWidthMm / (2 * FocalMm)) * 180 / Math.PI;

    public bool HasDistortion => K1 != 0 || K2 != 0 || P1 != 0 || P2 != 0;

    /// <summary>De coordenadas normalizadas sin distorsión a las de la imagen real (Brown–Conrady, y hacia abajo como en OpenCV).</summary>
    public (double X, double Y) Distort(double x, double y)
    {
        double r2 = x * x + y * y, radial = 1 + K1 * r2 + K2 * r2 * r2;
        return (x * radial + 2 * P1 * x * y + P2 * (r2 + 2 * x * x), y * radial + P1 * (r2 + 2 * y * y) + 2 * P2 * x * y);
    }

    /// <summary>La inversa de <see cref="Distort"/>, por iteración de punto fijo (la que usa <c>cv2.undistortPoints</c>).</summary>
    public (double X, double Y) Undistort(double xd, double yd)
    {
        double x = xd, y = yd;
        for (int i = 0; i < 12; i++)
        {
            double r2 = x * x + y * y, radial = 1 + K1 * r2 + K2 * r2 * r2;
            double dx = 2 * P1 * x * y + P2 * (r2 + 2 * x * x), dy = P1 * (r2 + 2 * y * y) + 2 * P2 * x * y;
            (x, y) = ((xd - dx) / radial, (yd - dy) / radial);
        }

        return (x, y);
    }

    /// <summary>
    /// Lo que un programa de visión necesita saber de la cámara, como lo daría una calibración (<c>cameraMatrix</c> y <c>distCoeffs</c> de
    /// OpenCV: el píxel (0, 0) tiene su centro en (0, 0), así que el punto principal es (W−1)/2, (H−1)/2).
    /// </summary>
    public string InfoJson(string name) => string.Create(CultureInfo.InvariantCulture,
        $"{{\"name\":\"{System.Text.Json.JsonEncodedText.Encode(name)}\",\"width\":{Width},\"height\":{Height},\"fps\":{Fps},\"fx\":{Fx:R},\"fy\":{Fy:R},\"cx\":{(Width - 1) / 2.0:R},\"cy\":{(Height - 1) / 2.0:R},\"distCoeffs\":[{K1:R},{K2:R},{P1:R},{P2:R},0],\"focalMm\":{FocalMm:R},\"sensorMm\":[{SensorWidthMm:R},{SensorHeightMm:R}],\"jpegQuality\":{JpegQuality}}}");
}

/// <summary>Dónde está la cámara y hacia dónde mira, en el mundo de la escena (metros, y arriba, mano derecha).</summary>
public readonly record struct CameraPose(Vec3 Position, Vec3 Forward, Vec3 Up)
{
    public static CameraPose LookAt(Vec3 position, Vec3 target, Vec3 up) => new(position, Vec3.Normalize(target - position), up);

    /// <summary>La derecha de la imagen.</summary>
    public Vec3 Right => Vec3.Normalize(Vec3.Cross(Forward, Up));

    /// <summary>El arriba de la imagen, ortogonal a la dirección de la vista.</summary>
    public Vec3 TrueUp => Vec3.Cross(Right, Forward);

    /// <summary>De un punto del mundo a las coordenadas de la cámara: x a la derecha, y arriba, z hacia delante.</summary>
    public Vec3 ToCamera(Vec3 world)
    {
        var d = world - Position;
        return new Vec3(Vec3.Dot(d, Right), Vec3.Dot(d, TrueUp), Vec3.Dot(d, Forward));
    }

    public Vec3 ToWorld(Vec3 camera) => Position + camera.X * Right + camera.Y * TrueUp + camera.Z * Vec3.Normalize(Forward);

    /// <summary>
    /// La pose de una pieza con lente: <paramref name="world"/> es la matriz de la pieza, <paramref name="lens"/> el punto de su óptica y
    /// <paramref name="forward"/> y <paramref name="up"/> las direcciones de la vista y del arriba de la imagen en el marco de la pieza.
    /// </summary>
    public static CameraPose OfPart(Matrix4x4 world, Vec3 lens, Vec3 forward, Vec3 up) =>
        new(Vec3.Transform(lens, world), Vec3.Normalize(Vec3.TransformNormal(forward, world)), Vec3.Normalize(Vec3.TransformNormal(up, world)));
}

/// <summary>Una malla con su matriz de mundo y su tinte: lo que la cámara ve de la escena (lo mismo que dibuja la GPU).</summary>
public readonly record struct RenderItem(Geometry.TriangleMesh Mesh, Matrix4x4 World, Vector4 Tint);
