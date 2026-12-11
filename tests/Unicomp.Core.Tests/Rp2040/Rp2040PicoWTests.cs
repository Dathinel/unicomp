// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Code;
using Unicomp.Core.Rp2040;
using Xunit.Abstractions;

namespace Unicomp.Core.Tests.Rp2040;

/// <summary>
/// La Pico W: los avisos de BoardLint (el Wi-Fi y el LED de la placa, en Arduino y en MicroPython; la Pico no) y su CYW43439 emulado por
/// el bus gSPI (el LED_BUILTIN por WL_GPIO0 y un Wi-Fi sin redes) con sketches de Arduino-Pico para rpipicow.
/// </summary>
public sealed class Rp2040PicoWTests(ITestOutputHelper output)
{
    private const ulong Ms = 1_000_000_000;
    private static Catalog.McuCard Card(string id) => Rp2040CosimTests.Catalog.Value.Get(id).Electrical.Mcu!;

    [Fact]
    public void El_WiFi_y_el_LED_de_la_Pico_W_avisan_en_Arduino()
    {
        var files = new Dictionary<string, string>
        {
            ["sketch.ino"] = "#include <WiFi.h>\nvoid setup() { pinMode(LED_BUILTIN, OUTPUT); WiFi.begin(\"red\", \"clave\"); }\nvoid loop() { digitalWrite(LED_BUILTIN, HIGH); }\n",
        };
        var found = BoardLint.Check(files, Card("Placa_Pico_W"));
        Assert.Contains(found, d => d.Severity == DiagnosticSeverity.Warning && d.Message.Contains("CYW43439", StringComparison.Ordinal) && d.Message.Contains("Wi-Fi", StringComparison.Ordinal) && d.Start.Line == 1);
        // El LED de la placa ya va (por el WL_GPIO0 de la radio emulada): LED_BUILTIN no avisa.
        Assert.DoesNotContain(found, d => d.Message.Contains("LED", StringComparison.Ordinal));
        Assert.DoesNotContain(BoardLint.Check(files, Card("Placa_Pico")), d => d.Message.Contains("CYW43439", StringComparison.Ordinal));
    }

    [Fact]
    public void El_WiFi_y_el_LED_de_la_Pico_W_avisan_en_MicroPython()
    {
        var files = new Dictionary<string, string>
        {
            ["main.py"] = "# network.WLAN en un comentario no cuenta\nimport network\nfrom machine import Pin\nled = Pin(\"LED\", Pin.OUT)\nwlan = network.WLAN(network.STA_IF)\n",
        };
        var found = BoardLint.CheckPython(files, Card("Placa_Pico_W"));
        // Con el MicroPython de la Pico W el LED va: solo avisa el Wi-Fi, que no encuentra redes.
        var one = Assert.Single(found);
        Assert.Contains("aire sin redes", one.Message, StringComparison.Ordinal);
        Assert.Equal(1, one.Start.Line);
        Assert.Empty(BoardLint.CheckPython(files, Card("Placa_Pico")));
        Assert.Empty(BoardLint.CheckPython(new Dictionary<string, string> { ["main.py"] = "from machine import Pin\nPin(25, Pin.OUT).on()\n" }, Card("Placa_Pico_W")));
    }

    public const string BlinkLed = """
        void setup() { pinMode(LED_BUILTIN, OUTPUT); }
        void loop() {
          digitalWrite(LED_BUILTIN, HIGH);
          delay(500);
          digitalWrite(LED_BUILTIN, LOW);
          delay(500);
        }
        """;

    public const string WiFiSinRed = """
        #include <WiFi.h>
        void setup() {
          Serial.begin(115200);
          WiFi.setTimeout(1000);
          int r = WiFi.begin("red", "clave");
          Serial.printf("begin %d status %d mac %s\n", r, WiFi.status(), WiFi.macAddress().c_str());
          int n = WiFi.scanNetworks();
          Serial.printf("scan %d\n", n);
        }
        void loop() {
          Serial.printf("vivo %lu %d\n", millis(), WiFi.status());
          delay(200);
        }
        """;

    /// <summary>Una Pico W con su CYW43439 y el sketch compilado para rpipicow.</summary>
    private static (Rp2040Chip Chip, RpTraceHost Host, Cyw43439 Radio) PicoW(string name, string source)
    {
        var host = new RpTraceHost();
        var chip = new Rp2040Chip(host);
        chip.Load(File.ReadAllBytes(Rp2040Bench.Uf2(name, source, "rp2040:rp2040:rpipicow")));
        var radio = chip.AddCyw43();
        chip.Reset();
        return (chip, host, radio);
    }

    private void Run(Rp2040Chip chip, RpTraceHost host, double seconds)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        chip.RunUntil((ulong)(seconds * 1000) * Ms);
        output.WriteLine($"{seconds} s simulados en {clock.Elapsed.TotalSeconds:0.000} s de pared; {chip.Instructions / 1e6:0.0} M instrucciones; PIO {chip.Pios[0].Steps + chip.Pios[1].Steps} pasos");
        output.WriteLine($"avisos: {string.Join(" | ", host.Notices)}; fallos: {string.Join(" | ", chip.Core0.FaultLog)}");
    }

    [ArduinoPicoFact]
    public void El_LED_de_la_Pico_W_parpadea_por_el_WL_GPIO0_del_CYW43()
    {
        var (chip, host, radio) = PicoW("BlinkPicoWLed", BlinkLed);
        var edges = new List<(ulong Ns, bool Level)>();
        radio.GpioChanged += (n, level) => { if (n == 0) edges.Add((chip.NowNs, level)); };
        Run(chip, host, 3.5);
        output.WriteLine($"firmware: {radio.DownloadedBytes} bytes; WL_GPIO0: " + string.Join(" ", edges.Select(e => $"{e.Ns / 1e6:0.000}{(e.Level ? "↑" : "↓")}")));
        Assert.True(radio.DownloadedBytes > 200_000, $"el driver escribió {radio.DownloadedBytes} bytes de firmware");
        Assert.True(edges.Count >= 5, $"WL_GPIO0 cambió {edges.Count} veces");
        Assert.True(edges[0].Level);
        for (int i = 1; i < edges.Count; i++)
        {
            Assert.Equal(i % 2 == 0, edges[i].Level);
            // delay(500) más la ida y vuelta del iovar «gpioout» por el gSPI (unos cientos de µs).
            Assert.InRange(edges[i].Ns - edges[i - 1].Ns, 500 * 1_000_000ul, 505 * 1_000_000ul);
        }
        Assert.Equal(edges[^1].Level, radio.Gpio(0));
    }

    [ArduinoPicoFact]
    public void WiFi_begin_sin_redes_no_conecta_el_escaneo_no_encuentra_nada_y_el_sketch_sigue()
    {
        var (chip, host, _) = PicoW("WiFiSinRed", WiFiSinRed);
        Run(chip, host, 6);
        string serial = host.Serial(0);
        output.WriteLine(serial);
        var begin = System.Text.RegularExpressions.Regex.Match(serial, @"begin (-?\d+) status (\d+)");
        Assert.True(begin.Success, "no imprimió el resultado de WiFi.begin");
        // Sin la red, el evento SET_SSID con NO_NETWORKS deja CYW43_LINK_NONET, que lwIP_CYW43 da como WL_CONNECT_FAILED.
        Assert.Equal("4", begin.Groups[2].Value);
        Assert.Contains("mac 28:cd:c1:43:43:9a", serial, StringComparison.Ordinal);
        Assert.Contains("scan 0", serial, StringComparison.Ordinal);
        Assert.True(serial.Split("vivo ").Length > 5, "el loop no siguió imprimiendo");
    }

    /// <summary>El motor que abre la App para la placa Placa_Pico_W lleva la radio; GP29 lee bajo con WL_CS bajo y Arduino-Pico la reconoce.</summary>
    [ArduinoPicoFact]
    public void El_motor_de_la_Pico_W_lleva_el_CYW43_y_Arduino_Pico_lo_reconoce()
    {
        var host = new Rp2040Host().With("U1", Rp2040Bench.Uf2("BlinkPicoWLed", BlinkLed, "rp2040:rp2040:rpipicow"));
        using var w = (Rp2040Mcu)host.Open("U1", Rp2040CosimTests.Catalog.Value.Get("Placa_Pico_W"));
        using var pico = (Rp2040Mcu)host.Open("U1", Rp2040CosimTests.Catalog.Value.Get("Placa_Pico"));
        Assert.Null(pico.Chip.Cyw43);
        Assert.NotNull(w.Chip.Cyw43);
        w.Chip.RunUntil(600 * Ms);
        Assert.True(w.Chip.Cyw43!.Gpio(0), "el LED_BUILTIN no llegó al WL_GPIO0");
    }

    /// <summary>En el montaje, el LED de la placa de la Pico W (WL_GPIO0 de su radio) llega a la instantánea y el 3D lo enciende.</summary>
    [ArduinoPicoFact]
    public void El_LED_de_la_Pico_W_se_enciende_en_el_montaje()
    {
        var c = new Circuit.Circuit();
        c.Components.Add(new Circuit.ComponentInstance("U1", "Placa_Pico_W"));
        var host = new Rp2040Host().With("U1", Rp2040Bench.Uf2("BlinkPicoWLed", BlinkLed, "rp2040:rp2040:rpipicow"));
        using var live = new Editor.LiveSimulation(Rp2040CosimTests.Catalog.Value) { Micros = host };
        live.Set(c);
        var states = new List<bool>();
        for (int i = 0; i < 40; i++) states.Add(live.Advance(0.1).BoardLeds.Contains("U1"));
        output.WriteLine(string.Concat(states.Select(on => on ? '1' : '0')));
        Assert.Contains(true, states);
        Assert.True(states.SkipWhile(on => !on).Contains(false), "el LED no volvió a apagarse");
    }
}
