// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Editor;
using Unicomp.Core.Geometry;

namespace Unicomp.App.Views.Canvas.Logic;

/// <summary>Qué hace el ratón con la cámara del 3D mientras se mueve.</summary>
public enum CameraGesture
{
    None,
    Orbit,
    Pan,
}

/// <summary>
/// Traduce el ratón sobre el lienzo 3D a gestos de cámara, sin WinUI: el izquierdo orbita solo tras recorrer
/// <see cref="DragGesture.Threshold"/> (un clic con pulso no mueve la cámara); el derecho, el central o el izquierdo con Mayús o Mano desplazan
/// desde el primer píxel. La decisión «clic o arrastre» es la de <paramref name="gesture"/>, la misma que usa
/// <see cref="EditorSession"/> para la pieza bajo el ratón: nunca deciden distinto.
/// </summary>
public sealed class PointerGestures(DragGesture gesture)
{
    private Point2 _last;
    public bool HandMode { get; set; }

    public void Press(Point2 at)
    {
        _last = at;
        gesture.Press(at);
    }

    /// <summary>Devuelve el gesto y el desplazamiento desde el último movimiento, en píxeles.</summary>
    public (CameraGesture Gesture, float Dx, float Dy) Move(Point2 at, bool left, bool right, bool middle, bool shift = false)
    {
        float dx = at.X - _last.X, dy = at.Y - _last.Y;
        _last = at;
        if (!gesture.Pressed)
        {
            return (CameraGesture.None, dx, dy);
        }

        gesture.Move(at);
        if (right || middle || (left && (shift || HandMode)))
        {
            return (CameraGesture.Pan, dx, dy);
        }

        return (left && gesture.Dragged ? CameraGesture.Orbit : CameraGesture.None, dx, dy);
    }

    /// <summary>Desde el último <see cref="Press"/> el ratón recorrió más que el umbral (un clic derecho con arrastre no abre menú).</summary>
    public bool Dragged => gesture.Dragged;

    public void Release() => gesture.Release();

    /// <summary>Windows quitó la captura o canceló el puntero sin un «botón soltado» (Alt+Tab, un diálogo): la pulsación queda cerrada sin contar como clic. Devuelve si había gesto en curso que la sesión deba abortar (soltar el pulsador, limpiar el arrastre).</summary>
    public bool Cancel()
    {
        bool wasPressed = gesture.Pressed;
        gesture.Release();
        return wasPressed;
    }
}
