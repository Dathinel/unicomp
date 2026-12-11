// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

namespace Unicomp.Core.Camera;

/// <summary>
/// Una cámara del montaje: su óptica (<see cref="CameraSpec"/>), de dónde saca la escena y la pose (<c>scene</c>, que lo mira todo en el
/// momento de pedir el cuadro) y el <see cref="CameraFeed"/> donde deja los JPEG. Entrega cuadros al ritmo de su tiempo virtual: si la
/// simulación va a ×0,2 el programa del PC recibe 6 cuadros por segundo de pared, como con una webcam lenta.
/// </summary>
public sealed class VirtualCamera(string name, CameraSpec spec, Func<(IReadOnlyList<RenderItem> Items, CameraPose Pose)?> scene)
{
    private double _next;

    public string Name { get; } = name;

    public CameraSpec Spec { get; } = spec;

    public CameraRenderer Renderer { get; } = new(spec);

    public CameraFeed Feed { get; } = new();

    /// <summary>Cuadros sacados desde el principio.</summary>
    public long Frames { get; private set; }

    /// <summary>Saca un cuadro ahora y lo publica; false si la escena no está disponible (todavía no hay montaje).</summary>
    public bool Capture()
    {
        if (scene() is not { } view) return false;
        Feed.Publish(Renderer.RenderJpeg(view.Items, view.Pose, Frames));
        Frames++;
        return true;
    }

    /// <summary>¿Toca un cuadro en el instante virtual <paramref name="seconds"/>? Si toca, avanza el siguiente (los cuadros que se pasaron se pierden, como en una webcam).</summary>
    public bool Due(double seconds)
    {
        if (seconds < _next) return false;
        _next = Math.Max(_next + 1 / Spec.Fps, seconds - 0.5 / Spec.Fps);
        return true;
    }

    /// <summary>La simulación se rearmó: el reloj virtual vuelve a 0.</summary>
    public void Reset() => _next = 0;
}
