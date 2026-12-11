// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Diagnostics;
using Rodaje.App.Services;
using Unicomp.App.Services;
using Unicomp.App.Services.Micros;
using Unicomp.Core.Progress;

namespace Unicomp.App.Shell;

/// <summary>
/// Los micros emulados en la ventana (F1.6–F1.7): elegir el programa de un ESP32, compilarlo con arduino-cli desde un botón (o al
/// pulsar Simular si su sketch cambió), cargarlo en su módulo y simular; el monitor serie es la pestaña Micro del banco.
/// </summary>
internal sealed partial class MainWindow
{
    // Vive lo que la ventana: su Job Object se cierra con el proceso y Windows mata entonces los emuladores que queden.
    private ModuleMcuHost? _micros;
    private MicroBench? _microBench;
    private bool _codeHooked;
    private SerialSocketBridge? _serialBridge;
    private Unicomp.Core.Editor.LiveSimulation? _bridgedLive;

    /// <summary>Los puertos TCP de los micros con programa del montaje (en cada lectura en vivo; no hace nada si no cambiaron).</summary>
    private void SyncSerialBridge()
    {
        if (_serialBridge is null || Session is not { } s) return;
        _serialBridge.Sync([.. MicroBench.Micros(s.Views.Circuit, s.Views.Catalog).Where(m => m.Firmware is not null).Select(m => m.Reference)]);
    }

    /// <summary>Del clic a la primera salida serie del micro en la última «Compilar y cargar» (F1.7: menos de 15 s la primera vez).</summary>
    private TimeSpan? _lastClickToRunning;

    private void EnsureMicros(Unicomp.Core.Editor.EditorSession session)
    {
        // La carpeta del módulo y la de arduino-cli se leen de Preferencias en cada uso.
        _micros ??= new ModuleMcuHost(() => McuModuleLocator.FindEsp32(_settings.Current.Esp32ModuleFolder));
        _microBench ??= new MicroBench(_micros, () => _settings.Current.ArduinoCli, Path.Combine(AppDataPaths.Root, "micros"));
        session.Live.Micros ??= _micros;
        Bench.AttachMicros(_microBench);
        ArduinoDaemon.Job ??= _micros.Job;
        Inspector.KillMicro ??= reference => { if (_micros?.Micro(reference) is not { } m) return false; m.Kill(); return true; };
        // La UART0 de cada micro en un puerto TCP local (§3.5): pyserial, Thonny o PuTTY sin puerto COM virtual.
        _serialBridge ??= new SerialSocketBridge((reference, bytes) => Session?.Live.SendSerial(reference, bytes) ?? false);
        if (!ReferenceEquals(_bridgedLive, session.Live))
        {
            if (_bridgedLive is { } old) old.UartOutput -= _serialBridge.Output;
            session.Live.UartOutput += _serialBridge.Output;
            _bridgedLive = session.Live;
        }

        Canvas.Code.Bridge = _serialBridge;
        // La pestaña Código (F2.4) compila con la misma caché y carga por el mismo camino; los sketches de dentro del montaje se sacan a su carpeta de trabajo.
        _microBench.Folder = firmware => Canvas.Code.FolderOf(firmware);
        Canvas.Code.Bench = _microBench;
        Canvas.Code.WindowHandle = _hwnd;
        Canvas.Code.LoadAndRun ??= (reference, progress) => CompileAndRunAsync(reference, null, progress);
        Canvas.Code.StartDebugging ??= (reference, optimize) => StartDebuggingAsync(reference, optimize);
        if (!_codeHooked)
        {
            // Doble clic en un micro del 3D abre su código (diseno-micros-fisica.md §3.1).
            _codeHooked = true;
            Canvas.Assembly.DoubleTapped += (_, _) =>
            {
                if (Session is { Selected: { } selected } s && MicroBench.Micros(s.Views.Circuit, s.Views.Catalog).Any(m => m.Reference == selected))
                {
                    SetView(Services.Settings.CanvasView.Code);
                    Canvas.Code.Select(selected);
                }
            };
        }
    }

    /// <summary>Simular con micros cuyo programa no está cargado (o cambió desde entonces): primero se compila.</summary>
    private bool StartNeedsCompile(Unicomp.Core.Editor.EditorSession session) =>
        !session.Live.Running && _microBench is { Busy: false } bench && bench.Stale(session.Views.Circuit, session.Views.Catalog).Count > 0;

    /// <summary>«Programa…»: el sketch (.ino) del micro de la pestaña Micro, guardado en el montaje; después compila y simula.</summary>
    private async Task ChooseProgramAsync()
    {
        if (Session is not { } session) return;
        EnsureMicros(session);
        OpenInstrument("micro", null);
        if (Bench.MicroTarget is not { } target)
        {
            Hint("El montaje no tiene ningún micro: pon uno (NodeMCU-32S, DevKit, Uno, Nano, Mega o Pico) para darle programa.");
            return;
        }

        string? current = session.Views.Circuit.Component(target).Firmware;
        string? folder = current is not null ? Path.GetDirectoryName(ArduinoCli.SketchFolder(current)) : _settings.Current.LastExportFolder;
        if (FileDialogs.Open(_hwnd, $"Programa de {target} (sketch de Arduino)", ".ino", folder) is not { } ino) return;
        session.SetFirmware(target, ArduinoCli.SketchFolder(ino));
        await CompileAndRunAsync(target);
    }

    /// <summary>
    /// «Compilar y cargar» (o Simular con programas sin cargar): compila lo que haga falta (con caché), carga cada imagen en su micro,
    /// rearma y simula, y mide del clic a la primera salida serie. <paramref name="only"/> null: todos los que hacen falta.
    /// </summary>
    private Task<bool> CompileAndRunAsync(string? only, Action<string>? log = null, IOperationReporter? progress = null)
    {
        // Con barra propia si nadie la trae (Simular con programas sin cargar, «Programa…»); desde Código, la de Verificar sigue.
        if (progress is not null || _services is not { } services) return CompileAndRunCoreAsync(only, log, progress ?? SilentReporter.Instance);
        return RunWithProgressAsync(services, only, log);
    }

    private async Task<bool> RunWithProgressAsync(EditorServices services, string? only, Action<string>? log)
    {
        try
        {
            return await services.Progress.RunAsync("Compilando y cargando el programa", CompilePlans.CompileAndLoad, reporter => CompileAndRunCoreAsync(only, log, reporter));
        }
        catch (OperationCanceledException)
        {
            Hint("Compilación cancelada.");
            return false;
        }
    }

    private async Task<bool> CompileAndRunCoreAsync(string? only, Action<string>? log, IOperationReporter progress)
    {
        if (Session is not { } session) return false;
        EnsureMicros(session);
        var bench = _microBench!;
        if (bench.Busy) return false;
        if (Canvas.Code.ReplBusy)
        {
            Hint("Un micro está ocupado con su REPL en crudo (subiendo o leyendo archivos): espera a que acabe para cargar.");
            return false;
        }

        var clock = Stopwatch.StartNew();
        var circuit = session.Views.Circuit;
        var catalog = session.Views.Catalog;
        var micros = only is null ? bench.Stale(circuit, catalog) : [.. MicroBench.Micros(circuit, catalog).Where(m => m.Reference == only)];
        if (micros.Count == 0)
        {
            Hint("El montaje no tiene ningún micro con programa.");
            return false;
        }

        if (micros.FirstOrDefault(m => m.Firmware is null) is { } bare)
        {
            OpenInstrument("micro", $"{bare.Reference} no tiene programa: «Programa…» en la pestaña Micro del banco para elegir su sketch (.ino).");
            return false;
        }

        log?.Invoke("pausa");
        bool wasRunning = session.Live.Running;
        session.Live.Pause();
        OpenInstrument("micro", null);
        log?.Invoke("compilando");
        try
        {
            foreach (var micro in micros)
            {
                Refresh($"Compilando {Path.GetFileName(ArduinoCli.SketchFolder(micro.Firmware!))} para {micro.Reference} con arduino-cli…");
                var build = await bench.BuildAndLoadAsync(micro, catalog.Get(micro.DefinitionId), progress: progress, cancellationToken: progress.Cancellation);
                if (!build.Ok)
                {
                    Notify(NotificationSeverity.Error, $"El programa de {micro.Reference} no compiló", build.Message);
                    Refresh(build.Message);
                    return false;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Cancelar la compilación deja la simulación como estaba (no cargó nada nuevo).
            if (wasRunning) session.Live.Run();
            throw;
        }

        log?.Invoke($"cargado: {bench.Status}");
        progress.Phase(CompilePlans.Start.Key);
        session.Live.Reset();
        session.Live.Run();
        Refresh(bench.Status);
        log?.Invoke("simulando");
        string first = micros[0].Reference;
        progress.Detail($"esperando la primera línea del serie de {first}");
        // Los 60 s cuentan desde la carga, no desde el clic: una compilación completa lenta no debe comerse la espera.
        var waiting = Stopwatch.StartNew();
        while (waiting.Elapsed < TimeSpan.FromSeconds(60) && session.Live.Running && session.Live.Serial(first).Length == 0 && session.Live.Snapshot?.Warnings.Any(w => w.Code is "MICRO_SIN_ABRIR" or "MICRO_CERRADO") != true)
        {
            await Task.Delay(50, progress.Cancellation);
            log?.Invoke($"t = {session.Live.Snapshot?.Time ?? 0:0.000} s, {session.Live.Serial(first).Length} caracteres");
        }
        bool running = session.Live.Serial(first).Length > 0;
        if (running) _lastClickToRunning = clock.Elapsed;
        Refresh(running ? $"{bench.Status} {first} corriendo a los {clock.Elapsed.TotalSeconds:0.0} s del clic." : $"{bench.Status} {first} no arrancó: mira sus avisos.");
        return running;
    }
}
