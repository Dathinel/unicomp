// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Geometry;
using Unicomp.App.Services.Capture;
using Vec3 = System.Numerics.Vector3;

namespace Unicomp.App.Views.Guide.Logic;

/// <summary>Encuadre de las marcas del paso sin alejar una cámara que ya está cerca.</summary>
public static class GuideCamera
{
    public static void Show(OrbitCamera camera, IReadOnlyList<Vec3> marks, float aspect)
    {
        ArgumentNullException.ThrowIfNull(camera);
        ArgumentNullException.ThrowIfNull(marks);
        if (marks.Count == 0) return;
        var min = marks.Aggregate(Vec3.Min);
        var max = marks.Aggregate(Vec3.Max);
        // Quince milímetros de margen: se ve el sitio marcado con la placa de alrededor.
        var margin = new Vec3(0.015f);
        var box = new Aabb(Vector3.From(min - margin), Vector3.From(max + margin));
        float previous = camera.Distance;
        CaptureCamera.Fit(camera, box, aspect);
        camera.Distance = MathF.Min(previous, camera.Distance);
    }
}
