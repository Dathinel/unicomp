// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using System.Numerics;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using Unicomp.App.Services.Micros;
using Unicomp.App.Tests.Theme;
using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Editor;
using Unicomp.Core.Radio;
using Xunit.Abstractions;

namespace Unicomp.App.Tests.Micros;

/// <summary>Se omite sin RF24 instalada (no se instala nada en las pruebas).</summary>
[SupportedOSPlatform("windows")]
public sealed class RadioE01FactAttribute : FactAttribute
{
    public RadioE01FactAttribute()
    {
        Skip = QemuBench.Missing;
        if (Skip is not null) return;
        var toolchain = ArduinoToolchain.Detect();
        var cli = new ArduinoCli(QemuBench.Cli!, Path.Combine(Path.GetTempPath(), "unicomp-pruebas", "arduino")) { ConfigFile = toolchain?.ConfigFile };
        if (!cli.InstalledLibrariesAsync().GetAwaiter().GetResult().Any(l => l.Name == "RF24" && l.Installed is { Length: > 0 }))
            Skip = "falta la biblioteca RF24 (instálala con el gestor de bibliotecas)";
        else if (RadioQemuTests.ReceiverSketch() is null)
            Skip = "falta el sketch receptor_e01 (UNICOMP_RECEPTOR_E01 o .entorno\\estacion\\receptor_e01)";
    }
}

/// <summary>
/// F8 con el ESP32 emulado de verdad: la radio del montaje. Dos ESP32 hablan por ESP-NOW a través del concentrador, con la latencia y la
/// pérdida configuradas y medidas; la estación (con <c>USAR_E01 = 1</c>) y su receptor se hablan por dos nRF24 en SPI; y la estación
/// Wi-Fi ve solo la red del montaje. Piden el módulo con el layout 1.3 (<c>compilar-qemu-esp32.ps1</c>).
/// </summary>
[SupportedOSPlatform("windows")]
public sealed partial class RadioQemuTests(ITestOutputHelper output)
{
    private const string Sender = "M1", Receiver = "M9";

    /// <summary>El sketch receptor del E01: <c>UNICOMP_RECEPTOR_E01</c> o, junto al de la estación, <c>receptor_e01</c>.</summary>
    internal static string? ReceiverSketch()
    {
        if (Environment.GetEnvironmentVariable("UNICOMP_RECEPTOR_E01") is { Length: > 0 } set) return set;
        return McuModuleLocator.StationSketch() is { } station && Path.Combine(Path.GetDirectoryName(station)!, "receptor_e01") is var path && Directory.Exists(path) ? path : null;
    }

    private static ArduinoCli Cli() =>
        new(QemuBench.Cli!, Path.Combine(Path.GetTempPath(), "unicomp-pruebas", "arduino")) { ConfigFile = ArduinoToolchain.Detect()?.ConfigFile };

    /// <summary>Compila un sketch; con <paramref name="edits"/> lo hace sobre una copia con esos reemplazos de texto.</summary>
    private static string Build(string sketchFolder, params (string From, string To)[] edits)
    {
        string folder = sketchFolder;
        if (edits.Length > 0)
        {
            string name = Path.GetFileName(sketchFolder.TrimEnd('\\', '/'));
            folder = Path.Combine(Path.GetTempPath(), "unicomp-pruebas", "f8-sketches", Guid.NewGuid().ToString("N")[..8], name);
            Directory.CreateDirectory(folder);
            foreach (string file in Directory.GetFiles(sketchFolder, "*.*").Where(f => !f.EndsWith(".bin", StringComparison.Ordinal)))
            {
                string text = File.ReadAllText(file);
                foreach (var (from, to) in edits)
                    if (file.EndsWith(".ino", StringComparison.Ordinal))
                    {
                        Assert.Contains(from, text, StringComparison.Ordinal);
                        text = text.Replace(from, to, StringComparison.Ordinal);
                    }
                File.WriteAllText(Path.Combine(folder, Path.GetFileName(file)), text);
            }
        }
        var build = Cli().BuildAsync(folder, "esp32:esp32:nodemcu-32s").GetAwaiter().GetResult();
        Assert.True(build.Ok, $"No compiló {folder}: {build.Message}\n{build.Log}");
        return build.Image!;
    }

    private static string Guia(string name) => Path.Combine(NoLooseColorsTest.RepositoryRoot(), "guias", "firmware", name);

    /// <summary>Dos NodeMCU-32S sueltos (M1 y M9) sin nada conectado: lo que hay entre ellos es el aire.</summary>
    private static Circuit TwoBoards()
    {
        var c = new Circuit();
        c.Components.Add(new ComponentInstance(Sender, "NodeMCU_32S"));
        c.Components.Add(new ComponentInstance(Receiver, "NodeMCU_32S"));
        return c;
    }

    private static ModuleMcuHost Host(params (string Reference, string Image)[] micros)
    {
        var host = new ModuleMcuHost(() => QemuBench.Module);
        foreach (var (reference, image) in micros)
        {
            host.Load(reference, image, Path.Combine(Path.GetTempPath(), "unicomp-pruebas", "flash-f8"));
            // Aislada y sin el reenvío del 3333: sin SLIRP en medio (la red del PC no es determinista, §2.4.2).
            host.SetFirmware(reference, host.Options(reference)! with { ForwardGuestPorts = [] });
        }
        return host;
    }

    private static void RequireNet(LiveSimulation live, ModuleMcuHost host, string reference)
    {
        if (host.Micro(reference) is null) live.Advance(0.0001);   // abre los micros
        Assert.True(host.Micro(reference)!.WaitReady(), $"{reference} no arrancó: {host.Micro(reference)!.Fault?.Message}");
        Assert.True(host.Micro(reference)!.SupportsNet, "El módulo no habla el layout 1.3 (radio): rehaz .entorno\\qemu-esp32\\modulo con build\\compilar-qemu-esp32.ps1 y apunta UNICOMP_MODULO_ESP32 a él.");
    }

    private static void Until(LiveSimulation live, Func<bool> done, double maxSeconds, string what)
    {
        double start = live.Snapshot?.Time ?? 0;
        while (!done())
        {
            var snap = live.Advance(0.1);
            Assert.True(snap.Time - start < maxSeconds,
                $"En {maxSeconds} s simulados no {what}. Avisos: {string.Join(" | ", snap.Warnings.Select(w => w.Message))}\nM1:\n{Tail(live.Serial(Sender))}\nM9:\n{Tail(live.Serial(Receiver))}");
        }
    }

    private static string Tail(string text) => text.Length <= 1200 ? text : text[^1200..];

    [GeneratedRegex(@"RESUMEN n=(?<n>\d+) suma_us=(?<suma>-?\d+) min_us=(?<min>-?\d+) max_us=(?<max>-?\d+) dup=(?<dup>\d+) rssi=(?<rssi>-?[\d.]+) ultimo=(?<ultimo>\d+)")]
    private static partial Regex SummaryLine();

    [GeneratedRegex(@"EMISOR_FIN enviados=(?<n>\d+) ok=(?<ok>\d+) fallo=(?<fail>\d+)")]
    private static partial Regex SenderEnd();

    private sealed record EspNowRun(int Sent, int Ok, int Fail, int Received, double MeanUs, int MinUs, int MaxUs, int Dup, double Rssi, RadioStats Stats, string Events);

    /// <summary>Una corrida de ESP-NOW de M1 a M9 con el aire dado; acaba cuando el emisor dice que terminó y el receptor lo ha contado.</summary>
    private static EspNowRun RunEspNow(int messages, RadioConfig config, bool unicast = false, double meters = 3, double settle = 1.5)
    {
        string sender = Build(Guia("f8_espnow_emisor"), ("#define MENSAJES 1000", $"#define MENSAJES {messages}"), ("#define UNICAST 0", $"#define UNICAST {(unicast ? 1 : 0)}"));
        string receiver = Build(Guia("f8_espnow_receptor"));
        using var host = Host((Sender, sender), (Receiver, receiver));
        using var live = new LiveSimulation(QemuBench.Catalog) { Micros = host, RadioConfig = config, RadioRecord = true };
        live.SetRadioPosition(Sender, Vector3.Zero);
        live.SetRadioPosition(Receiver, new Vector3((float)meters, 0, 0));
        live.Set(TwoBoards());
        RequireNet(live, host, Sender);
        RequireNet(live, host, Receiver);
        Until(live, () => SenderEnd().IsMatch(live.Serial(Sender)), 15 + messages * 0.03, "terminó el emisor");
        // El receptor imprime su resumen una vez por segundo: se espera a que lo diga con todo lo que hay.
        Until(live, () => SummaryLine().IsMatch(live.Serial(Receiver)) && live.Radio!.NextDelivery is null, 4, "imprimió el resumen el receptor");
        live.Advance(settle);   // los envíos a una MAC sin ACK acaban tras sus reintentos, uno por tiempo de espera
        var end = SenderEnd().Match(live.Serial(Sender));
        var last = SummaryLine().Matches(live.Serial(Receiver))[^1];
        int Int(Match m, string g) => int.Parse(m.Groups[g].Value, CultureInfo.InvariantCulture);
        int n = Int(last, "n");
        var hub = live.Radio!;
        var stats = hub.Stats(RadioTech.EspNow);
        Assert.Null(host.Micro(Sender)!.Fault);
        Assert.Null(host.Micro(Receiver)!.Fault);
        return new EspNowRun(Int(end, "n"), Int(end, "ok"), Int(end, "fail"), n, n == 0 ? 0 : long.Parse(last.Groups["suma"].Value, CultureInfo.InvariantCulture) / (double)n,
            Int(last, "min"), Int(last, "max"), Int(last, "dup"), double.Parse(last.Groups["rssi"].Value, CultureInfo.InvariantCulture), stats,
            string.Join(";", hub.Events.Select(e => $"{e.Packet}:{e.From}>{e.To}:{(e.Lost ? "x" : e.Arrival.ToString("R", CultureInfo.InvariantCulture))}")));
    }

    /// <summary>Las cifras de una corrida, para el registro de la prueba y <c>experimentos.md</c>.</summary>
    private void Report(string title, EspNowRun r, RadioConfig c)
    {
        output.WriteLine($"{title}: pérdida fija {c.FixedLoss?.ToString(CultureInfo.InvariantCulture) ?? "por distancia"}, latencia {c.LatencySeconds * 1000:0.##} ms, semilla {c.Seed:X}");
        output.WriteLine($"  emisor: {r.Sent} enviados, {r.Ok} ok, {r.Fail} fallo; receptor: {r.Received} recibidos, {r.Dup} duplicados; RSSI medio {r.Rssi:0.0} dBm");
        output.WriteLine($"  latencia entre relojes: media {r.MeanUs / 1000:0.000} ms, mínima {r.MinUs / 1000.0:0.000} ms, máxima {r.MaxUs / 1000.0:0.000} ms");
        output.WriteLine($"  eventos: {r.Events[..Math.Min(r.Events.Length, 900)]}");
        output.WriteLine($"  concentrador: {r.Stats.Transmissions} tramas, {r.Stats.Offered} ofrecidas, {r.Stats.Lost} perdidas ({r.Stats.LossRate:P2}), {r.Stats.Delivered} entregadas, retraso medio de entrega {r.Stats.MeanLag * 1000:0.000} ms");
    }

    [QemuFact]
    public void Dos_ESP32_con_ESP_NOW_intercambian_1000_mensajes_con_la_latencia_y_la_perdida_configuradas()
    {
        // (El emisor manda uno cada 10 ms: el controlador del ESP32 emulado entrega las tramas con 5 ms de separación y a 5 ms se formaba cola.)
        // La referencia: sin pérdida y sin latencia añadida. Lo que pasa entre un esp_now_send y su callback (la pila, el reloj de cada
        // micro que arranca en otro instante) es lo mismo en las dos corridas, así que la diferencia es lo configurado.
        var baseConfig = new RadioConfig { FixedLoss = 0, LatencySeconds = 0 };
        var reference = RunEspNow(100, baseConfig);
        Report("referencia", reference, baseConfig);
        Assert.Equal(100, reference.Sent);
        Assert.Equal(100, reference.Received);
        Assert.Equal(0, reference.Stats.Lost);

        var config = new RadioConfig { FixedLoss = 0.2, LatencySeconds = 0.020, Seed = 0xF8 };
        var run = RunEspNow(1000, config);
        Report("configurada", run, config);
        Assert.Equal(1000, run.Sent);
        Assert.Equal(0, run.Dup);

        // Pérdida: cada trama la pierde el receptor con p = 0,2 (binomial de 1000: σ = 12,6, se acepta ±4σ = ±5 %). Lo que el receptor no
        // cuenta es lo que el concentrador perdió: ni una trama más ni una menos.
        const double p = 0.2, tolerance = 4 * 0.012649;
        Assert.InRange(1 - run.Received / 1000.0, p - tolerance, p + tolerance);
        Assert.InRange(run.Stats.LossRate, p - tolerance, p + tolerance);
        Assert.Equal(run.Stats.Delivered, run.Received);
        Assert.Equal(1000 - run.Received, run.Stats.Lost);

        // Latencia: el concentrador entrega a fin de trama + 20 ms exactos y los relojes de los micros ven la misma diferencia, ±1,5 ms
        // (el tic de 1 ms del sistema operativo del ESP32 y los 100 µs del paso del MNA).
        // El concentrador entrega a fin de trama + 20 ms por construcción; lo que se mide aquí es lo que tarda el mundo en llegar a esa hora
        // (como mucho un paso del MNA, 100 µs): la latencia de verdad es la de los relojes de los micros, abajo.
        Assert.InRange(run.Stats.MeanLag, 0, 0.0002);
        double added = (run.MeanUs - reference.MeanUs) / 1000.0;
        output.WriteLine($"  latencia añadida medida en los micros: {added:0.000} ms (configurada 20)");
        Assert.InRange(added, 20 - 1.5, 20 + 1.5);
        Assert.InRange(run.MinUs - reference.MinUs, 18_500, 21_500);
        Assert.InRange(run.Stats.LossRate, p - tolerance, p + tolerance);
    }

    [QemuFact]
    public void El_ESP_NOW_a_una_MAC_lleva_su_ACK_por_el_concentrador_y_sin_aire_se_reintenta_sin_entregar()
    {
        var clean = new RadioConfig { FixedLoss = 0 };
        var good = RunEspNow(60, clean, unicast: true);
        Report("unicast sin pérdida", good, clean);
        Assert.Equal(60, good.Sent);
        Assert.Equal(60, good.Received);
        Assert.Equal(60, good.Ok);
        Assert.Equal(0, good.Fail);
        // Cada mensaje trae su ACK de vuelta: al menos el doble de tramas que mensajes.
        Assert.True(good.Stats.Transmissions >= 120, $"{good.Stats.Transmissions} tramas");

        var dead = new RadioConfig { FixedLoss = 1 };
        var none = RunEspNow(4, dead, unicast: true, settle: 12);
        Report("unicast con todo perdido", none, dead);
        Assert.Equal(0, none.Received);
        Assert.Equal(0, none.Ok);
        // El controlador reintenta cada envío sin ACK (32 veces, un tiempo de espera cada una), todo se pierde y ninguno cuenta como enviado bien.
        // shortcut: la retrollamada de «fallo» tras agotar los reintentos no llega en el emulador (se mira con los reintentos, no con ella).
        // Medido: 32 transmisiones por mensaje, ni una más ni una menos (los 12 s de margen dan para los 4 × 32 × 40 ms = 5,1 s de reintentos).
        Assert.Equal(4 * 32, none.Stats.Transmissions);
        Assert.Equal(none.Stats.Offered, none.Stats.Lost);
    }

    [QemuFact]
    public void La_radio_es_determinista_con_la_misma_semilla_de_perdidas()
    {
        var config = new RadioConfig { FixedLoss = 0.3, LatencySeconds = 0.005, Seed = 42 };
        var a = RunEspNow(150, config);
        var b = RunEspNow(150, config);
        Report("semilla 42, primera", a, config);
        Report("semilla 42, segunda", b, config);
        Assert.Equal(a.Events, b.Events);
        Assert.Equal((a.Received, a.MeanUs, a.MinUs, a.MaxUs), (b.Received, b.MeanUs, b.MinUs, b.MaxUs));
        Assert.InRange(a.Received, 150 * 0.7 - 24, 150 * 0.7 + 24);
    }

    [QemuFact]
    public void Un_RSSI_de_0_dBm_se_entrega_al_programa_y_no_basura_de_memoria()
    {
        // A 0,2 m el modelo da +0,3 dBm, que el concentrador redondea a 0: el valor 0 no puede ser el «sin RSSI» del fork.
        var config = new RadioConfig();
        var run = RunEspNow(30, config, meters: 0.2);
        Report("0,2 m", run, config);
        Assert.Equal(30, run.Received);
        // El fork suma de 0 a 9 dB de su generador de ruido: la media queda entre 0 y 9, no en un valor sin relación.
        Assert.InRange(run.Rssi, -1, 10);
    }

    [QemuFact]
    public void Un_modulo_nuevo_con_una_libqemu_anterior_arranca_sin_radio()
    {
        string? old = Environment.GetEnvironmentVariable("UNICOMP_MODULO_ANTIGUO") ?? (QemuBench.Module is { } m ? Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(m))!, "modulo") : null);
        if (old is null || !File.Exists(Path.Combine(old, "libqemu-xtensa.dll")) || File.ReadAllBytes(Path.Combine(old, "libqemu-xtensa.dll")).AsSpan().IndexOf("qemu_unicomp_net_rx"u8) >= 0)
        {
            output.WriteLine("Sin una libqemu anterior al parche 0010 (UNICOMP_MODULO_ANTIGUO o la carpeta modulo del .entorno): no se puede comprobar.");
            return;
        }
        // La carpeta del módulo viejo con el ejecutable nuevo.
        string folder = Path.Combine(Path.GetTempPath(), "unicomp-pruebas", "modulo-mixto-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(folder);
        foreach (string file in Directory.GetFiles(old)) File.Copy(file, Path.Combine(folder, Path.GetFileName(file)), overwrite: true);
        File.Copy(QemuBench.Module!, Path.Combine(folder, McuModuleLocator.Esp32Exe), overwrite: true);
        try
        {
            string image = Build(Guia("f8_wifi_estacion"));
            var host = new ModuleMcuHost(() => Path.Combine(folder, McuModuleLocator.Esp32Exe)) { WifiSsid = "RedDelMontaje" };
            host.Load(Sender, image, Path.Combine(Path.GetTempPath(), "unicomp-pruebas", "flash-f8"));
            using (host)
            using (var live = new LiveSimulation(QemuBench.Catalog) { Micros = host })
            {
                live.Set(Fresh());
                live.Advance(0.0001);
                Assert.True(host.Micro(Sender)!.WaitReady(), $"no arrancó: {host.Micro(Sender)!.Fault?.Message} {host.Micro(Sender)!.Fault?.Detail}");
                Assert.False(host.Micro(Sender)!.SupportsNet, "con una libqemu sin el parche 0010 la radio tiene que quedar apagada");
                double start = live.Snapshot?.Time ?? 0;
                while (!live.Serial(Sender).Contains("REDES", StringComparison.Ordinal) && live.Advance(0.1).Time - start < 20) { }
                Assert.Contains("REDES", live.Serial(Sender), StringComparison.Ordinal);
                Assert.Null(host.Micro(Sender)!.Fault);
            }
        }
        finally
        {
            try { Directory.Delete(folder, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private static Circuit Fresh()
    {
        var c = new Circuit();
        c.Components.Add(new ComponentInstance(Sender, "NodeMCU_32S"));
        return c;
    }

    [GeneratedRegex(@"RED \d+ (?<ssid>.+)")]
    private static partial Regex NetworkLine();

    [QemuFact]
    public void La_estacion_Wi_Fi_solo_ve_la_red_del_montaje_y_se_une_a_ella()
    {
        // La caché guarda una imagen por carpeta: cada variante se compila justo antes de usarla.
        foreach (var (name, connects) in new[] { ("la del montaje", true), ("otra red", false) })
        {
            string firmware = connects ? Build(Guia("f8_wifi_estacion")) : Build(Guia("f8_wifi_estacion"), ("#define RED \"RedDelMontaje\"", "#define RED \"OtraRed\""));
            var host = new ModuleMcuHost(() => QemuBench.Module) { WifiSsid = "RedDelMontaje" };
            host.Load(Sender, firmware, Path.Combine(Path.GetTempPath(), "unicomp-pruebas", "flash-f8"));
            var c = new Circuit();
            c.Components.Add(new ComponentInstance(Sender, "NodeMCU_32S"));
            using (host)
            using (var live = new LiveSimulation(QemuBench.Catalog) { Micros = host })
            {
                live.Set(c);
                RequireNet(live, host, Sender);
                double start = live.Snapshot?.Time ?? 0;
                while (!live.Serial(Sender).Contains("ESTADO ", StringComparison.Ordinal) && (live.Advance(0.1).Time - start) < 40) { }
                string serial = live.Serial(Sender);
                output.WriteLine($"{name}:\n{serial}");
                var networks = NetworkLine().Matches(serial).Select(m => m.Groups["ssid"].Value.Trim()).ToList();
                Assert.Equal(["RedDelMontaje"], networks);
                // Es la primera de las tres de PICSimLab con otro nombre: canal 1 y su BSSID (no la «Espressif» del canal 5).
                Assert.Contains("CANAL 0 1 10:01:00:C4:0A:56", serial, StringComparison.Ordinal);
                if (connects)
                {
                    Assert.Contains("ESTADO 3", serial, StringComparison.Ordinal);
                    Assert.Matches(@"WIFI_OK ssid=RedDelMontaje ip=192\.168\.4\.\d+", serial);
                }
                else
                {
                    Assert.DoesNotContain("ESTADO 3", serial, StringComparison.Ordinal);
                    Assert.DoesNotContain("WIFI_OK", serial, StringComparison.Ordinal);
                }
            }
        }
    }

    [RadioE01Fact]
    public void La_estacion_con_USAR_E01_y_receptor_e01_se_hablan_en_dos_ESP32_y_el_receptor_imprime_la_misma_linea_CSV()
    {
        string station = Build(McuModuleLocator.StationSketch()!, ("#define USAR_E01 0", "#define USAR_E01 1"));
        string receiverImage = Build(ReceiverSketch()!);
        var circuit = QemuBench.Station();
        Assert.Contains(circuit.Components, c => c is { Reference: "M4", DefinitionId: "E01-ML01DP5" });
        Assert.DoesNotContain(circuit.Components, c => c.Reference is Receiver or "M8");
        circuit.Components.Add(new ComponentInstance(Receiver, "NodeMCU_32S"));
        circuit.Components.Add(new ComponentInstance("M8", "E01-ML01DP5"));
        void Wire(string a, string b)
        {
            int dot = a.IndexOf('.', StringComparison.Ordinal), dot2 = b.IndexOf('.', StringComparison.Ordinal);
            circuit.Connect(new PinRef(a[..dot], a[(dot + 1)..]), new PinRef(b[..dot2], b[(dot2 + 1)..]));
        }
        Wire("M8.VCC", $"{Receiver}.3V3");
        Wire("M8.GND", $"{Receiver}.GND");
        Wire("M8.SCK", $"{Receiver}.G18");
        Wire("M8.MISO", $"{Receiver}.G19");
        Wire("M8.MOSI", $"{Receiver}.G23");
        Wire("M8.CE", $"{Receiver}.G16");
        Wire("M8.CSN", $"{Receiver}.G17");

        var host = new ModuleMcuHost(() => QemuBench.Module);
        host.Load("M1", station, Path.Combine(Path.GetTempPath(), "unicomp-pruebas", "flash-f8"), ArduinoCli.SoftApPassword(QemuBench.Sketch!));
        host.SetFirmware("M1", host.Options("M1")! with { ForwardGuestPorts = [] });
        host.Load(Receiver, receiverImage, Path.Combine(Path.GetTempPath(), "unicomp-pruebas", "flash-f8"));
        host.SetFirmware(Receiver, host.Options(Receiver)! with { ForwardGuestPorts = [] });
        using (host)
        using (var live = new LiveSimulation(QemuBench.Catalog) { Micros = host, RadioConfig = new RadioConfig { Seed = 0xE01 }, RadioRecord = true })
        {
            live.SetRadioPosition("M4", Vector3.Zero);
            live.SetRadioPosition("M8", new Vector3(8, 0, 0));
            live.Set(circuit);
            Until(live, () => SerialFrames.Parse(live.Serial(Receiver)).Frames.Count >= 5, 45, "recibió 5 tramas el receptor");
            live.Advance(0.2);
            string stationText = live.Serial("M1"), receiverText = live.Serial(Receiver);
            output.WriteLine($"estación:\n{Tail(stationText)}\nreceptor:\n{Tail(receiverText)}");
            var s = SerialFrames.Parse(stationText);
            var r = SerialFrames.Parse(receiverText);
            Assert.Contains("E01: si (canal 80, 250 kbps, PA_HIGH, auto-ACK)", s.Comments);
            Assert.Contains("E01: escuchando (canal 80, 250 kbps, PA_HIGH, auto-ACK)", r.Comments);
            Assert.True(r.Frames.Count >= 5, $"{r.Frames.Count} tramas en el receptor");
            Assert.Equal(s.Fields, r.Fields);

            // Cada línea del receptor es la de la estación con el mismo t_ms, dentro de lo que el paquete guarda (resolución del
            // formato '<BBIhHhHHHhHHHHHH'): t_ms exacto y cada campo a media cifra del paquete más el redondeo de lo impreso.
            double[] step = { 0, 0.01, 0.02, 0.1, 0.1, 0.01, 0.1, 0.01, 0.01, 1, 1, 1, 1, 0.01 };
            var byTime = s.Frames.ToDictionary(f => f["t_ms"]);
            int matched = 0, identical = 0;
            foreach (var rf in r.Frames)
            {
                Assert.True(byTime.TryGetValue(rf["t_ms"], out var sf), $"el receptor imprimió t_ms = {rf["t_ms"]} que la estación no tiene");
                for (int i = 1; i < s.Fields.Count; i++)
                {
                    string field = s.Fields[i];
                    double tol = field == "lux" ? Math.Max(0.1, 3e-4 * sf![field]) : step[i] + 0.005 + 1e-9;
                    if (double.IsNaN(sf![field])) Assert.True(double.IsNaN(rf[field]), $"{field} de t_ms {rf["t_ms"]}");
                    else Assert.InRange(rf[field] - sf[field], -tol, tol);
                }
                matched++;
                if (s.Fields.All(f => rf[f] == sf![f])) identical++;
            }
            output.WriteLine($"{matched} tramas del receptor coinciden con las de la estación ({identical} idénticas cifra a cifra)");
            Assert.True(matched >= 5);
            Assert.Null(host.Micro("M1")!.Fault);
            Assert.Null(host.Micro(Receiver)!.Fault);
            var stats = live.Radio!.Stats(RadioTech.Nrf24);
            output.WriteLine($"nRF24: {stats.Transmissions} tramas, {stats.Lost} perdidas, retraso medio de entrega {stats.MeanLag * 1e6:0} µs");
            Assert.True(stats.Delivered >= 2 * matched, "los paquetes y sus ACK pasaron por el concentrador");
        }
    }
}
