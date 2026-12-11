// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Geometry;

namespace Unicomp.Core.Editor;

/// <summary>
/// Una pulsación del ratón y la decisión «clic o arrastre», tomada una sola vez: en cuanto el puntero recorre más de
/// <see cref="Threshold"/> píxeles desde donde se pulsó es arrastre, aunque vuelva al origen. La comparten la cámara
/// (orbitar) y la sesión (mover piezas, clics) para que nunca decidan distinto.
/// </summary>
public sealed class DragGesture
{
    /// <summary>Píxeles que hay que recorrer para que una pulsación deje de ser un clic.</summary>
    public const float Threshold = 4;
    private Point2 _press;

    public bool Pressed { get; private set; }
    public bool Dragged { get; private set; }

    public void Press(Point2 at)
    {
        _press = at;
        Pressed = true;
        Dragged = false;
    }

    public void Move(Point2 at)
    {
        if (Pressed && !Dragged) Dragged = MathF.Abs(at.X - _press.X) + MathF.Abs(at.Y - _press.Y) > Threshold;
    }

    public void Release() => Pressed = false;
}
