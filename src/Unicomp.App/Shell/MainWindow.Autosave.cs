// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Microsoft.UI.Dispatching;
using Rodaje.App.Services;
using Rodaje.App.Services.Crashes;
using Unicomp.App.Services.Autosave;

namespace Unicomp.App.Shell;

/// <summary>
/// Autoguardado (diseno.md §3.8): cada <c>AutosaveMinutes</c> el temporizador pide a <c>DocumentSession</c> la copia; al
/// abrir un archivo (o al arrancar sin él) con una copia más nueva, el InfoBar ofrece Recuperar o Descartar; Guardar y
/// «No guardar» la borran. Prioridad real por los apagones.
/// </summary>
internal sealed partial class MainWindow
{
    // Vive fuera del documento porque Inicio (Recientes) la consulta aunque no haya catálogo.
    private readonly AutosaveStore _autosave = new(AutosaveStore.DefaultFolder);
    private DispatcherQueueTimer? _autosaveTimer;

    private void SetUpAutosave()
    {
        _autosaveTimer = UiTimers.Create(DispatcherQueue);
        _autosaveTimer.Tick += UiTimers.Guarded(() => UiTask.Run(AutosaveAsync()));
        ApplyAutosaveInterval();
    }

    /// <summary>Lleva <c>AutosaveMinutes</c> al temporizador (al arrancar y al guardar Preferencias); la cuenta empieza de cero.</summary>
    private void ApplyAutosaveInterval()
    {
        if (_autosaveTimer is not { } timer)
        {
            return;
        }

        timer.Stop();
        timer.Interval = AutosaveStore.Interval(_settings.Current.AutosaveMinutes);
        timer.Start();
    }

    /// <summary>Copia el montaje si hay cambios sin guardar y distintos de la última copia; <c>true</c> si escribió.</summary>
    private async Task<bool> AutosaveAsync()
    {
        if (_document is not { } document)
        {
            return false;
        }

        try
        {
            return await document.WriteAutosaveAsync();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        {
            App.WriteError(ex.ToString());
            Notify(NotificationSeverity.Warning, "No se pudo autoguardar", Services.Notifications.ErrorText.Of(ex));
            return false;
        }
    }

    /// <summary>Si hay una copia más nueva que el documento abierto, «Recuperable» con Recuperar / Descartar; la copia queda apartada hasta decidir.</summary>
    private void OfferRecovery()
    {
        if (_document is not { } document || document.RecoverableCopy() is not { } when)
        {
            return;
        }

        string? path = document.Path;
        Notify(NotificationSeverity.Warning, "Recuperable", $"Hay una copia de «{document.Name}» de las {when:HH:mm} con cambios que no se guardaron.",
            new NotificationAction("Recuperar", () => Recover(path)),
            new NotificationAction("Descartar", () => document.Autosave.DiscardHeld(path)));
    }

    /// <summary>Carga la copia sobre el documento si sigue siendo el ofrecido y lo deja con cambios: Guardar lo escribe donde estaba.</summary>
    private void Recover(string? path)
    {
        try
        {
            if (_document?.Recover(path) == true)
            {
                Refresh("Copia recuperada: guarda para conservarla.");
                if (_document.Editor.Notice is { } notice)
                {
                    Notify(NotificationSeverity.Warning, "La copia abrió con cambios", notice);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or System.Text.Json.JsonException or FormatException or KeyNotFoundException)
        {
            App.WriteError(ex.ToString());
            Notify(NotificationSeverity.Error, "No se pudo recuperar la copia", Services.Notifications.ErrorText.Of(ex));
        }
    }
}
