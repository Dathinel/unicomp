// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Microsoft.UI.Xaml.Controls;
using XamlCanvas = Microsoft.UI.Xaml.Controls.Canvas;

namespace Unicomp.App.Views.Timeline;

/// <summary>
/// Un lienzo del panel de animación que puede tener el foco: con él, las teclas de Blender (I, Espacio, flechas, M…) mandan sobre las
/// globales (<c>KeyboardShortcutHost</c> lo trata como el lienzo del montaje y la ventana pone el contexto <c>anim</c>).
/// </summary>
internal sealed partial class TimelineSurface : XamlCanvas
{
    public TimelineSurface()
    {
        IsTabStop = true;
        UseSystemFocusVisuals = false;
    }
}
