using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Text;
using Unicomp.App.Services.Micros;
using Unicomp.Core.Circuit;
using Unicomp.Core.Editor;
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

    private static (LiveSimulation Live, ModuleMcuHost Host) Start(Circuit? circuit = null)
    {
        var host = new ModuleMcuHost(() => QemuBench.Module);
        // Como «Compilar y cargar»: la clave del softAP sale del sketch («sensores26»), para entrar en su red WPA2.
        host.Load(Micro, QemuBench.StationImage, Path.Combine(Path.GetTempPath(), "unicomp-pruebas", "flash"), ArduinoCli.SoftApPassword(QemuBench.Sketch));
        var live = new LiveSimulation(QemuBench.Catalog) { Micros = host };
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

    [QemuFact]
    public void F1_4_el_escaneo_encuentra_0x38_y_0x77_y_las_medidas_siguen_al_estimulo()
    {
        var (live, host) = Start();
        using (host)
        using (live)
        {
            QemuBench.UntilFrames(live, Micro, 1);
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
}
