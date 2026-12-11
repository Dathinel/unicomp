// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Rodaje.App.Services;
using Unicomp.App.Services.Micros;
using Unicomp.Core.Cosim;
using Unicomp.Core.Progress;

namespace Unicomp.App.Shell;

/// <summary>
/// Depurar el programa de un micro (F3, diseno-micros-fisica.md §3.6): compila (o toma de la caché, con su ELF), carga, rearma con
/// el gdbstub abierto en ese micro, simula y conecta el gdb de Espressif. La pestaña Código lleva la sesión (barra, paneles, teclas).
/// </summary>
internal sealed partial class MainWindow
{
    private bool _slowFirmwareShown;

    /// <summary>
    /// La barra de «primera vez por sesión» del §2.4.5: un firmware cuyo <c>loop()</c> no duerme hace ir la emulación a ×0,15, y eso es
    /// lo normal, no una avería. Una vez por sesión, con «No volver a mostrar».
    /// </summary>
    private void NotifySlowFirmware(string micro, string speed)
    {
        if (_slowFirmwareShown || _settings.Current.HideSlowFirmwareNotice) return;
        _slowFirmwareShown = true;
        Notify(NotificationSeverity.Informational, $"{micro} va a {speed} del tiempo real",
            $"El firmware de {micro} no duerme, así que la emulación del ESP32 va a {speed} del tiempo real. Lo que mide el firmware y lo que marcan los instrumentos es exacto; solo va más lento. Si loop() espera con delay(), la simulación va más rápido.",
            new NotificationAction("No volver a mostrar", () => _settings.Current.HideSlowFirmwareNotice = true));
    }
    private async Task<McuDebugSession?> StartDebuggingAsync(string reference, bool optimize)
    {
        if (_services is not { } services) return null;
        try
        {
            // Una sola barra de compilar a conectar: lo que antes decía «Conectando» sin más y tardaba minutos (diseno-progreso.md).
            return await services.Progress.RunAsync($"Depurando {reference}", CompilePlans.Debug, progress => StartDebuggingCoreAsync(reference, optimize, progress));
        }
        catch (OperationCanceledException)
        {
            if (_micros is not null) _micros.DebugReference = null;
            Hint("Depuración cancelada.");
            return null;
        }
    }

    private async Task<McuDebugSession?> StartDebuggingCoreAsync(string reference, bool optimize, IOperationReporter progress)
    {
        if (Session is not { } session) return null;
        EnsureMicros(session);
        var bench = _microBench!;
        if (bench.Busy) return null;
        var micro = MicroBench.Micros(session.Views.Circuit, session.Views.Catalog).FirstOrDefault(m => m.Reference == reference);
        if (micro?.Firmware is null)
        {
            Hint($"{reference} no tiene programa: créalo o enlázalo en la pestaña Código.");
            return null;
        }

        bool wasRunning = session.Live.Running;
        session.Live.Pause();
        Refresh($"Compilando {Path.GetFileName(bench.Folder(micro.Firmware))} para depurar…" + (optimize ? " (con -Og la primera vez compila el núcleo aparte y tarda)" : ""));
        FirmwareBuild build;
        try
        {
            build = await bench.BuildAndLoadAsync(micro, session.Views.Catalog.Get(micro.DefinitionId), optimizeForDebug: optimize, progress: progress, cancellationToken: progress.Cancellation);
        }
        catch (OperationCanceledException)
        {
            // Cancelar mientras compila deja la simulación como estaba.
            if (wasRunning) session.Live.Run();
            throw;
        }

        if (!build.Ok || _micros!.Image(reference) is not { } image)
        {
            Notify(NotificationSeverity.Error, $"El programa de {reference} no compiló", build.Message);
            return null;
        }

        _micros.DebugReference = reference;
        progress.Phase(CompilePlans.Start.Key);
        var previous = _micros.Micro(reference);
        var previousAvr = _micros.Avr(reference);
        var previousRp2040 = _micros.Rp2040(reference);
        var previousStm32 = _micros.Stm32(reference);
        session.Live.Reset();
        session.Live.Run();
        Refresh($"Conectando el depurador con {reference}: gdb lee los símbolos del programa (con el equipo cargado tarda unos minutos)…");
        try
        {
            // La carpeta de verdad (la de trabajo, si el sketch va dentro del montaje): micro.Firmware solo es el nombre lógico («codigo/U1/…»).
            return await McuDebugSession.StartAsync(_micros, session.Live, reference, ArduinoCli.Elf(image), bench.Folder(micro.Firmware), progress, previous, previousAvr, previousRp2040, previousStm32, emulated: () => _micros.Emulated(session.Views.Circuit, session.Views.Catalog).Contains(reference), cancel: progress.Cancellation);
        }
        catch (Exception e) when (e is InvalidOperationException or TimeoutException or IOException or Unicomp.Core.Debug.MiException or System.ComponentModel.Win32Exception)
        {
            _micros.DebugReference = null;
            Notify(NotificationSeverity.Error, $"No se pudo depurar {reference}", Services.Notifications.ErrorText.Of(e));
            return null;
        }
    }
}
