// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.App.Services.Documents;

namespace Unicomp.App.Shell;

internal sealed partial class MainWindow
{
    internal async Task CloseInBackgroundAsync()
    {
        if (_confirmingClose || _closed) return;
        _confirmingClose = true;
        var budget = new CloseBudget(CloseWait);
        budget.Start();
        try
        {
            await AutosaveAsync().WaitAsync(budget.Remaining);
            do
            {
                var drained = await Task.WhenAll(_document?.DrainAsync(budget.Remaining) ?? Task.FromResult(true),
                    Team.DrainAsync(budget.Remaining));
                if (drained.Any(done => !done))
                {
                    App.WriteError("Cierre de fondo aplazado: la cola de guardado sigue ocupada.");
                    return;
                }
            }
            while (_document?.Busy == true || Team.Busy);
            _allowClose = true;
            Close();
        }
        catch (TimeoutException)
        {
            App.WriteError("Cierre de fondo aplazado: el autoguardado no terminó dentro del plazo.");
        }
        finally { _confirmingClose = false; }

        async Task AutosaveAsync()
        {
            try
            {
                if (_document is { } document) await document.WriteAutosaveAsync();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                App.WriteError("No se pudo autoguardar al cerrar de fondo: " + ex.Message);
            }
        }
    }
}
