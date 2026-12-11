// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Numerics;
using Microsoft.UI.Xaml;
using Unicomp.Core.Camera;
using Unicomp.Core.Geometry;

namespace Unicomp.App.Views.Canvas;

/// <summary>«Mirar por la cámara» (diseno-micros-fisica.md §6.1, F6): la vista 3D pasa a la de una cámara virtual del montaje, con el marco de su sensor.</summary>
internal sealed partial class Assembly3DView
{
    private (string Reference, CameraSpec Spec)? _through;

    /// <summary>La cámara por la que se mira ahora (su referencia); null si la vista es la de siempre.</summary>
    public string? LookingThrough => _through?.Reference;

    /// <summary>Pone la vista en la cámara (o, con null, vuelve a la órbita): la vista y el campo salen de su lente, y un marco enseña el sensor.</summary>
    public void LookThrough(CameraSource? camera)
    {
        if (camera is null)
        {
            if (_through is null) return;
            _through = null;
            Camera.Through = null;
            SensorFrame.Visibility = SensorLabel.Visibility = Visibility.Collapsed;
            _dirty = true;
            return;
        }

        var pose = camera.Pose;
        var view = Matrix4x4.CreateLookAt(pose.Position, pose.Position + pose.Forward, pose.TrueUp);
        float fov = (float)(2 * Math.Atan(camera.Spec.SensorHeightMm / (2 * camera.Spec.FocalMm)));
        Camera.Through = (view, fov, (float)camera.Spec.Width / camera.Spec.Height);
        _through = (camera.Reference, camera.Spec);
        SensorLabelText.Text = $"{camera.Reference} · {camera.Spec.Width}×{camera.Spec.Height} · f {camera.Spec.FocalMm:0.##} mm · {camera.Spec.HorizontalFovDegrees:0.#}°";
        _keepFit = null;
        _dirty = true;
        LayoutSensorFrame();
    }

    /// <summary>Mover la vista a mano (orbitar, desplazar, rueda, encuadrar) deja la cámara y vuelve a la órbita.</summary>
    public void ExitLookThrough() => LookThrough(null);

    /// <summary>El marco del sensor dentro del visor: con el alto manda el campo vertical de la cámara; si el visor es más estrecho que el sensor, manda el ancho.</summary>
    private void LayoutSensorFrame()
    {
        if (_through is not { } through) return;
        double width = Viewport.ActualWidth, height = Viewport.ActualHeight;
        if (width < 1 || height < 1) return;
        double aspect = (double)through.Spec.Width / through.Spec.Height;
        double frameWidth = width / height >= aspect ? height * aspect : width, frameHeight = width / height >= aspect ? height : width / aspect;
        double left = (width - frameWidth) / 2, top = (height - frameHeight) / 2;
        SensorFrame.Width = frameWidth;
        SensorFrame.Height = frameHeight;
        Microsoft.UI.Xaml.Controls.Canvas.SetLeft(SensorFrame, left);
        Microsoft.UI.Xaml.Controls.Canvas.SetTop(SensorFrame, top);
        Microsoft.UI.Xaml.Controls.Canvas.SetLeft(SensorLabel, left + 8);
        Microsoft.UI.Xaml.Controls.Canvas.SetTop(SensorLabel, top + 8);
        SensorFrame.Visibility = SensorLabel.Visibility = Visibility.Visible;
    }
}
