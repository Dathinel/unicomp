// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Diagnostics;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Text;
using Unicomp.App.Services.Micros;
using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Editor;
using Unicomp.Core.Warnings;
using Xunit.Abstractions;

namespace Unicomp.App.Tests.Micros;

/// <summary>
/// F1.3–F1.6 con el firmware real de la estación (estacion_meteo.ino compilado con arduino-cli) en QEMU, por el módulo
/// unicomp-mcu-esp32 y contra el MNA de la estación armada por su guía. Las cifras de referencia son las de prueba_firmware.py
/// (rNtcDe y tempDeR portadas en float32, como en el ESP32) con las tensiones que da el MNA en GPIO32 y GPIO35.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class EstacionFirmwareTests(ITestOutputHelper output)
{
    private const string Micro = "M1";

    private static (LiveSimulation Live, ModuleMcuHost Host) Start(Circuit? circuit = null, ComponentCatalog? catalog = null, bool trace = false, string? module = null)
    {
        var host = new ModuleMcuHost(() => module ?? QemuBench.Module);
        // Como «Compilar y cargar»: la clave del softAP sale del sketch («sensores26»), para entrar en su red WPA2.
        host.Load(Micro, QemuBench.StationImage, Path.Combine(Path.GetTempPath(), "unicomp-pruebas", "flash"), ArduinoCli.SoftApPassword(QemuBench.Sketch!));
        // La traza, con la red aislada (sin SLIRP ni el reenvío del 3333): la red del PC no es determinista (§2.4.2).
        if (trace) host.SetFirmware(Micro, host.Options(Micro)! with { TraceM2W = true, ForwardGuestPorts = [] });
        var live = new LiveSimulation(catalog ?? QemuBench.Catalog) { Micros = host };
        live.Set(circuit ?? QemuBench.Station());
        return (live, host);
    }

    /// <summary>rNtcDe y tempDeR de estacion_meteo.ino y prueba_firmware.py (float32): T a partir de V_GPIO32 y del 3V3 en mV.</summary>
    private static float Temperature(double vTmV, double v33mV)
    {
        const float RT1 = 5600, RT2 = 30000, RT3 = 20000, RT4 = 8200, KDiv = 2.0f / 3.0f, T0K = 273.15f, R25 = 10000, Beta = 3950;
        float ratio = (float)vTmV / (float)v33mV;
        float g = 1.0f + RT4 * (RT2 + RT3) / (RT2 * RT3);
        float vin = (ratio / KDiv + RT4 / RT2) / g;
        float r = RT1 * (1.0f / vin - 1.0f);
        return 1.0f / (1.0f / (25.0f + T0K) + MathF.Log(r / R25) / Beta) - T0K;
    }

    private static double Volts(SimulationSnapshot snap, string pin) =>
        snap.Voltage(new PinRef(Micro, pin))!.Value - snap.Voltage(new PinRef(Micro, "GND"))!.Value;

    private static IReadOnlyDictionary<string, double> Last(LiveSimulation live) => SerialFrames.Parse(live.Serial(Micro)).Frames[^1];

    [QemuFact]
    public void N6_Estacion_LEDC_del_ESP32_pasa_de_PWM_a_reposo_alto_y_bajo()
    {
        string folder = Path.Combine(Path.GetTempPath(), "unicomp-pruebas", "estacion-ledc");
        Directory.CreateDirectory(folder);
        string source = File.ReadAllText(Path.Combine(QemuBench.Sketch!, "estacion_meteo.ino"))
            .Replace("void setup()", "void stationSetup()", StringComparison.Ordinal)
            .Replace("void loop()", "void stationLoop()", StringComparison.Ordinal);
        source += """

            #include <driver/ledc.h>
            #include <soc/ledc_reg.h>
            uint32_t ledcStart;
            unsigned ledcStage = 0;
            void setup() {
              stationSetup();
              ledc_timer_config_t timer = {};
              timer.speed_mode = LEDC_HIGH_SPEED_MODE;
              timer.duty_resolution = LEDC_TIMER_8_BIT;
              timer.timer_num = LEDC_TIMER_0;
              timer.freq_hz = 1000;
              timer.clk_cfg = LEDC_AUTO_CLK;
              ledc_timer_config(&timer);
              ledc_channel_config_t channel = {};
              channel.gpio_num = 25;
              channel.speed_mode = LEDC_HIGH_SPEED_MODE;
              channel.channel = LEDC_CHANNEL_0;
              channel.timer_sel = LEDC_TIMER_0;
              channel.duty = 64;
              ledc_channel_config(&channel);
              ledcStart = millis();
              Serial.println("# LEDC activo");
            }
            void loop() {
              stationLoop();
              uint32_t elapsed = millis() - ledcStart;
              if (ledcStage == 0 && elapsed >= 1000) {
                REG_WRITE(LEDC_HSCH0_CONF0_REG, (REG_READ(LEDC_HSCH0_CONF0_REG) & ~(1u << 2)) | (1u << 3));
                Serial.println("# LEDC alto"); ledcStage++;
              } else if (ledcStage == 1 && elapsed >= 2000) {
                ledc_set_duty(LEDC_HIGH_SPEED_MODE, LEDC_CHANNEL_0, 64);
                ledc_update_duty(LEDC_HIGH_SPEED_MODE, LEDC_CHANNEL_0);
                Serial.println("# LEDC reanudado"); ledcStage++;
              } else if (ledcStage == 2 && elapsed >= 3000) {
                REG_WRITE(LEDC_HSCH0_CONF0_REG, REG_READ(LEDC_HSCH0_CONF0_REG) & ~((1u << 2) | (1u << 3)));
                Serial.println("# LEDC bajo"); ledcStage++;
              }
            }
            """;
        File.WriteAllText(Path.Combine(folder, "estacion-ledc.ino"), source);
        var cli = new ArduinoCli(QemuBench.Cli!, QemuBench.StationCache) { ConfigFile = ArduinoToolchain.Detect()?.ConfigFile };
        var build = cli.BuildAsync(folder, "esp32:esp32:nodemcu-32s").GetAwaiter().GetResult();
        Assert.True(build.Ok, $"No compiló la estación con LEDC: {build.Message}\n{build.Log}");
        using var host = new ModuleMcuHost(() => QemuBench.Module);
        host.Load(Micro, build.Image!, Path.Combine(folder, "flash"), ArduinoCli.SoftApPassword(QemuBench.Sketch!));
        host.SetFirmware(Micro, host.Options(Micro)! with { ForwardGuestPorts = [] });
        using var live = new LiveSimulation(QemuBench.Catalog) { Micros = host };
        live.Set(QemuBench.Station());
        foreach (var (phase, min, max) in new[] { ("activo", 0.80, 0.85), ("alto", 3.29, 3.31), ("reanudado", 0.80, 0.85), ("bajo", -0.01, 0.01) })
        {
            while (!live.Serial(Micro).Contains("# LEDC " + phase, StringComparison.Ordinal))
            {
                var snap = live.Advance(0.05);
                Assert.True(snap.Time < 10, $"No llegó LEDC {phase}: {live.Serial(Micro)}");
            }
            double volts = Volts(live.Advance(0.001), "G25");
            output.WriteLine($"LEDC {phase}: {volts:0.000} V");
            Assert.InRange(volts, min, max);
        }
        Assert.Null(host.Micro(Micro)!.Fault);
        Assert.Equal(25.0, Last(live)["Tref_C"], 0.01);
        Assert.DoesNotContain(live.Snapshot!.Warnings, w => w.Code is "MICRO_CERRADO" or "MICRO_BUS" or "MICRO_SIN_ABRIR");
    }

    [QemuFact]
    public void F1_3_el_firmware_real_lee_la_NTC_y_el_3V3_con_las_tensiones_del_MNA()
    {
        var (live, host) = Start();
        using (host)
        using (live)
        {
            int frames = 1;
            QemuBench.UntilFrames(live, Micro, frames);
            foreach (double celsius in new[] { 10.0, 25.0, 60.0 })
            {
                live.SetStimulus("NTC1", celsius);
                frames += 2;
                var snap = QemuBench.UntilFrames(live, Micro, frames);
                var f = Last(live);
                double g32 = Volts(snap, "G32") * 1000, g35 = Volts(snap, "G35") * 1000;
                float expected = Temperature(g32, 2 * g35);
                output.WriteLine($"{celsius} °C: MNA G32 {g32:0.0} mV, G35 {g35:0.0} mV → prueba_firmware.py {expected:0.000} °C; el firmware imprime T {f["T_C"]:0.00} °C, vT {f["vT_mV"]} mV, 3V3 {f["v33_mV"]} mV");
                Assert.InRange(f["T_C"] - expected, -0.2, 0.2);
                Assert.InRange(f["T_C"] - celsius, -1.0, 1.0);
                Assert.InRange(f["v33_mV"], 3290, 3310);
                Assert.InRange(f["vT_mV"] - g32, -2, 2);
            }

            Assert.Null(host.Micro(Micro)!.Fault);
            Assert.DoesNotContain(live.Snapshot!.Warnings, w => w.Code is "MICRO_CERRADO" or "MICRO_SIN_ABRIR" or "MICRO_FRONTERA");
        }
    }

    [QemuStationModulesTheory]
    [InlineData("modulo-pre-scl", false)] [InlineData("modulo", true)]
    public void F1_4_el_escaneo_encuentra_0x38_y_0x77_y_las_medidas_siguen_al_estimulo(string moduleName, bool stretch)
    {
        string module = StationModule(moduleName);
        Assert.True(File.Exists(module), $"Falta el módulo requerido: {module}");
        var (live, host) = Start(module: module);
        using (host)
        using (live)
        {
            QemuBench.UntilFrames(live, Micro, 1);
            Assert.Equal(stretch, host.Micro(Micro)!.SupportsI2cStretch);
            var serial = SerialFrames.Parse(live.Serial(Micro));
            Assert.Contains("I2C: 0x38 0x77", serial.Comments);
            Assert.Contains("BMP280 en 0x77, chip-ID 0x58", serial.Comments);
            Assert.Contains("AHT20 en 0x38", serial.Comments);
            var f = Last(live);
            Assert.Equal((25.0, 50.0, 1013.25), (f["Tref_C"], f["HR_pct"], f["P_hPa"]));

            Assert.True(live.SetQuantity("M2", "T", 31.5));
            Assert.True(live.SetQuantity("M2", "HR", 72.5));
            Assert.True(live.SetQuantity("M2", "P", 905.4));
            QemuBench.UntilFrames(live, Micro, 4);
            f = Last(live);
            output.WriteLine($"AHT20 {f["Tref_C"]} °C {f["HR_pct"]} %, BMP280 {f["P_hPa"]} hPa, h {f["h_m"]} m");
            Assert.Equal(31.5, f["Tref_C"], 0.01);
            Assert.Equal(72.5, f["HR_pct"], 0.01);
            Assert.Equal(905.4, f["P_hPa"], 0.01);
            Assert.DoesNotContain(live.Snapshot!.Warnings, w => w.Code == "MICRO_BUS");
        }
    }

    [QemuFact]
    public void F1_5_el_firmware_real_mide_20_y_150_km_h()
    {
        var (live, host) = Start();
        using (host)
        using (live)
        {
            int frames = 1;
            QemuBench.UntilFrames(live, Micro, frames);
            foreach (double kmh in new[] { 20.0, 150.0 })
            {
                // El estímulo del KY-024 va en imanes por segundo; el firmware multiplica por a = 1,4514158 km/h por Hz.
                live.SetStimulus("M3", kmh / 1.4514158);
                frames += 3;
                QemuBench.UntilFrames(live, Micro, frames);
                var f = Last(live);
                output.WriteLine($"{kmh} km/h: el firmware imprime {f["v_kmh"]} km/h ({f["f_Hz"]} Hz)");
                Assert.InRange(f["v_kmh"], kmh * 0.99, kmh * 1.01);
                Assert.InRange(f["f_Hz"] * 1.4514158, kmh * 0.99, kmh * 1.01);
            }
        }
    }

    [QemuFact]
    public void F1_6_el_monitor_manda_ordenes_y_las_tramas_salen_por_el_3333()
    {
        var (live, host) = Start();
        using (host)
        using (live)
        {
            QemuBench.UntilFrames(live, Micro, 1);
            Assert.True(live.SendSerial(Micro, "cal?\n"));
            Assert.False(live.SendSerial("U9", "cal?\n"));
            QemuBench.UntilFrames(live, Micro, 2);
            Assert.Contains("# cal: R25=10000.0 B=3950.0", live.Serial(Micro), StringComparison.Ordinal);

            int port = host.Micro(Micro)!.ForwardedPort!.Value;
            using var client = new TcpClient();
            var received = new StringBuilder();
            var connect = client.ConnectAsync("127.0.0.1", port);
            Task? reading = null;
            int Frames() { lock (received) return SerialFrames.Parse(received.ToString()).Frames.Count; }
            // La red del softAP se arma en unos segundos virtuales (balizas, asociación y el saludo WPA2 de 4 vías).
            for (int i = 0; i < 150 && Frames() < 2; i++)
            {
                live.Advance(0.1);
                if (reading is null && connect.IsCompletedSuccessfully)
                {
                    var stream = client.GetStream();
                    reading = Task.Run(async () =>
                    {
                        var buffer = new byte[4096];
                        int n;
                        while ((n = await stream.ReadAsync(buffer)) > 0) lock (received) received.Append(Encoding.UTF8.GetString(buffer, 0, n));
                    });
                }
            }

            string tcp;
            lock (received) tcp = received.ToString();
            output.WriteLine($"127.0.0.1:{port} → (a los {live.Snapshot!.Time:0.0} s simulados)\n{tcp}\nRegistro del módulo:\n{host.Micro(Micro)!.ErrorTail}");
            var frames = SerialFrames.Parse(tcp);
            Assert.Contains("I2C: 0x38 0x77", frames.Comments);
            Assert.True(frames.Frames.Count >= 2, "por TCP no llegaron dos tramas");
            Assert.Contains(SerialFrames.Parse(live.Serial(Micro)).Frames, f => f["t_ms"] == frames.Frames[^1]["t_ms"]);
        }
    }

    /// <summary>
    /// Determinismo (§2.4.2) con QEMU y por la simulación en vivo: diez corridas de 2 s de la estación con la red aislada, cada
    /// una con tramos de tamaños distintos (como los que da el reloj de pared en la App), dan el mismo M2W (SHA-256 de todos sus
    /// registros), el mismo instante final, las mismas llamadas y conversiones y el mismo serie.
    /// </summary>
    [QemuFact]
    public void Diez_corridas_con_tramos_distintos_dan_la_misma_traza()
    {
        string? first = null;
        ulong firstInstructions = 0;
        for (int run = 0; run < 10; run++)
        {
            var (live, host) = Start(trace: true);
            using (host)
            using (live)
            {
                var random = new Random(run);
                int left = 20_000;   // pasos de 100 µs: 2 s
                while (left > 0)
                {
                    int steps = Math.Min(left, run == 0 ? 500 : random.Next(1, 40 * run));
                    live.Advance(steps * LiveSimulation.StepSeconds);
                    left -= steps;
                }
                var micro = host.Micro(Micro)!;
                Assert.Null(micro.Fault);
                var c = micro.Counters;
                string trace = $"M2W {micro.TraceHash}, llamadas {c.Calls}, ADC {c.AdcConversions}, en {micro.ReachedNs} ns, serie {live.Serial(Micro).Length} B";
                output.WriteLine($"corrida {run}: {trace}, instrucciones {c.Instructions}");
                Assert.True(c.Instructions > 100_000_000, trace);
                trace += "\n" + live.Serial(Micro);
                if (first is null) (first, firstInstructions) = (trace, c.Instructions);
                else Assert.Equal(first, trace);
                // Igual a la instrucción (parche 0006): el reinicio del APP CPU que hace el arranque dejaba correr la otra CPU hasta
                // que el bucle principal de QEMU lo atendía, de 0 a miles de instrucciones según la carga del equipo.
                Assert.Equal(firstInstructions, c.Instructions);
            }
        }
    }

    [QemuFact]
    public void Matar_el_modulo_a_mitad_de_la_estacion_lo_deja_en_rojo_y_el_circuito_sigue()
    {
        var (live, host) = Start();
        using (host)
        using (live)
        {
            QemuBench.UntilFrames(live, Micro, 1);
            var micro = host.Micro(Micro)!;
            micro.Kill();
            Assert.True(micro.Exited.WaitOne(TimeSpan.FromSeconds(10)), "el módulo no murió");
            double t = live.Snapshot!.Time;
            var snap = live.Advance(0.2);
            var w = Assert.Single(snap.Warnings, w => w.Code == "MICRO_CERRADO");
            Assert.Equal(("M1", Severity.Error), (w.ComponentId, w.Severity));
            Assert.StartsWith("El micro M1 se cerró (código -1)", w.Message, StringComparison.Ordinal);
            Assert.Equal(t + 0.2, snap.Time, 6);

            // Rearmar abre otro módulo, que borra el eFuse que el muerto no pudo borrar.
            live.Reset();
            Assert.DoesNotContain(live.Advance(0.01).Warnings, x => x.Code is "MICRO_CERRADO" or "MICRO_SIN_ABRIR");
            Assert.Null(host.Micro(Micro)!.Fault);
            string folder = Path.Combine(Path.GetTempPath(), "unicomp-mcu-esp32");
            foreach (string efuse in Directory.EnumerateFiles(folder, "*.efuse"))
                Assert.True(Alive(int.Parse(Path.GetFileNameWithoutExtension(efuse), System.Globalization.CultureInfo.InvariantCulture)), $"quedó el eFuse de un módulo muerto: {efuse}");
        }

        static bool Alive(int pid)
        {
            try
            {
                using var p = Process.GetProcessById(pid);
                return !p.HasExited;
            }
            catch (ArgumentException)
            {
                return false;
            }
        }
    }

    /// <summary>F1.4, tercera parte: el módulo AHT20+BMP280 sin sus resistencias de pull-up, con el firmware real.</summary>
    [QemuStationModulesTheory]
    [InlineData("modulo-pre-scl", false)] [InlineData("modulo", true)]
    public void Sin_pull_ups_el_firmware_real_no_encuentra_los_sensores_y_el_bus_dice_la_causa(string moduleName, bool stretch)
    {
        var bare = QemuBench.Catalog with
        {
            Components = [.. QemuBench.Catalog.Components.Select(d => d.Id != "AHT20_BMP280" ? d : d with
            {
                Electrical = d.Electrical with { Params = new Dictionary<string, double>(d.Electrical!.Params!) { ["pullup"] = 0 } },
            })],
        };
        string module = StationModule(moduleName);
        Assert.True(File.Exists(module), $"Falta el módulo requerido: {module}");
        var (live, host) = Start(catalog: bare, module: module);
        using (host)
        using (live)
        {
            QemuBench.UntilFrames(live, Micro, 1);
            Assert.Equal(stretch, host.Micro(Micro)!.SupportsI2cStretch);
            var serial = SerialFrames.Parse(live.Serial(Micro));
            output.WriteLine(string.Join("\n", serial.Comments));
            Assert.Contains("I2C: ningun dispositivo", serial.Comments);
            Assert.Contains("AHT20: no encontrado en 0x38", serial.Comments);
            // Antes de que Wire ponga los pull-ups internos el bus no sube, y con ellos sube despacio: una causa o las dos, y las dos
            // nombran el pull-up y el NACK.
            var bus = live.Snapshot!.Warnings.Where(w => w.Code == "MICRO_BUS").ToList();
            Assert.NotEmpty(bus);
            Assert.All(bus, w =>
            {
                output.WriteLine(w.Message);
                Assert.Equal(Severity.Error, w.Severity);
                Assert.Contains("pull-up", w.Message, StringComparison.Ordinal);
                Assert.Contains("NACK", w.Message, StringComparison.Ordinal);
            });
            Assert.Null(host.Micro(Micro)!.Fault);
        }
    }

    private static string StationModule(string name) => Path.Combine(
        Path.GetDirectoryName(Path.GetDirectoryName(QemuBench.Module))!, name, McuModuleLocator.Esp32Exe);
}

[SupportedOSPlatform("windows")]
public sealed class QemuStationModulesTheoryAttribute : TheoryAttribute
{
    public QemuStationModulesTheoryAttribute() => Skip = QemuBench.Missing;
}
