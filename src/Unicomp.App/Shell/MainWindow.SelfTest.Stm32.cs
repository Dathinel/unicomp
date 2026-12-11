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
/// Autoprueba de los STM32 (ronda F11). Una Blue Pill con un divisor en PA0, un LED en PB12 y el módulo AHT20 en PB6/PB7, su sketch
/// compilado y cargado con la misma acción que Ctrl+R (arduino-cli con el núcleo STMicroelectronics:stm32, el ELF en Renode), 3 s
/// simulados: el LED de PB12 cambia cada 0,5 s, el de la placa (PC13) se pinta en el 3D, Serial da lo que el MNA pone en PA0 y la
/// humedad y la temperatura del AHT20. Después la Nucleo F401RE con AnalogReadSerial. Y depura el sketch de la Blue Pill con el gdbstub
/// de Renode (<c>stm32-depurador</c>). Lo que falta (arduino-cli, Renode, el gdb) se dice y no falla.
/// </summary>
internal sealed partial class MainWindow
{
    private const string Stm32SelfTestSketch = """
        // Autoprueba del STM32 (F11): el LED de PB12 y el de la placa cambian cada 0,5 s; Serial da A0 (PA0) y el AHT20 por Wire.
        #include <Wire.h>
        int lecturas = 0;
        void setup() {
          Serial.begin(115200);
          pinMode(PB12, OUTPUT);
          pinMode(LED_BUILTIN, OUTPUT);
          Wire.begin();
          delay(40);
          Wire.beginTransmission(0x38); Wire.write(0xBE); Wire.write(0x08); Wire.write(0x00); Wire.endTransmission();
        }
        void loop() {
          lecturas = lecturas + 1;
          digitalWrite(PB12, (millis() / 500) % 2);
          digitalWrite(LED_BUILTIN, (millis() / 500) % 2);
          if (lecturas % 10 == 1) {
            Wire.beginTransmission(0x38); Wire.write(0xAC); Wire.write(0x33); Wire.write(0x00); Wire.endTransmission();
            delay(80);
            Wire.requestFrom(0x38, 7);
            uint8_t d[7];
            for (int i = 0; i < 7; i++) d[i] = Wire.read();
            uint32_t h = ((uint32_t)d[1] << 12) | ((uint32_t)d[2] << 4) | (d[3] >> 4);
            uint32_t t = ((uint32_t)(d[3] & 0x0F) << 16) | ((uint32_t)d[4] << 8) | d[5];
            Serial.print("AHT20 ");
            Serial.print(h * 100.0 / 1048576.0, 2);
            Serial.print(" ");
            Serial.println(t * 200.0 / 1048576.0 - 50, 2);
          }
          Serial.println(analogRead(A0));
          delay(10);
        }
        """;

    private async Task<string> SelfTestStm32Async(string dist)
    {
        if (ArduinoCli.Find(_settings.Current.ArduinoCli) is null) return "stm32: omitida, falta arduino-cli\n";
        if (Unicomp.Core.Stm32.RenodeLocator.Find() is null) return "stm32: omitida, falta Renode (.entorno\\renode)\n";
        var session = Session!;
        session.Clear();
        static PinRef P(string reference, string pin) => new(reference, pin);
        string bp = session.Views.AddComponent("Placa_Blue_Pill");
        string r1 = session.Views.AddComponent("Resistencia_10k", value: 10_000), r2 = session.Views.AddComponent("Resistencia_10k", value: 10_000);
        string rl = session.Views.AddComponent("Resistencia_10k", value: 220), led = session.Views.AddComponent("LED_5mm_Rojo");
        string aht = session.Views.AddComponent("AHT20_BMP280");
        foreach (var (a, b) in new[]
        {
            (P(bp, "3V3"), P(r1, "1")), (P(r1, "2"), P(bp, "PA0")), (P(bp, "PA0"), P(r2, "1")), (P(r2, "2"), P(bp, "GND")),
            (P(bp, "PB12"), P(rl, "1")), (P(rl, "2"), P(led, "A")), (P(led, "K"), P(bp, "GND_2")),
            (P(bp, "3V3_2"), P(aht, "VDD")), (P(aht, "GND"), P(bp, "GND_3")), (P(aht, "SDA"), P(bp, "PB7")), (P(aht, "SCL"), P(bp, "PB6")),
        })
            session.Views.Connect3D(Terminal.Of(a), Terminal.Of(b), "amarillo");
        session.ViewsChanged();
        string folder = Path.Combine(dist, "autoprueba-stm32", "autoprueba_stm32");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "autoprueba_stm32.ino"), Stm32SelfTestSketch);
        session.SetFirmware(bp, folder);
        session.Analysis.Wait();
        EnsureMicros(session);
        var click = Stopwatch.StartNew();
        bool running = await CompileAndRunAsync(bp);
        double toRunning = click.Elapsed.TotalSeconds;
        if (!running || _microBench!.LastBuild is not { Ok: true })
            throw new InvalidDataException($"Autoprueba (STM32): la Blue Pill no arrancó tras «Compilar y cargar»: {_microBench!.Status}\n{_microBench.LastBuild?.Log}");
        var live = session.Live;
        live.Pause();
        live.Reset();
        var snap = live.Advance(0.01);
        if (!live.SetQuantity(aht, "T", 31.25) || !live.SetQuantity(aht, "HR", 62.5)) throw new InvalidDataException("Autoprueba (STM32): el AHT20 no acepta T y HR.");
        var wall = Stopwatch.StartNew();
        int changes = 0;
        bool? on = null;
        double? first = null, last = null;
        bool boardLed = false;
        while (snap.Time < 3 - 1e-9)
        {
            snap = live.Advance(0.01);
            bool now = snap.Current(led) > 0.002;
            if (on is bool was && was != now)
            {
                changes++;
                first ??= snap.Time;
                last = snap.Time;
            }
            on = now;
            // El LED de la placa (PC13, se enciende con 0) va al revés que el de PB12: encendido, se pinta en el 3D.
            if (!boardLed && snap.BoardLeds.Contains(bp))
            {
                _ = Canvas.Assembly.Paint(false);
                boardLed = Canvas.Assembly.BoardLedsPainted == 1;
            }
        }
        double speed = 3 / wall.Elapsed.TotalSeconds;
        if (_micros!.Stm32(bp) is not { Fault: null } stm) throw new InvalidDataException($"Autoprueba (STM32): la Blue Pill no se abrió en Renode o falló: {_micros.Stm32(bp)?.Fault}");
        double a0 = snap.Voltage(P(bp, "PA0"))!.Value - snap.Voltage(P(bp, "GND"))!.Value;
        int expected = (int)Math.Round(a0 / 3.3 * 4095) >> 2;
        var lines = live.Serial(bp).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var numbers = lines.Where(l => !l.StartsWith("AHT20", StringComparison.Ordinal)).ToList();
        if (numbers.Count < 20 || numbers.Any(l => !int.TryParse(l, CultureInfo.InvariantCulture, out int v) || Math.Abs(v - expected) > 1))
            throw new InvalidDataException($"Autoprueba (STM32): Serial no da {expected} ({a0:0.000} V): «{string.Join(" ", lines.Take(10))}»");
        if (!lines.Contains("AHT20 62.50 31.25"))
            throw new InvalidDataException($"Autoprueba (STM32): el AHT20 por Wire no dio «62.50 31.25»: «{string.Join(" | ", lines.Where(l => l.StartsWith("AHT20", StringComparison.Ordinal)).Take(3))}»; avisos: {string.Join(" | ", snap.Warnings.Select(w => w.Message))}");
        if (changes != 5 || first is not (>= 0.5 and < 0.65) || last is not (>= 2.5 and < 2.65))
            throw new InvalidDataException($"Autoprueba (STM32): el LED de PB12 cambió {changes} veces (primera a {first} s, última a {last} s).");
        if (!boardLed) throw new InvalidDataException("Autoprueba (STM32): el 3D no pintó el LED de PC13 de la Blue Pill encendido.");
        long memory = stm.Process is { HasExited: false } p ? p.WorkingSet64 : 0;
        string bluePill = string.Create(CultureInfo.InvariantCulture,
            $"stm32: Blue Pill compilada y cargada con Ctrl+R en {toRunning:0.0} s (Renode arrancó en {stm.StartupTime.TotalSeconds:0.0} s, {memory / 1048576.0:0} MB); PA0 = {a0:0.000} V → {expected} en {numbers.Count} líneas por Serial; AHT20 por Wire «62.50 31.25»; LED de PB12 cambió {changes} veces cada 0,5 s y el de PC13 se pinta en el 3D; {stm.Counters.Instructions / 1e6:0.0} M instrucciones, ×{speed:0.00} del tiempo real con el MNA");
        string debug = await SelfTestStm32DebugAsync(bp, folder);
        string nucleo = await SelfTestNucleoAsync(dist);
        return debug + bluePill + "; " + nucleo + "\n";
    }

    /// <summary>AnalogReadSerial en la Nucleo F401RE: el divisor de A0 (PA0) por la USART2 (el ST-LINK).</summary>
    private async Task<string> SelfTestNucleoAsync(string dist)
    {
        var session = Session!;
        session.Clear();
        static PinRef P(string reference, string pin) => new(reference, pin);
        string nucleo = session.Views.AddComponent("Placa_Nucleo_F401RE");
        string r1 = session.Views.AddComponent("Resistencia_10k", value: 10_000), r2 = session.Views.AddComponent("Resistencia_10k", value: 4_700);
        foreach (var (a, b) in new[] { (P(nucleo, "3V3"), P(r1, "1")), (P(r1, "2"), P(nucleo, "PA0")), (P(nucleo, "PA0"), P(r2, "1")), (P(r2, "2"), P(nucleo, "GND")) })
            session.Views.Connect3D(Terminal.Of(a), Terminal.Of(b), "amarillo");
        session.ViewsChanged();
        string folder = Path.Combine(dist, "autoprueba-stm32", "f11_analogreadserial");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "f11_analogreadserial.ino"), "void setup() { Serial.begin(115200); }\nvoid loop() { Serial.println(analogRead(A0)); delay(100); }\n");
        session.SetFirmware(nucleo, folder);
        session.Analysis.Wait();
        EnsureMicros(session);
        var click = Stopwatch.StartNew();
        if (!await CompileAndRunAsync(nucleo) || _microBench!.LastBuild is not { Ok: true })
            throw new InvalidDataException($"Autoprueba (STM32): la Nucleo no arrancó tras «Compilar y cargar»: {_microBench!.Status}\n{_microBench.LastBuild?.Log}");
        double toRunning = click.Elapsed.TotalSeconds;
        var live = session.Live;
        live.Pause();
        live.Reset();
        var wall = Stopwatch.StartNew();
        var snap = live.Advance(1.5);
        double speed = 1.5 / wall.Elapsed.TotalSeconds;
        double a0 = snap.Voltage(P(nucleo, "PA0"))!.Value - snap.Voltage(P(nucleo, "GND"))!.Value;
        int expected = (int)Math.Round(a0 / 3.3 * 4095) >> 2;
        var lines = live.Serial(nucleo).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (_micros!.Stm32(nucleo) is not { Fault: null }) throw new InvalidDataException($"Autoprueba (STM32): la Nucleo falló: {_micros.Stm32(nucleo)?.Fault}");
        if (lines.Length < 10 || lines.Any(l => !int.TryParse(l, CultureInfo.InvariantCulture, out int v) || Math.Abs(v - expected) > 1))
            throw new InvalidDataException($"Autoprueba (STM32): la Nucleo no da {expected} ({a0:0.000} V) por el ST-LINK: «{string.Join(" ", lines.Take(10))}»");
        session.Live.Pause();
        return string.Create(CultureInfo.InvariantCulture,
            $"Nucleo F401RE: AnalogReadSerial cargado en {toRunning:0.0} s, A0 = {a0:0.000} V → {expected} en {lines.Length} líneas por el ST-LINK, ×{speed:0.00} del tiempo real");
    }

    private async Task<string> SelfTestStm32DebugAsync(string bp, string folder)
    {
        if (ArmGdb.Find(ArduinoToolchain.Detect()?.ConfigFile) is null) return "stm32-depurador: omitida, falta arm-none-eabi-gdb (núcleo STMicroelectronics:stm32)\n";
        var session = Session!;
        session.Live.Pause();
        Invoke("view.code");
        await Task.Delay(300);
        var code = Canvas.Code;
        code.Select(bp);
        int line = Array.FindIndex(File.ReadAllLines(Path.Combine(folder, "autoprueba_stm32.ino")), l => l.Trim() == "lecturas = lecturas + 1;");
        if (line < 0 || !code.SetBreakpoint("autoprueba_stm32.ino", line))
            throw new InvalidDataException("Autoprueba (STM32): no se pudo poner el punto de parada en «lecturas = lecturas + 1;».");
        var clock = Stopwatch.StartNew();
        Invoke("debug.start");
        while (code.DebugSession?.Debugger is not { State: Unicomp.Core.Debug.DebugState.Stopped, LastStop.Reason: "breakpoint-hit" })
        {
            if (clock.Elapsed > TimeSpan.FromSeconds(20) && !code.DebugStarting && code.DebugSession is null)
                throw new InvalidDataException($"Autoprueba (STM32): el depurador no arrancó: {Notification.Title}: {Notification.Message} ({HintText.Text}).");
            if (clock.Elapsed > TimeSpan.FromMinutes(5))
                throw new InvalidDataException($"Autoprueba (STM32): arm-none-eabi-gdb no paró en el punto de parada ({code.DebugSession?.Debugger.State}, {code.DebugSession?.Debugger.LastStop}; {Notification.Title}: {Notification.Message}).");
            await Task.Delay(100);
        }
        double toStop = clock.Elapsed.TotalSeconds;
        var debugger = code.DebugSession!.Debugger;
        var stop = debugger.LastStop!;
        ulong count = await debugger.EvaluateNumberAsync("lecturas") ?? 0;
        while (session.Live.Halt is null && clock.Elapsed < TimeSpan.FromMinutes(6)) await Task.Delay(20);
        double t0 = session.Live.Snapshot!.Time;
        await Task.Delay(500);
        bool frozen = t0 == session.Live.Snapshot!.Time;
        // Con -Og la suma se mezcla con la línea siguiente: el guardado de «lecturas» puede caer en el segundo paso.
        int? stepped = null;
        ulong after = count;
        int steps = 0;
        while (after == count && steps < 3)
        {
            steps++;
            await debugger.StepOverAsync();
            for (int i = 0; i < 300 && debugger is not { State: Unicomp.Core.Debug.DebugState.Stopped, LastStop.Reason: "end-stepping-range" }; i++) await Task.Delay(50);
            stepped = debugger.LastStop?.Line;
            after = await debugger.EvaluateNumberAsync("lecturas") ?? 0;
        }
        Invoke("debug.stop");
        for (int i = 0; i < 100 && code.DebugSession is not null; i++) await Task.Delay(50);
        session.Live.Pause();
        var problems = new List<string>();
        if (stop.Line != line + 1) problems.Add($"paró en la línea {stop.Line} y no en la {line + 1}");
        if (!frozen) problems.Add("el mundo siguió con el micro parado");
        if (stepped is not int l || l <= line + 1) problems.Add($"el paso dejó la línea {stepped}");
        if (after != count + 1) problems.Add($"lecturas pasó de {count} a {after} en un paso");
        if (problems.Count > 0) throw new InvalidDataException($"Autoprueba (STM32): depurador: {string.Join("; ", problems)}.");
        return string.Create(CultureInfo.InvariantCulture,
            $"stm32-depurador: F5 con arm-none-eabi-gdb contra el gdbstub de Renode, parado en {stop.Function} (autoprueba_stm32.ino:{stop.Line}) a los {toStop:0.0} s con lecturas = {count}; mundo quieto en t = {t0:0.000000} s; {steps} paso(s) hasta la línea {stepped} con lecturas = {after}\n");
    }
}
