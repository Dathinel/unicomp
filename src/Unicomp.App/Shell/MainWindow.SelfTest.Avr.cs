// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Diagnostics;
using System.Globalization;
using Unicomp.App.Services.Micros;
using Unicomp.Core.Circuit;
using Unicomp.Core.Nets;

namespace Unicomp.App.Shell;

/// <summary>
/// Autoprueba del AVR (ronda F9): una placa Uno con un divisor en A0 y un LED en D13, su sketch compilado y cargado con la misma acción
/// que Ctrl+R (arduino-cli para arduino:avr:uno, el HEX en el ATmega328P propio), 3 s simulados: el monitor serie da lo que el MNA pone
/// en A0 (⌊V·1024/5V⌋) y el LED cambia cada 0,5 s. Sin arduino-cli, la línea dice qué falta y no falla.
/// </summary>
internal sealed partial class MainWindow
{
    private const string AvrSelfTestSketch = """
        // Autoprueba del AVR (F9): el LED de D13 cambia cada 0,5 s y la serie da lo que lee A0.
        int lecturas = 0;
        void setup() { Serial.begin(9600); pinMode(13, OUTPUT); }
        void loop() {
          lecturas = lecturas + 1;
          digitalWrite(13, (millis() / 500) % 2);
          Serial.println(analogRead(A0));
          delay(100);
        }
        """;

    private async Task<string> SelfTestAvrAsync(string dist)
    {
        if (ArduinoCli.Find(_settings.Current.ArduinoCli) is null) return "avr: omitida, falta arduino-cli\n";
        var session = Session!;
        session.Clear();
        static PinRef P(string reference, string pin) => new(reference, pin);
        string uno = session.Views.AddComponent("Placa_Uno_R3");
        string r1 = session.Views.AddComponent("Resistencia_10k", value: 10_000), r2 = session.Views.AddComponent("Resistencia_10k", value: 4_700);
        string rl = session.Views.AddComponent("Resistencia_10k", value: 220), led = session.Views.AddComponent("LED_5mm_Rojo");
        foreach (var (a, b) in new[]
        {
            (P(uno, "5V"), P(r1, "1")), (P(r1, "2"), P(uno, "A0")), (P(uno, "A0"), P(r2, "1")), (P(r2, "2"), P(uno, "GND")),
            (P(uno, "D13"), P(rl, "1")), (P(rl, "2"), P(led, "A")), (P(led, "K"), P(uno, "GND_2")),
        })
            session.Views.Connect3D(Terminal.Of(a), Terminal.Of(b), "amarillo");
        session.ViewsChanged();
        string folder = Path.Combine(dist, "autoprueba-avr", "autoprueba_avr");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "autoprueba_avr.ino"), AvrSelfTestSketch);
        session.SetFirmware(uno, folder);
        session.Analysis.Wait();
        EnsureMicros(session);
        var click = Stopwatch.StartNew();
        bool running = await CompileAndRunAsync(uno);
        double toRunning = click.Elapsed.TotalSeconds;
        if (!running || _microBench!.LastBuild is not { Ok: true })
            throw new InvalidDataException($"Autoprueba (AVR): el Uno no arrancó tras «Compilar y cargar»: {_microBench!.Status}\n{_microBench.LastBuild?.Log}");
        var live = session.Live;
        live.Pause();
        live.Reset();
        var wall = Stopwatch.StartNew();
        int changes = 0;
        bool? on = null;
        double? first = null, last = null;
        var snap = live.Advance(0.01);
        while (snap.Time < 3 - 1e-9)
        {
            snap = live.Advance(0.01);
            bool now = snap.Current(led) > 0.005;
            if (on is bool was && was != now)
            {
                changes++;
                first ??= snap.Time;
                last = snap.Time;
            }
            on = now;
        }
        double speed = 3 / wall.Elapsed.TotalSeconds;
        if (_micros!.Avr(uno) is not { Fault: null } avr) throw new InvalidDataException("Autoprueba (AVR): el Uno no se abrió en su núcleo o falló.");
        double a0 = snap.Voltage(P(uno, "A0"))!.Value - snap.Voltage(P(uno, "GND"))!.Value, vcc = snap.Voltage(P(uno, "5V"))!.Value - snap.Voltage(P(uno, "GND"))!.Value;
        int expected = (int)Math.Floor(a0 * 1024 / vcc);
        var lines = live.Serial(uno).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (lines.Length < 20 || lines.Skip(1).SkipLast(1).Any(l => l != expected.ToString(CultureInfo.InvariantCulture)))
            throw new InvalidDataException($"Autoprueba (AVR): la serie no da {expected} ({a0:0.000} V de {vcc:0.000} V): «{string.Join(" ", lines.Take(10))}»");
        // Cada 0,5 s desde el arranque: en 3 s, 5 cambios, el primero a los 0,5 s (más el paso de 10 ms y el cuanto).
        if (changes != 5 || first is not (>= 0.5 and < 0.52) || last is not (>= 2.5 and < 2.52))
            throw new InvalidDataException($"Autoprueba (AVR): el LED de D13 cambió {changes} veces (primera a {first} s, última a {last} s).");
        string debug = await SelfTestAvrDebugAsync(uno, folder);
        return debug + string.Create(CultureInfo.InvariantCulture,
            $"avr: Uno compilado y cargado con Ctrl+R en {toRunning:0.0} s; A0 = {a0:0.000} V → {expected} en {lines.Length} líneas; LED de D13 cambió {changes} veces cada 0,5 s; {avr.Counters.Instructions / 1e6:0.0} M instrucciones, ×{speed:0.00} del tiempo real con el MNA\n");
    }

    /// <summary>
    /// Depurar el Uno (F9) por la misma acción que F5: avr-gdb contra el gdbstub del AVR, punto de parada en «lecturas = lecturas + 1;»,
    /// el mundo quieto mientras está parado, la variable leída, un paso por encima y Mayús+F5. Sin avr-gdb, la línea dice qué falta.
    /// </summary>
    private async Task<string> SelfTestAvrDebugAsync(string uno, string folder)
    {
        if (AvrGdb.Find() is null) return "avr-depurador: omitida, falta avr-gdb (.entorno\\avr-gcc o UNICOMP_AVR_GDB)\n";
        var session = Session!;
        session.Live.Pause();
        Invoke("view.code");
        await Task.Delay(300);
        var code = Canvas.Code;
        code.Select(uno);
        int line = Array.FindIndex(File.ReadAllLines(Path.Combine(folder, "autoprueba_avr.ino")), l => l.Trim() == "lecturas = lecturas + 1;");
        if (line < 0 || !code.SetBreakpoint("autoprueba_avr.ino", line))
            throw new InvalidDataException("Autoprueba (AVR): no se pudo poner el punto de parada en «lecturas = lecturas + 1;».");
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Invoke("debug.start");
        while (code.DebugSession?.Debugger is not { State: Unicomp.Core.Debug.DebugState.Stopped, LastStop.Reason: "breakpoint-hit" })
        {
            if (clock.Elapsed > TimeSpan.FromSeconds(20) && !code.DebugStarting && code.DebugSession is null)
                throw new InvalidDataException($"Autoprueba (AVR): el depurador no arrancó: {Notification.Title}: {Notification.Message} ({HintText.Text}).");
            if (clock.Elapsed > TimeSpan.FromMinutes(4))
                throw new InvalidDataException($"Autoprueba (AVR): avr-gdb no paró en el punto de parada ({code.DebugSession?.Debugger.State}, {code.DebugSession?.Debugger.LastStop}; {Notification.Title}: {Notification.Message}).");
            await Task.Delay(100);
        }
        double toStop = clock.Elapsed.TotalSeconds;
        var debugger = code.DebugSession!.Debugger;
        var stop = debugger.LastStop!;
        ulong count = await debugger.EvaluateNumberAsync("lecturas") ?? 0;
        while (session.Live.Halt is null && clock.Elapsed < TimeSpan.FromMinutes(5)) await Task.Delay(20);
        double t0 = session.Live.Snapshot!.Time;
        await Task.Delay(500);
        bool frozen = t0 == session.Live.Snapshot!.Time;
        await debugger.StepOverAsync();
        for (int i = 0; i < 300 && debugger is not { State: Unicomp.Core.Debug.DebugState.Stopped, LastStop.Reason: "end-stepping-range" }; i++) await Task.Delay(50);
        int? stepped = debugger.LastStop?.Line;
        ulong after = await debugger.EvaluateNumberAsync("lecturas") ?? 0;
        Invoke("debug.stop");
        for (int i = 0; i < 100 && code.DebugSession is not null; i++) await Task.Delay(50);
        session.Live.Pause();
        var problems = new List<string>();
        if (stop.Line != line + 1) problems.Add($"paró en la línea {stop.Line} y no en la {line + 1}");
        if (!frozen) problems.Add("el mundo siguió con el micro parado");
        if (stepped is not int l || l <= line + 1) problems.Add($"el paso dejó la línea {stepped}");
        if (after != count + 1) problems.Add($"lecturas pasó de {count} a {after} en un paso");
        if (problems.Count > 0) throw new InvalidDataException($"Autoprueba (AVR): depurador: {string.Join("; ", problems)}.");
        return string.Create(CultureInfo.InvariantCulture,
            $"avr-depurador: F5 con avr-gdb, parado en {stop.Function} (autoprueba_avr.ino:{stop.Line}) a los {toStop:0.0} s con lecturas = {count}; mundo quieto en t = {t0:0.000000} s; un paso a la línea {stepped} con lecturas = {after}\n");
    }
}
