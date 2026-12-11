// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Diagnostics;
using Unicomp.App.Services.Micros;
using Unicomp.App.Views.Canvas;
using Unicomp.Core.Circuit;
using Unicomp.Core.Debug;
using Unicomp.Core.Editor;
using Unicomp.Core.Nets;

namespace Unicomp.App.Shell;

/// <summary>
/// Autoprueba F3: con la estación y su firmware cargados, la pestaña Código depura de verdad (F5 por la misma acción que la tecla):
/// un punto de parada condicional y con contador en la ISR del viento, el micro para en él, <c>dt_previo</c> es el periodo de los
/// pulsos del KY-024, el mundo queda quieto en ese instante (el osciloscopio, con la sonda en G27) y Mayús+F5 lo suelta.
/// </summary>
internal sealed partial class MainWindow
{
    private async Task<string> SelfTestDebugAsync(string dist, EditorSession session, string micro, Action<string> log)
    {
        if (XtensaGdb.Find(ArduinoToolchain.Detect(_settings.Current.ArduinoCli)?.ConfigFile) is null) return "depurador: omitida, falta xtensa-esp-elf-gdb (viene con el núcleo esp32)\n";
        if (_micros!.Micro(micro) is { SupportsDebug: false }) return "depurador: omitida, el módulo del ESP32 no trae el parche 0005 (build\\compilar-qemu-esp32.ps1)\n";
        session.Live.Pause();
        var ky = session.Views.Circuit.Components.First(c => c.DefinitionId == "KY-024").Reference;
        double hz = session.StimulusOf(ky) ?? throw new InvalidDataException("Autoprueba: el KY-024 de la estación no tiene estímulo.");
        session.ScopeProbes[0] = new Terminal(new PinRef(micro, "G27"), null);
        OpenInstrument("osciloscopio", null);
        Invoke("view.code");
        await Task.Delay(300);
        var code = Canvas.Code;
        code.Select(micro);
        string ino = code.FolderOf(session.Views.Circuit.Component(micro).Firmware!);
        int line = Array.FindIndex(File.ReadAllLines(Path.Combine(ino, "estacion_meteo.ino")), l => l.Trim() == "dt_previo = dt;");
        if (line < 0 || !code.SetBreakpoint("estacion_meteo.ino", line, "dt_previo > 0", 3))
            throw new InvalidDataException("Autoprueba: no se pudo poner el punto de parada en «dt_previo = dt;».");

        var clock = Stopwatch.StartNew();
        log("depurar (F5)");
        Invoke("debug.start");
        while (code.DebugSession?.Debugger is not { State: DebugState.Stopped, LastStop.Reason: "breakpoint-hit" })
        {
            if (clock.Elapsed > TimeSpan.FromSeconds(20) && !code.DebugStarting && code.DebugSession is null) throw new InvalidDataException($"Autoprueba: el depurador no arrancó: {Notification.Title}: {Notification.Message} ({HintText.Text}).");
            if (clock.Elapsed > TimeSpan.FromMinutes(8)) throw new InvalidDataException($"Autoprueba: el depurador no paró en la ISR del viento ({code.DebugSession?.Debugger.State}, {code.DebugSession?.Debugger.LastStop}, puntos {string.Join("; ", code.DebugSession?.Debugger.Breakpoints.Select(b => $"{b.Id} {b.Function} {b.Line} {b.Hits} veces") ?? [])}, t = {session.Live.Snapshot?.Time} s; {Notification.Title}: {Notification.Message}; {HintText.Text}).");
            // El osciloscopio vuelve a poner su sonda tras rearmar (lo hace en cada refresco; aquí, sin esperar al de la ventana).
            Bench.Scope.Tick();
            await Task.Delay(100);
        }
        var debug = code.DebugSession!;
        var stop = debug.Debugger.LastStop!;
        log($"parado: {stop.Describe()} a los {clock.Elapsed.TotalSeconds:0.0} s");
        ulong dt = await debug.Debugger.EvaluateNumberAsync("dt_previo") ?? 0;
        double expected = 1e6 / hz;
        while (session.Live.Halt is null && clock.Elapsed < TimeSpan.FromMinutes(9)) await Task.Delay(50);
        var halt = session.Live.Halt ?? throw new InvalidDataException("Autoprueba: el micro paró y el mundo no se congeló.");
        double t0 = session.Live.Snapshot!.Time;
        await Task.Delay(1500);
        double t1 = session.Live.Snapshot!.Time;
        Bench.Scope.Tick();
        Refresh();
        await Task.Delay(300);
        byte[] pixels = CaptureWindow(out int w, out int h);
        File.WriteAllBytes(Path.Combine(dist, "autoprueba-depurador.png"), await PngImage.EncodeAsync(pixels, w, h));

        var problems = new List<string>();
        if (stop.Function is not { } fn || !fn.StartsWith("isrViento", StringComparison.Ordinal)) problems.Add($"paró en {stop.Function}");
        if (Math.Abs(dt - expected) > expected * 0.01) problems.Add($"dt_previo = {dt} µs y el periodo es {expected:0} µs");
        if (t0 != t1 || Math.Abs(t0 - halt.Seconds) > 1e-9) problems.Add($"el mundo siguió (t {t0} → {t1}, parada en {halt.Seconds})");
        var scope = session.Live.Scope.Snapshot([0], halt.SamplesAhead)[0];
        if (scope.Length == 0 || scope[^1] < 2.5) problems.Add("el osciloscopio no acaba justo antes del flanco de bajada de G27");

        Invoke("debug.stop");
        for (int i = 0; i < 100 && code.DebugSession is not null; i++) await Task.Delay(50);
        session.Live.Pause();
        if (problems.Count > 0) throw new InvalidDataException($"Autoprueba: depurador: {string.Join("; ", problems)}.");
        var es = Unicomp.Core.Mechanics.SpanishNumbers.Culture;
        return string.Create(es, $"depurador: F5 en la pestaña Código, parado en {stop.Function} ({Path.GetFileName(stop.File)}:{stop.Line}) con «dt_previo > 0» y contador 3 a los {clock.Elapsed.TotalSeconds:0.0} s; dt_previo = {dt} µs (periodo {expected:0} µs); mundo quieto en t = {halt.Seconds:0.000000} s y osciloscopio hasta ese instante; captura autoprueba-depurador.png\n");
    }
}
