// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Numerics;
using Unicomp.Core.Camera;

namespace Unicomp.Core.Catalog;

/// <summary>
/// La óptica de una pieza que lleva una cámara (el bloque <c>camera</c> de <c>build/electrico.json</c>, §6.1 de diseno-micros-fisica.md):
/// dónde está la lente en el modelo (el pivote <see cref="Lens"/> del GLB), hacia dónde mira y cuál es el arriba de la imagen en el marco de
/// la pieza (y arriba, como el catálogo), y la focal, el sensor y la resolución de su hoja de datos.
/// </summary>
public sealed record CameraCard
{
    /// <summary>Nombre del pivote del catálogo donde está la óptica.</summary>
    public string Lens { get; init; } = "optica";

    public IReadOnlyList<float> Forward { get; init; } = [0, -1, 0];

    public IReadOnlyList<float> Up { get; init; } = [0, 0, -1];

    public double FocalMm { get; init; } = 4;

    public double SensorWidthMm { get; init; } = 3.63;

    public double SensorHeightMm { get; init; } = 2.04;

    public int Width { get; init; } = 1280;

    public int Height { get; init; } = 720;

    public double Fps { get; init; } = 30;

    public int JpegQuality { get; init; } = 85;

    /// <summary>De qué cámara real salen las cifras.</summary>
    public string? Source { get; init; }

    public CameraSpec ToSpec() => new()
    {
        FocalMm = FocalMm,
        SensorWidthMm = SensorWidthMm,
        SensorHeightMm = SensorHeightMm,
        Width = Width,
        Height = Height,
        Fps = Fps,
        JpegQuality = JpegQuality,
    };

    /// <summary>Métodos y no propiedades: el generador de JSON no debe ver <c>System.Numerics.Vector3</c> (choca con el <c>Vector3</c> del catálogo).</summary>
    public Vector3 ForwardVector() => new(Forward[0], Forward[1], Forward[2]);

    public Vector3 UpVector() => new(Up[0], Up[1], Up[2]);
}
