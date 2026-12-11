// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

namespace Unicomp.App.Views.Canvas.Logic;

/// <summary>
/// Quién refresca las lecturas de la simulación (tiempo de la barra de estado, banco, inspector): el 3D en cada cuadro
/// que pinta o, cuando está oculto (vista Esquema), un temporizador propio.
/// </summary>
public static class LiveReadout
{
    public static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(100);

    public static bool NeedsTimer(bool running, bool assemblyPainting) => running && !assemblyPainting;
}
