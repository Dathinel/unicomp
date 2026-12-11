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
using Unicomp.Core.Code.MicroPython;
using Unicomp.Core.Nets;

namespace Unicomp.App.Shell;

/// <summary>
/// Autoprueba del RP2040 (ronda F10). Arduino-Pico: una placa Pico con un divisor en GP26 y un LED en GP15, su sketch compilado y cargado
/// con la misma acción que Ctrl+R (arduino-cli para rp2040:rp2040:rpipico, el UF2 en el RP2040 propio), 3 s simulados: el USB del
/// monitor da lo que el MNA pone en GP26 y el LED cambia cada 0,5 s. MicroPython: la misma placa con un programa de MicroPython, su REPL
/// por el monitor (print(1+1) da 2, machine.Pin(25) enciende el LED de la placa) y el parpadeo por PIO del LED de GP15 en el montaje.
/// Después depura el sketch con arm-none-eabi-gdb (<c>rp2040-depurador</c>). Lo que falta (arduino-cli, el UF2, el gdb) se dice y no falla.
/// </summary>
internal sealed partial class MainWindow
{
    private const string Rp2040SelfTestSketch = """
        // Autoprueba del RP2040 (F10): el LED de GP15 cambia cada 0,5 s y el USB da lo que lee GP26 (A0).
        int lecturas = 0;
        void setup() { Serial.begin(115200); pinMode(15, OUTPUT); }
        void loop() {
          lecturas = lecturas + 1;
          digitalWrite(15, (millis() / 500) % 2);
          Serial.println(analogRead(A0));
          delay(100);
        }
        """;

    private const string Rp2040SelfTestPio = """
        import rp2
        from machine import Pin
        @rp2.asm_pio(set_init=rp2.PIO.OUT_LOW)
        def blink():
            wrap_target()
            set(pins, 1)   [31]
            nop()          [31]
            nop()          [31]
            nop()          [31]
            nop()          [31]
            set(pins, 0)   [31]
            nop()          [31]
            nop()          [31]
            nop()          [31]
            nop()          [31]
            wrap()
        sm = rp2.StateMachine(0, blink, freq=2000, set_base=Pin(15))
        sm.active(1)
        """;

    private (string Pico, string Led) BuildPicoBench()
    {
        var session = Session!;
        session.Clear();
        static PinRef P(string reference, string pin) => new(reference, pin);
        string pico = session.Views.AddComponent("Placa_Pico");
        string r1 = session.Views.AddComponent("Resistencia_10k", value: 10_000), r2 = session.Views.AddComponent("Resistencia_10k", value: 10_000);
        string rl = session.Views.AddComponent("Resistencia_10k", value: 220), led = session.Views.AddComponent("LED_5mm_Rojo");
        foreach (var (a, b) in new[]
        {
            (P(pico, "3V3"), P(r1, "1")), (P(r1, "2"), P(pico, "GP26")), (P(pico, "GP26"), P(r2, "1")), (P(r2, "2"), P(pico, "GND")),
            (P(pico, "GP15"), P(rl, "1")), (P(rl, "2"), P(led, "A")), (P(led, "K"), P(pico, "GND_2")),
        })
            session.Views.Connect3D(Terminal.Of(a), Terminal.Of(b), "amarillo");
        session.ViewsChanged();
        return (pico, led);
    }

    private async Task<string> SelfTestRp2040Async(string dist)
    {
        if (ArduinoCli.Find(_settings.Current.ArduinoCli) is null) return "rp2040: omitida, falta arduino-cli\n";
        var session = Session!;
        var (pico, led) = BuildPicoBench();
        static PinRef P(string reference, string pin) => new(reference, pin);
        string folder = Path.Combine(dist, "autoprueba-rp2040", "autoprueba_rp2040");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "autoprueba_rp2040.ino"), Rp2040SelfTestSketch);
        session.SetFirmware(pico, folder);
        session.Analysis.Wait();
        EnsureMicros(session);
        var click = Stopwatch.StartNew();
        bool running = await CompileAndRunAsync(pico);
        double toRunning = click.Elapsed.TotalSeconds;
        if (!running || _microBench!.LastBuild is not { Ok: true })
            throw new InvalidDataException($"Autoprueba (RP2040): la Pico no arrancó tras «Compilar y cargar»: {_microBench!.Status}\n{_microBench.LastBuild?.Log}");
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
            bool now = snap.Current(led) > 0.002;
            if (on is bool was && was != now)
            {
                changes++;
                first ??= snap.Time;
                last = snap.Time;
            }
            on = now;
        }
        double speed = 3 / wall.Elapsed.TotalSeconds;
        if (_micros!.Rp2040(pico) is not { Fault: null } rp) throw new InvalidDataException("Autoprueba (RP2040): la Pico no se abrió en su núcleo o falló.");
        double a0 = snap.Voltage(P(pico, "GP26"))!.Value - snap.Voltage(P(pico, "GND"))!.Value;
        int expected = (int)Math.Round(a0 / 3.3 * 4096) >> 2;
        var lines = live.Serial(pico).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (lines.Length < 20 || lines.Skip(1).SkipLast(1).Any(l => !int.TryParse(l, CultureInfo.InvariantCulture, out int v) || Math.Abs(v - expected) > 1))
            throw new InvalidDataException($"Autoprueba (RP2040): el USB no da {expected} ({a0:0.000} V): «{string.Join(" ", lines.Take(10))}»");
        // El primer flanco, tras el arranque (con las esperas de la caché de XIP, unos 25 ms más tarde que sin ellas); el periodo, exacto.
        if (changes != 5 || first is not (>= 0.5 and < 0.6) || last - first is not (> 1.99 and < 2.01))
            throw new InvalidDataException($"Autoprueba (RP2040): el LED de GP15 cambió {changes} veces (primera a {first} s, última a {last} s).");
        string arduino = string.Create(CultureInfo.InvariantCulture,
            $"rp2040: Pico compilada y cargada con Ctrl+R en {toRunning:0.0} s; GP26 = {a0:0.000} V → {expected} en {lines.Length} líneas por el USB; LED de GP15 cambió {changes} veces cada 0,5 s; {rp.Counters.Instructions / 1e6:0.0} M instrucciones, ×{speed:0.00} del tiempo real con el MNA");
        string debug = await SelfTestRp2040DebugAsync(pico, folder);
        string python = await SelfTestRp2040MicroPythonAsync(dist);
        string picoW = await SelfTestPicoWMicroPythonAsync(dist);
        return debug + arduino + "; " + python + "; " + picoW + "\n";
    }

    private const string PicoWMain = """
        from machine import Pin
        import network
        Pin('LED', Pin.OUT).on()
        w = network.WLAN(network.STA_IF)
        w.active(True)
        print('scan', w.scan())
        """;

    /// <summary>
    /// MicroPython en la Pico W (F10, séptima tanda): Ctrl+R carga un main.py que enciende Pin("LED") (el LED de la placa, por el CYW43439)
    /// y escanea con network.WLAN: sale «scan []» (un aire sin redes), el LED se enciende en el montaje y el 3D lo pinta.
    /// </summary>
    private async Task<string> SelfTestPicoWMicroPythonAsync(string dist)
    {
        var store = new FirmwareStore(FirmwareStore.DefaultFolder(), FirmwareStore.DevelopmentFolder());
        if (!store.IsInstalled(FirmwareCatalog.RpiPicoW)) return "Pico W omitida, falta el UF2 de MicroPython para la Pico W (.entorno\\micropython o el gestor de placas)";
        var session = Session!;
        session.Clear();
        string w = session.Views.AddComponent("Placa_Pico_W");
        session.ViewsChanged();
        string folder = Path.Combine(dist, "autoprueba-micropython-pico-w");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, MicroPythonProject.MainFile), PicoWMain, new System.Text.UTF8Encoding(false));
        session.SetFirmware(w, folder);
        session.Analysis.Wait();
        EnsureMicros(session);
        Invoke("view.code");
        await Task.Delay(600);
        var code = Canvas.Code;
        code.Select(w);
        var clock = Stopwatch.StartNew();
        if (!await code.CompileAsync(load: true) || _microBench!.LastBuild is not { Ok: true })
            throw new InvalidDataException($"Autoprueba (Pico W): no arrancó con MicroPython: {_microBench!.Status}");
        var live = session.Live;
        while (!live.Serial(w).Contains("scan []", StringComparison.Ordinal) || live.Snapshot?.BoardLeds.Contains(w) != true)
        {
            if (clock.Elapsed > TimeSpan.FromSeconds(180))
                throw new InvalidDataException($"Autoprueba (Pico W): sin «scan []» o sin el LED de la placa a los 180 s (LED {live.Snapshot?.BoardLeds.Contains(w)}):\n{live.Serial(w)}");
            await Task.Delay(100);
        }
        double seconds = clock.Elapsed.TotalSeconds;
        _ = Canvas.Assembly.Paint(false);
        if (Canvas.Assembly.BoardLedsPainted != 1)
            throw new InvalidDataException($"Autoprueba (Pico W): el 3D pintó {Canvas.Assembly.BoardLedsPainted} LED de placa (se esperaba el de la Pico W).");
        live.Pause();
        session.Clear();
        return string.Create(CultureInfo.InvariantCulture,
            $"MicroPython en la Pico W: Pin(\"LED\") enciende el LED por el CYW43439 (en el montaje y en el 3D) y WLAN.scan() da [] a los {seconds:0.0} s de Ctrl+R");
    }

    /// <summary>MicroPython en la Pico: REPL por el monitor, el LED de GP25 con machine.Pin y el parpadeo por PIO del LED de GP15.</summary>
    private async Task<string> SelfTestRp2040MicroPythonAsync(string dist)
    {
        var store = new FirmwareStore(FirmwareStore.DefaultFolder(), FirmwareStore.DevelopmentFolder());
        if (!store.IsInstalled(FirmwareCatalog.RpiPico)) return "MicroPython omitido, falta el UF2 de la Pico (.entorno\\micropython o el gestor de placas)";
        var session = Session!;
        var (pico, led) = BuildPicoBench();
        string folder = MicroPythonProject.Create(Path.Combine(dist, "autoprueba-micropython-pico"), led: 25);
        session.SetFirmware(pico, folder);
        session.Analysis.Wait();
        EnsureMicros(session);
        Invoke("view.code");
        await Task.Delay(600);
        var code = Canvas.Code;
        code.Select(pico);
        var clock = Stopwatch.StartNew();
        if (!await code.CompileAsync(load: true) || _microBench!.LastBuild is not { Ok: true })
            throw new InvalidDataException($"Autoprueba (RP2040): la Pico no arrancó con MicroPython: {_microBench!.Status}");
        var live = session.Live;
        // Cargar deja corriendo main.py tras el reinicio en blando, y un Ctrl+C que llega mientras reinicia se pierde (vacía la
        // entrada): se repite cada segundo hasta que salga un prompt nuevo, como mpremote. Con el equipo cargado el reinicio tarda más.
        int before = live.Serial(pico).Length;
        var resend = Stopwatch.StartNew();
        live.SendSerial(pico, [RawRepl.CtrlC]);
        while (!live.Serial(pico)[before..].Contains(">>> ", StringComparison.Ordinal))
        {
            if (clock.Elapsed > TimeSpan.FromSeconds(120)) throw new InvalidDataException($"Autoprueba (RP2040): MicroPython sin REPL a los 120 s.\n{live.Serial(pico)}");
            if (resend.Elapsed > TimeSpan.FromSeconds(1))
            {
                live.SendSerial(pico, [RawRepl.CtrlC]);
                resend.Restart();
            }

            await Task.Delay(50);
        }
        double toRepl = clock.Elapsed.TotalSeconds;
        int mark = live.Serial(pico).Length;
        live.SendSerial(pico, "print(1+1)\rimport machine; machine.Pin(25, machine.Pin.OUT).value(1)\r"u8.ToArray());
        var wait = Stopwatch.StartNew();
        while (!live.Serial(pico)[mark..].Contains("2\r\n>>> ", StringComparison.Ordinal) || (_micros!.Rp2040(pico)?.Chip.Gpio.PadOut >> 25 & 1) != 1)
        {
            if (wait.Elapsed > TimeSpan.FromSeconds(60))
                throw new InvalidDataException($"Autoprueba (RP2040): el REPL del monitor no dio print(1+1) = 2 ni encendió GP25:\n{live.Serial(pico)[mark..]}");
            await Task.Delay(50);
        }
        // El LED de la placa (GP25, sin nodo en el montaje) se pinta encendido en el 3D.
        while (live.Snapshot?.BoardLeds.Contains(pico) != true)
        {
            if (wait.Elapsed > TimeSpan.FromSeconds(60)) throw new InvalidDataException("Autoprueba (RP2040): la instantánea no trae el LED de la placa encendido con GP25 a 1.");
            await Task.Delay(50);
        }
        _ = Canvas.Assembly.Paint(false);
        if (Canvas.Assembly.BoardLedsPainted != 1)
            throw new InvalidDataException($"Autoprueba (RP2040): el 3D pintó {Canvas.Assembly.BoardLedsPainted} LED de placa encendidos (se esperaba 1, el GP25 de la Pico).");
        // El parpadeo por PIO del ejemplo de MicroPython, por el REPL en crudo, con el LED del montaje en GP15.
        await Task.Run(() =>
        {
            using var link = new SimulationReplLink(live, pico, drive: false);
            var repl = new RawRepl(link) { Timeout = 60 };
            repl.Enter();
            var r = repl.Execute(Rp2040SelfTestPio);
            if (!r.Ok) throw new InvalidDataException($"Autoprueba (RP2040): el programa PIO falló: {r.Error}");
            repl.Leave();
        });
        live.Pause();
        var edges = new List<double>();
        bool? on = null;
        var snap = live.Advance(0.002);
        double start = snap.Time;
        while (snap.Time < start + 1)
        {
            snap = live.Advance(0.002);
            bool now = snap.Current(led) > 0.002;
            if (on is bool was && was != now) edges.Add(snap.Time);
            on = now;
        }
        var gaps = edges.Zip(edges.Skip(1), (x, y) => y - x).ToList();
        if (gaps.Count < 8 || gaps.Any(g => g is < 0.077 or > 0.083))
            throw new InvalidDataException($"Autoprueba (RP2040): el LED de GP15 no parpadea cada 80 ms por PIO ({string.Join(" ", gaps.Select(g => g.ToString("0.000", CultureInfo.InvariantCulture)))}).");
        live.Pause();
        session.Clear();
        return string.Create(CultureInfo.InvariantCulture,
            $"MicroPython en la Pico: REPL a los {toRepl:0.0} s del clic, print(1+1) = 2 y machine.Pin(25) enciende el LED de la placa, también en el 3D; parpadeo por PIO del LED de GP15 cada {gaps.Average() * 1000:0.0} ms ({edges.Count} cambios en 1 s)");
    }

    /// <summary>Depurar la Pico (F10) por la misma acción que F5: arm-none-eabi-gdb, punto de parada, el mundo quieto, la variable y un paso.</summary>
    private async Task<string> SelfTestRp2040DebugAsync(string pico, string folder)
    {
        if (ArmGdb.Find(ArduinoToolchain.Detect()?.ConfigFile) is null) return "rp2040-depurador: omitida, falta arm-none-eabi-gdb (núcleo rp2040:rp2040 de Arduino-Pico)\n";
        var session = Session!;
        session.Live.Pause();
        Invoke("view.code");
        await Task.Delay(300);
        var code = Canvas.Code;
        code.Select(pico);
        int line = Array.FindIndex(File.ReadAllLines(Path.Combine(folder, "autoprueba_rp2040.ino")), l => l.Trim() == "lecturas = lecturas + 1;");
        if (line < 0 || !code.SetBreakpoint("autoprueba_rp2040.ino", line))
            throw new InvalidDataException("Autoprueba (RP2040): no se pudo poner el punto de parada en «lecturas = lecturas + 1;».");
        var clock = Stopwatch.StartNew();
        Invoke("debug.start");
        while (code.DebugSession?.Debugger is not { State: Unicomp.Core.Debug.DebugState.Stopped, LastStop.Reason: "breakpoint-hit" })
        {
            if (clock.Elapsed > TimeSpan.FromSeconds(20) && !code.DebugStarting && code.DebugSession is null)
                throw new InvalidDataException($"Autoprueba (RP2040): el depurador no arrancó: {Notification.Title}: {Notification.Message} ({HintText.Text}).");
            if (clock.Elapsed > TimeSpan.FromMinutes(4))
                throw new InvalidDataException($"Autoprueba (RP2040): arm-none-eabi-gdb no paró en el punto de parada ({code.DebugSession?.Debugger.State}, {code.DebugSession?.Debugger.LastStop}; {Notification.Title}: {Notification.Message}).");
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
        // Con -Og la suma se mezcla con el digitalWrite de la línea siguiente: el guardado de «lecturas» puede caer en el segundo paso.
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
        if (problems.Count > 0) throw new InvalidDataException($"Autoprueba (RP2040): depurador: {string.Join("; ", problems)}.");
        return string.Create(CultureInfo.InvariantCulture,
            $"rp2040-depurador: F5 con arm-none-eabi-gdb, parado en {stop.Function} (autoprueba_rp2040.ino:{stop.Line}) a los {toStop:0.0} s con lecturas = {count}; mundo quieto en t = {t0:0.000000} s; {steps} paso(s) hasta la línea {stepped} con lecturas = {after}\n");
    }
}
