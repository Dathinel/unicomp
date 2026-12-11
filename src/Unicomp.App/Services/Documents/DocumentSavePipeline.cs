// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

namespace Unicomp.App.Services.Documents;

/// <summary>El guardado de código y montaje que comparten las dos rutas de cierre de Shell.</summary>
public static class DocumentSavePipeline
{
    public static async Task<SaveOutcome?> RunAsync(Func<Task<SaveOutcome>> save,
        CloseBudget? closing, Action pending, Action<Exception> failed)
    {
        ArgumentNullException.ThrowIfNull(save);
        closing?.Start();
        var saving = SaveAllAsync();
        return await DocumentSaveWait.WaitAsync(saving, closing?.Remaining, pending, failed);

        async Task<SaveOutcome> SaveAllAsync()
        {
            return await save();
        }
    }
}
