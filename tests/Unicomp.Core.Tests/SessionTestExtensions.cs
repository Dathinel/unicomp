// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Editor;

namespace Unicomp.Core.Tests;

internal static class SessionTestExtensions
{
    /// <summary>Espera a que lleguen los avisos y el progreso de la guía (C1). Bloquear aquí no interbloquea: el Task es cálculo puro sin contexto de sincronización.</summary>
    public static void Settle(this EditorSession session) => session.Analysis.GetAwaiter().GetResult();
}
