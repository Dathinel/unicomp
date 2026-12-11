// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Diagnostics;
using System.Globalization;
using System.Net.Sockets;
using System.Text;
using Unicomp.App.Services.Micros;
using Unicomp.App.Views.Canvas;
using Unicomp.Core.Circuit;
using Unicomp.Core.Editor;
using Unicomp.Core.Guides;

namespace Unicomp.App.Shell;

/// <summary>
/// Autoprueba F1.8 (diseno-micros-fisica.md §9.2): abre la estación por su guía, le da su firmware de verdad
/// (<c>estacion_meteo.ino</c>), lo compila y carga con la misma acción que el botón «Compilar y cargar», simula 10 s y compara el
/// monitor serie con lo que da el MNA (la temperatura con las cuentas de prueba_firmware.py, el 3V3, el viento, los dos sensores
/// I²C), le manda una orden por serie y lee las tramas por el 3333 reenviado. Sin módulo, arduino-cli o el sketch, la línea dice
/// qué falta y no falla (como las pruebas con QEMU).
/// </summary>
internal sealed partial class MainWindow
{
    private async Task<string> SelfTestMicroAsync(string dist)
    {
        string? sketch = McuModuleLocator.StationSketch();
        string? missing = McuModuleLocator.FindEsp32(_settings.Current.Esp32ModuleFolder) is null ? "el módulo del ESP32 (build\\compilar-qemu-esp32.ps1)"
            : ArduinoCli.Find(_settings.Current.ArduinoCli) is null ? "arduino-cli"
            : sketch is null || !File.Exists(Path.Combine(sketch, "estacion_meteo.ino")) ? "el sketch de la estación (UNICOMP_ESTACION_FIRMWARE o .entorno\\estacion\\estacion_meteo)"
            : null;
        if (missing is not null) return $"micro: omitida, falta {missing}\n";

        // Lo que va haciendo, con la hora: si se cuelga, dist\autoprueba-micro.log dice dónde.
        string logPath = Path.Combine(dist, "autoprueba-micro.log");
        var started = Stopwatch.StartNew();
        File.WriteAllText(logPath, "");
        void Log(string what) => File.AppendAllText(logPath, $"{started.Elapsed.TotalSeconds,6:0.0} s  {what}\n");
        var session = Session!;
        session.Clear();
        var guide = GuideJson.ReadFile(Path.Combine(EditorServices.GuidesDirectory, "estacion-meteorologica.json"));
        GuideReplay.Run(session, guide);
        session.Analysis.Wait();
        EnsureMicros(session);
        string micro = MicroBench.Target(session.Views.Circuit, session.Views.Catalog, null, null)
            ?? throw new InvalidDataException("Autoprueba: la estación de la guía no tiene ESP32.");
        session.SetFirmware(micro, sketch!);
        session.Analysis.Wait();

        // El clic: la misma acción que el botón «Compilar y cargar» (Ctrl+R).
        if (_settings.Current.BenchCollapsed) Invoke("view.bench");
        Log($"estación armada; compilar y cargar {micro}");
        var click = Stopwatch.StartNew();
        bool running = await CompileAndRunAsync(micro, Log);
        TimeSpan toRunning = click.Elapsed;
        var build = _microBench!.LastBuild;
        if (!running || build is not { Ok: true })
            throw new InvalidDataException($"Autoprueba: la estación no arrancó tras «Compilar y cargar»: {_microBench.Status}\n{build?.Log}");

        Log($"«Compilar y cargar»: {running}, {click.Elapsed.TotalSeconds:0.0} s, {build.Message}");
        // 10 s simulados desde el arranque, de forma síncrona; por el camino, una orden por serie y un cliente en el 3333.
        session.Live.Pause();
        session.Live.Reset();
        var wall = Stopwatch.StartNew();
        var snap = session.Live.Advance(0.5);
        int port = _micros!.Micro(micro)?.ForwardedPort ?? throw new InvalidDataException("Autoprueba: el micro no tiene el 3333 reenviado.");
        using var client = new TcpClient();
        var connecting = client.ConnectAsync("127.0.0.1", port);
        var tcp = new StringBuilder();
        Task? reading = null;
        bool sent = false;
        while (snap.Time < 10 - 1e-9)
        {
            snap = session.Live.Advance(Math.Min(0.1, 10 - snap.Time));
            if (Math.Abs(snap.Time - Math.Round(snap.Time)) < 1e-6) Log($"t = {snap.Time:0.0} s simulados, {session.Live.Serial(micro).Length} caracteres de serie");
            if (!sent && snap.Time >= 5)
            {
                Bench.ShowTab("micro");
                sent = Bench.Send("cal?");
            }

            if (reading is null && connecting.IsCompletedSuccessfully)
            {
                var stream = client.GetStream();
                reading = Task.Run(async () =>
                {
                    var buffer = new byte[4096];
                    int n;
                    while ((n = await stream.ReadAsync(buffer)) > 0) lock (tcp) tcp.Append(Encoding.UTF8.GetString(buffer, 0, n));
                });
            }
        }

        double seconds = wall.Elapsed.TotalSeconds;
        Log("10 s simulados");
        string serial = session.Live.Serial(micro);
        var frames = SerialFrames.Parse(serial);
        string tcpText;
        lock (tcp) tcpText = tcp.ToString();
        var tcpFrames = SerialFrames.Parse(tcpText);
        // La captura con la simulación en marcha (barra de estado con la velocidad medida, puerto del 3333, monitor al final).
        session.Live.Run();
        await Task.Delay(1500);
        Refresh();
        Bench.Refresh();
        await Task.Delay(200);
        byte[] pixels = CaptureWindow(out int w, out int h);
        File.WriteAllBytes(Path.Combine(dist, "autoprueba-micro.png"), await PngImage.EncodeAsync(pixels, w, h));
        session.Live.Pause();
        File.WriteAllText(Path.Combine(dist, "autoprueba-micro-serie.txt"), serial);

        // Lo que tiene que decir el serie, contra el MNA y los estímulos de la estación.
        var problems = new List<string>();
        if (frames.Frames.Count < 8) problems.Add($"{frames.Frames.Count} tramas en 10 s");
        foreach (string expected in new[] { "I2C: 0x38 0x77", "AHT20 en 0x38", "BMP280 en 0x77, chip-ID 0x58" })
            if (!frames.Comments.Contains(expected)) problems.Add($"falta «# {expected}»");
        if (!serial.Contains("# cal: R25=", StringComparison.Ordinal)) problems.Add("«cal?» por el monitor no tuvo respuesta");
        if (!Bench.SerialText.Contains(serial.TrimEnd().Split('\n')[^1].TrimEnd('\r'), StringComparison.Ordinal)) problems.Add("el monitor del banco no enseña la última línea");
        var last = frames.Frames.Count > 0 ? frames.Frames[^1] : new Dictionary<string, double>();
        double g32 = MicroVolts(snap, micro, "G32"), g35 = MicroVolts(snap, micro, "G35");
        float mna = StationTemperature(g32, 2 * g35);
        double t = last.GetValueOrDefault("T_C", double.NaN), v33 = last.GetValueOrDefault("v33_mV", double.NaN);
        double kmh = last.GetValueOrDefault("v_kmh", double.NaN), stimulusKmh = (session.StimulusOf(session.Views.Circuit.Components.First(c => c.DefinitionId == "KY-024").Reference) ?? double.NaN) * 1.4514158;
        if (!(Math.Abs(t - mna) <= 0.2)) problems.Add($"T {t} °C y con las tensiones del MNA {mna:0.00} °C");
        if (!(v33 is >= 3290 and <= 3310)) problems.Add($"3V3 {v33} mV");
        if (!(Math.Abs(kmh - stimulusKmh) <= stimulusKmh * 0.01 + 0.05)) problems.Add($"viento {kmh} km/h con {stimulusKmh:0.0} de estímulo");
        if ((last.GetValueOrDefault("Tref_C"), last.GetValueOrDefault("HR_pct"), last.GetValueOrDefault("P_hPa")) != (25.0, 50.0, 1013.25)) problems.Add("AHT20 o BMP280 no dan 25 °C, 50 % y 1013,25 hPa");
        if (tcpFrames.Frames.Count < 2 || !tcpFrames.Comments.Contains("I2C: 0x38 0x77")) problems.Add($"por el 3333 (127.0.0.1:{port}) llegaron {tcpFrames.Frames.Count} tramas");
        if (snap.Warnings.FirstOrDefault(x => x.Code.StartsWith("MICRO_", StringComparison.Ordinal)) is { } warning) problems.Add($"aviso {warning.Code}: {warning.Message}");
        if (problems.Count > 0) throw new InvalidDataException($"Autoprueba: el firmware de la estación en el micro emulado: {string.Join("; ", problems)}.\n{serial}");

        session.Live.Pause();
        string behavior = await SelfTestBehaviorAsync(dist, session);
        string serialPanels = await SelfTestSerialPanelsAsync(dist, session, micro, Log);
        string debugger = await SelfTestDebugAsync(dist, session, micro, Log);
        // Pantallas va al final: borra la estación y monta su propio circuito del LCD.
        string screens = await SelfTestScreensAsync(dist, Log);
        var es = Unicomp.Core.Mechanics.SpanishNumbers.Culture;
        string compiled = build.Cached ? "imagen en caché" : string.Create(es, $"compilado en {build.Elapsed.TotalSeconds:0.0} s");
        return string.Create(es, $"micro: estación por su guía con estacion_meteo.ino en {micro}, {compiled}, corriendo a los {toRunning.TotalSeconds:0.0} s del clic; 10 s simulados en {seconds:0.0} s (×{10 / seconds:0.00}); {frames.Frames.Count} tramas, I2C 0x38 0x77; T {t:0.00} °C (MNA {mna:0.00}), 3V3 {v33:0} mV, viento {kmh:0.0} km/h ({stimulusKmh:0.0} de estímulo), AHT20 25 °C 50 %, BMP280 1013,25 hPa; «cal?» contestado; {tcpFrames.Frames.Count} tramas por 127.0.0.1:{port}; captura autoprueba-micro.png\n{behavior}{serialPanels}{screens}{debugger}");
    }

    /// <summary>
    /// F4 (§4.4): la sección Comportamiento del módulo AHT20+BMP280 con la estación corriendo: el mapa de registros del BMP280
    /// con ctrl_meas por campos y el registro de transacciones con las lecturas del firmware de verdad.
    /// </summary>
    private async Task<string> SelfTestBehaviorAsync(string dist, EditorSession session)
    {
        string module = session.Views.Circuit.Components.FirstOrDefault(c => c.DefinitionId == "AHT20_BMP280")?.Reference
            ?? throw new InvalidDataException("Autoprueba: la estación de la guía no tiene el módulo AHT20+BMP280.");
        session.SelectReference(module);
        Refresh();
        Inspector.Refresh(Canvas.ShowingSchematic);
        Inspector.RefreshLive();
        await Task.Delay(200);
        var devices = session.Live.Inspect(module);
        var problems = new List<string>();
        if (devices.Select(d => d.Info.Id).ToArray() is not ["aht20", "bmp280"]) problems.Add($"modelos {string.Join(", ", devices.Select(d => d.Info.Id))}");
        if (devices.FirstOrDefault(d => d.Info.Id == "aht20") is not { TransactionCount: > 0 }) problems.Add("el AHT20 no tiene transacciones");
        else if (!Inspector.BehaviorLog.Contains("W 0x38 AC 33 00", StringComparison.Ordinal)) problems.Add($"el registro del AHT20 no enseña la medida: {Inspector.BehaviorLog[..Math.Min(200, Inspector.BehaviorLog.Length)]}");
        Inspector.SelectBehaviorDevice(1);
        Inspector.RefreshLive();
        await Task.Delay(200);
        if (!Inspector.BehaviorRegisters.Contains("ctrl_meas", StringComparison.Ordinal) || !Inspector.BehaviorRegisters.Contains("osrs_t=", StringComparison.Ordinal))
            problems.Add("el mapa de registros del BMP280 no tiene ctrl_meas por campos");
        if (!Inspector.BehaviorLog.Contains("R 0x77 →", StringComparison.Ordinal)) problems.Add("el registro del BMP280 no tiene lecturas");
        if (problems.Count > 0) throw new InvalidDataException($"Autoprueba: la sección Comportamiento: {string.Join("; ", problems)}.");
        byte[] pixels = CaptureWindow(out int w, out int h);
        File.WriteAllBytes(Path.Combine(dist, "autoprueba-comportamiento.png"), await PngImage.EncodeAsync(pixels, w, h));
        session.SelectReference(null);
        Refresh();
        var bmp = devices[1];
        return string.Create(Unicomp.Core.Mechanics.SpanishNumbers.Culture,
            $"comportamiento: {module} con AHT20 y BMP280 por descriptor; {bmp.Registers.Count} registros del BMP280, {devices[0].TransactionCount} + {bmp.TransactionCount} transacciones; captura autoprueba-comportamiento.png\n");
    }

    /// <summary>
    /// F2.7: el monitor y el trazador de la pestaña Código con la estación corriendo: el trazador dibuja sus tramas (el CSV con
    /// encabezado, la x de <c>t_ms</c>), el monitor enseña la última línea con su marca virtual y la UART0 llega por su puerto TCP.
    /// </summary>
    private async Task<string> SelfTestSerialPanelsAsync(string dist, EditorSession session, string micro, Action<string> log)
    {
        SyncSerialBridge();
        int uartPort = _serialBridge?.PortOf(micro) ?? throw new InvalidDataException("Autoprueba: la UART0 del micro no tiene puerto TCP.");
        using var uart = new TcpClient();
        await uart.ConnectAsync("127.0.0.1", uartPort);
        var received = new StringBuilder();
        var stream = uart.GetStream();
        var reading = Task.Run(async () =>
        {
            var buffer = new byte[4096];
            int n;
            try
            {
                while ((n = await stream.ReadAsync(buffer)) > 0) lock (received) received.Append(Encoding.UTF8.GetString(buffer, 0, n));
            }
            catch (IOException)
            {
            }
        });
        // Que el puente vea al cliente antes de que el micro escriba.
        for (int i = 0; i < 50 && _serialBridge.ClientsOf(micro) == 0; i++) await Task.Delay(20);
        var snap = session.Live.Advance(3);
        log($"UART por TCP {uartPort}: {snap.Time:0.0} s simulados");
        await Task.Delay(500);
        string viaTcp;
        lock (received) viaTcp = received.ToString();
        // El cliente entra con la estación ya arrancada: sin el encabezado CSV, que se toma del monitor; la primera línea, a medias, fuera.
        string header = session.Live.Serial(micro).Split('\n').Select(l => l.TrimEnd('\r')).FirstOrDefault(l => l.StartsWith("t_ms", StringComparison.Ordinal)) ?? "";
        int firstBreak = viaTcp.IndexOf('\n', StringComparison.Ordinal);
        var tcpFrames = SerialFrames.Parse(header + "\n" + (firstBreak >= 0 ? viaTcp[(firstBreak + 1)..] : ""));

        Invoke("view.code");
        await Task.Delay(400);
        var code = Canvas.Code;
        code.Select(micro);
        code.ShowSerial(plotter: false);
        code.RefreshSerial(force: true);
        string lastLine = session.Live.Serial(micro).TrimEnd().Split('\n')[^1].TrimEnd('\r');
        bool monitorOk = code.MonitorText.Contains(lastLine, StringComparison.Ordinal);
        code.ShowSerial(plotter: true);
        await Task.Delay(300);
        code.RefreshSerial(force: true);
        await Task.Delay(300);
        var plot = code.CurrentPlot;
        var t = plot?.Series.FirstOrDefault(s => s.Name == "T_C");
        var problems = new List<string>();
        if (tcpFrames.Frames.Count < 2) problems.Add($"por el puerto de la UART (127.0.0.1:{uartPort}) llegaron {tcpFrames.Frames.Count} tramas");
        if (!monitorOk) problems.Add("el monitor de la pestaña Código no enseña la última línea");
        if (plot is null || !plot.TimeFromData || t is null || t.Points.Count < 8) problems.Add($"el trazador no tiene la serie T_C con 8 puntos o más (series: {string.Join(", ", plot?.Series.Select(s => $"{s.Name}×{s.Points.Count}") ?? [])})");
        if (code.PlottedLines < 1) problems.Add("el trazador no dibujó ninguna línea");
        if (problems.Count > 0) throw new InvalidDataException($"Autoprueba: monitor y trazador serie: {string.Join("; ", problems)}.");
        byte[] pixels = CaptureWindow(out int w, out int h);
        File.WriteAllBytes(Path.Combine(dist, "autoprueba-trazador.png"), await PngImage.EncodeAsync(pixels, w, h));
        uart.Close();
        var es = Unicomp.Core.Mechanics.SpanishNumbers.Culture;
        return string.Create(es, $"serie: trazador con {plot!.Series.Count} series de la estación ({plot.Series.Count(s => s.Visible)} visibles, T_C con {t!.Points.Count} puntos, x de t_ms), monitor con la última línea, {tcpFrames.Frames.Count} tramas por la UART en 127.0.0.1:{uartPort}; captura autoprueba-trazador.png\n");
    }

    private static double MicroVolts(SimulationSnapshot snap, string micro, string pin) =>
        (snap.Voltage(new PinRef(micro, pin))!.Value - snap.Voltage(new PinRef(micro, "GND"))!.Value) * 1000;

    /// <summary>rNtcDe y tempDeR de estacion_meteo.ino y prueba_firmware.py, en float32 como el ESP32.</summary>
    private static float StationTemperature(double vTmV, double v33mV)
    {
        const float RT1 = 5600, RT2 = 30000, RT3 = 20000, RT4 = 8200, KDiv = 2.0f / 3.0f, T0K = 273.15f, R25 = 10000, Beta = 3950;
        float ratio = (float)vTmV / (float)v33mV;
        float g = 1.0f + RT4 * (RT2 + RT3) / (RT2 * RT3);
        float vin = (ratio / KDiv + RT4 / RT2) / g;
        float r = RT1 * (1.0f / vin - 1.0f);
        return 1.0f / (1.0f / (25.0f + T0K) + MathF.Log(r / R25) / Beta) - T0K;
    }
}
