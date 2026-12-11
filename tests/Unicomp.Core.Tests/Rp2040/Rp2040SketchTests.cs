// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text;
using Unicomp.Core.Cosim;
using Unicomp.Core.Rp2040;
using Xunit.Abstractions;

namespace Unicomp.Core.Tests.Rp2040;

/// <summary>
/// Los ejemplos de Arduino compilados con arduino-cli para la Pico (Arduino-Pico 6.4) y corridos en el RP2040 propio: el oráculo es lo
/// que el programa y la hoja dicen que tiene que salir (los tiempos de delay(), los valores del ADC, la secuencia del bus).
/// </summary>
public sealed class Rp2040SketchTests(ITestOutputHelper output)
{
    private const ulong Ms = 1_000_000_000;

    public const string Blink = """
        void setup() { pinMode(LED_BUILTIN, OUTPUT); }
        void loop() {
          digitalWrite(LED_BUILTIN, HIGH);
          delay(1000);
          digitalWrite(LED_BUILTIN, LOW);
          delay(1000);
        }
        """;

    private (Rp2040Chip Chip, RpTraceHost Host) Run(string name, string source, double seconds, Action<RpTraceHost>? setup = null)
    {
        var host = new RpTraceHost();
        setup?.Invoke(host);
        var chip = host.Chip(File.ReadAllBytes(Rp2040Bench.Uf2(name, source)));
        var clock = System.Diagnostics.Stopwatch.StartNew();
        chip.RunUntil((ulong)(seconds * 1000) * Ms);
        double wall = clock.Elapsed.TotalSeconds;
        output.WriteLine($"{seconds} s simulados en {wall:0.000} s de pared (×{seconds / wall:0.00}); {chip.Instructions / 1e6:0.0} M instrucciones; clk_sys {chip.Clocks.SysHz / 1e6:0.###} MHz; USB: {chip.Usb.HostLog}");
        output.WriteLine($"avisos: {string.Join(" | ", host.Notices)}; fallos: {string.Join(" | ", chip.Core0.FaultLog)}");
        return (chip, host);
    }

    [ArduinoPicoFact]
    public void Blink_cambia_GP25_cada_segundo()
    {
        var (_, host) = Run("Blink", Blink, 5);
        var edges = host.Edges(25).SkipWhile(e => !e.Level).ToList();
        output.WriteLine(string.Join(" ", edges.Select(e => $"{e.Ns / 1e6:0.000}{(e.Level ? "↑" : "↓")}")));
        Assert.True(edges.Count >= 4, $"GP25 cambió {edges.Count} veces");
        for (int i = 1; i < edges.Count; i++)
        {
            ulong gap = edges[i].Ns - edges[i - 1].Ns;
            Assert.Equal(i % 2 == 0, edges[i].Level);
            // delay(1000) del núcleo espera 1000 ms con el temporizador de 1 µs: lo que tarda digitalWrite es de unos µs.
            Assert.InRange(gap, 1000 * 1_000_000ul, 1000 * 1_000_000ul + 50_000);
        }
    }

    public const string AnalogReadSerial = """
        void setup() { Serial.begin(9600); }
        void loop() {
          int sensorValue = analogRead(A0);
          Serial.println(sensorValue);
          delay(100);
        }
        """;

    [ArduinoPicoFact]
    public void AnalogReadSerial_imprime_por_el_USB_lo_que_hay_en_A0()
    {
        // 1,65 V de 3,3 V en GP26 (A0): 2048 de 4096, que analogRead a 10 bits da como 512.
        var (_, host) = Run("AnalogReadSerial", AnalogReadSerial, 2, h => h.AnalogSource = (row, _) => row switch { 0 => 1.65, 4 => 3.3, _ => double.NaN });
        var lines = host.Serial(0).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        output.WriteLine(string.Join(" ", lines.Take(20)));
        Assert.True(lines.Length >= 10, $"{lines.Length} líneas por el USB");
        Assert.All(lines.Skip(1).SkipLast(1), l => Assert.Equal("512", l));
    }

    public const string WireAht20 = """
        #include <Wire.h>
        void setup() {
          Serial.begin(115200);
          Wire.begin();
          delay(40);
          Wire.beginTransmission(0x38); Wire.write(0xBE); Wire.write(0x08); Wire.write(0x00); Wire.endTransmission();
          delay(10);
        }
        void loop() {
          Wire.beginTransmission(0x38); Wire.write(0xAC); Wire.write(0x33); Wire.write(0x00); Wire.endTransmission();
          delay(80);
          Wire.requestFrom(0x38, 7);
          uint8_t d[7];
          for (int i = 0; i < 7; i++) d[i] = Wire.read();
          uint32_t h = ((uint32_t)d[1] << 12) | ((uint32_t)d[2] << 4) | (d[3] >> 4);
          uint32_t t = ((uint32_t)(d[3] & 0x0F) << 16) | ((uint32_t)d[4] << 8) | d[5];
          Serial.print(h * 100.0 / 1048576.0, 2);
          Serial.print(" ");
          Serial.println(t * 200.0 / 1048576.0 - 50, 2);
          delay(400);
        }
        """;

    /// <summary>Un AHT20 de mentira por las llamadas de I²C: el estado y 20 + 20 bits de HR = 62,5 % y T = 31,25 °C.</summary>
    internal static Func<uint, uint, uint, uint> FakeAht20(List<string> log)
    {
        int raw = (int)Math.Round(0.625 * (1 << 20)), rawT = (int)Math.Round((31.25 + 50) / 200 * (1 << 20));
        byte[] frame = [0x1C, (byte)(raw >> 12), (byte)(raw >> 4), (byte)((raw & 0xF) << 4 | rawT >> 16), (byte)(rawT >> 8), (byte)rawT, 0];
        int index = 0;
        return (kind, a, b) =>
        {
            if (kind != CosimRecords.CallI2c) return 0xFF;
            int address = (int)(a >> 8) & 0x7F, ev = (int)(a >> 16) & 0xFF;
            log.Add(ev switch { 0 => $"R{address:X2}", 1 => $"W{address:X2}", 5 => $"{b:X2}", 6 => "r", 3 => "P", _ => "?" });
            if (ev is 0 or 1) { index = 0; return address == 0x38 ? 0u : 1u; }
            if (ev == 6) return frame[Math.Min(index++, 6)];
            return 0;
        };
    }

    [ArduinoPicoFact]
    public void Wire_habla_con_el_AHT20_por_GP4_y_GP5_y_el_USB_da_su_humedad_y_temperatura()
    {
        var log = new List<string>();
        var (_, host) = Run("WireAht20", WireAht20, 1.2, h => h.CallHandler = FakeAht20(log));
        output.WriteLine(string.Join(" ", log.Take(40)));
        output.WriteLine(host.Serial(0));
        Assert.Equal("W38 BE 08 00 P W38 AC 33 00 P R38 r r r r r r r P", string.Join(" ", log.Take(19)));
        Assert.StartsWith("62.50 31.25\r\n", host.Serial(0));
        var starts = host.Calls.Where(c => ((c.A >> 16) & 0xFF) is 0 or 1).Select(c => c.Ns).ToList();
        Assert.InRange((starts[2] - starts[1]) / 1e6, 80.0, 81.0);
        // Wire de la Pico: SDA en GP4 y SCL en GP5 (I2C0), con las señales de I2CEXT0 en la frontera.
        Assert.Contains(host.Pins, p => p.State.Gpio == 4 && p.State.Signal == I2cBus.Signals[0].Sda);
        Assert.Contains(host.Pins, p => p.State.Gpio == 5 && p.State.Signal == I2cBus.Signals[0].Scl);
    }

    public const string Sweep = """
        #include <Servo.h>
        Servo myservo;
        int pos = 0;
        void setup() { myservo.attach(15); }
        void loop() {
          for (pos = 0; pos <= 180; pos += 1) { myservo.write(pos); delay(15); }
          for (pos = 180; pos >= 0; pos -= 1) { myservo.write(pos); delay(15); }
        }
        """;

    [ArduinoPicoFact]
    public void Servo_saca_un_pulso_cada_20_ms_con_el_ancho_del_angulo()
    {
        var (_, host) = Run("Sweep", Sweep, 3);
        var edges = host.Edges(15);
        var pulses = new List<(double StartMs, double WidthUs)>();
        for (int i = 0; i + 1 < edges.Count; i++)
            if (edges[i].Level && !edges[i + 1].Level) pulses.Add((edges[i].Ns / 1e6, (edges[i + 1].Ns - edges[i].Ns) / 1e3));
        output.WriteLine(string.Join(" ", pulses.Take(30).Select(p => $"{p.StartMs:0.00}:{p.WidthUs:0}")));
        Assert.True(pulses.Count > 100, $"{pulses.Count} pulsos en 3 s");
        for (int i = 2; i < pulses.Count; i++) Assert.InRange(pulses[i].StartMs - pulses[i - 1].StartMs, 19.9, 20.1);
        // Servo de Arduino-Pico (sin calibrar): 1000 µs a 0° y 2000 µs a 180°, por PIO; el barrido sube un grado cada 15 ms.
        Assert.InRange(pulses.Min(p => p.WidthUs), 995, 1010);
        Assert.InRange(pulses.Max(p => p.WidthUs), 1985, 2010);
    }

    public const string PioBlink = """
        #include <hardware/pio.h>
        #include <hardware/clocks.h>
        // blink.pio (pioasm): pull block; out y, 32; mov x, y; set pins, 1; jmp x-- 4; mov x, y; set pins, 0; jmp x-- 7
        static const uint16_t blink_program_instructions[] = { 0x80a0, 0x6040, 0xa022, 0xe001, 0x0044, 0xa022, 0xe000, 0x0047 };
        static const struct pio_program blink_program = { .instructions = blink_program_instructions, .length = 8, .origin = -1 };
        void setup() {
          PIO pio = pio0;
          uint offset = pio_add_program(pio, &blink_program);
          uint sm = pio_claim_unused_sm(pio, true);
          pio_gpio_init(pio, LED_BUILTIN);
          pio_sm_set_consecutive_pindirs(pio, sm, LED_BUILTIN, 1, true);
          pio_sm_config c = pio_get_default_sm_config();
          sm_config_set_wrap(&c, offset + 2, offset + 7);
          sm_config_set_set_pins(&c, LED_BUILTIN, 1);
          pio_sm_init(pio, sm, offset, &c);
          pio_sm_set_enabled(pio, sm, true);
          // 2 Hz: cada mitad son y + 3 ciclos (y vueltas de «jmp x--» más la última, «mov» y «set»).
          pio->txf[sm] = (clock_get_hz(clk_sys) / (2 * 2)) - 3;
        }
        // El trabajo lo hace la máquina PIO: el núcleo duerme en delay() (un loop() vacío lo tendría girando a 200 MHz).
        void loop() { delay(1000); }
        """;

    [ArduinoPicoFact]
    public void El_parpadeo_por_PIO_hace_parpadear_GP25_a_2_Hz()
    {
        var (chip, host) = Run("PioBlink", PioBlink, 3);
        var edges = host.Edges(25).SkipWhile(e => !e.Level).ToList();
        output.WriteLine(string.Join(" ", edges.Select(e => $"{e.Ns / 1e6:0.000}{(e.Level ? "↑" : "↓")}")));
        Assert.True(edges.Count >= 10, $"GP25 cambió {edges.Count} veces");
        // Cada mitad, clk_sys/4 ciclos exactos: 250 ms a 200 MHz.
        for (int i = 1; i < edges.Count; i++) Assert.Equal(250_000_000ul, edges[i].Ns - edges[i - 1].Ns);
        Assert.True(chip.Pios[0].Steps < 1000, $"el PIO ejecutó {chip.Pios[0].Steps} instrucciones una a una");
    }

    public const string Multicore = """
        void setup() { pinMode(16, OUTPUT); }
        void loop() { digitalWrite(16, HIGH); delay(100); digitalWrite(16, LOW); delay(100); }
        void setup1() { pinMode(17, OUTPUT); }
        void loop1() { digitalWrite(17, HIGH); delay(30); digitalWrite(17, LOW); delay(30); }
        """;

    [ArduinoPicoFact]
    public void Los_dos_nucleos_corren_su_loop()
    {
        var (chip, host) = Run("Multicore", Multicore, 1);
        int a = host.Edges(16).Count, b = host.Edges(17).Count;
        output.WriteLine($"GP16 {a} flancos, GP17 {b}; núcleo 1: {chip.Core1.Instructions} instrucciones");
        Assert.InRange(a, 9, 11);
        Assert.InRange(b, 31, 35);
    }

    public const string Busy = """
        volatile uint32_t vueltas = 0;
        void setup() { pinMode(15, OUTPUT); }
        void loop() { vueltas++; if ((vueltas & 0xFFFF) == 0) digitalWrite(15, !digitalRead(15)); }
        """;

    /// <summary>La velocidad del núcleo sin dormir (un loop() que no espera): millones de instrucciones por segundo de pared.</summary>
    [ArduinoPicoFact]
    public void Un_bucle_sin_esperas_mide_la_velocidad_del_nucleo()
    {
        var (chip, host) = Run("Busy", Busy, 0.3);
        Assert.True(host.Edges(15).Count > 2, "el bucle no avanzó");
        Assert.True(chip.Instructions > 1_000_000);
    }

    /// <summary>La Pico W corre lo que no es de su radio: un Blink en GP15 compilado para rpipicow.</summary>
    [ArduinoPicoFact]
    public void La_Pico_W_corre_un_Blink_en_GP15()
    {
        var host = new RpTraceHost();
        var chip = host.Chip(File.ReadAllBytes(Rp2040Bench.Uf2("BlinkPicoW", Rp2040CosimTests.BlinkGp15, "rp2040:rp2040:rpipicow")));
        chip.RunUntil(3000 * Ms);
        output.WriteLine($"avisos: {string.Join(" | ", host.Notices)}; fallos: {string.Join(" | ", chip.Core0.FaultLog)}");
        Assert.True(host.Edges(15).SkipWhile(e => !e.Level).Count() >= 3, $"GP15 cambió {host.Edges(15).Count} veces");
    }
}
