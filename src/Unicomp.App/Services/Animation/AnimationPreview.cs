// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

namespace Unicomp.App.Services.Animation;

internal static class AnimationPreview
{
    public static async Task RunAsync(Func<Task> render, Action<string> report, CancellationToken token)
    {
        try { await render(); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) when (ex is InvalidDataException or IOException or InvalidOperationException or ArgumentException)
        { report("No se pudo preparar la vista previa: " + ex.Message); }
    }

    public static async Task FinishAsync(Task? preview)
    {
        if (preview is null) return;
        // UiTask ya informa los fallos inesperados; cerrar la vista previa no debe perder la elección del diálogo.
        try { await preview; }
        catch (Exception) { }
    }
}
