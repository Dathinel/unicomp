// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Avr;
using Xunit.Abstractions;

namespace Unicomp.Core.Tests.Avr;

/// <summary>
/// Los ejemplos de Arduino compilados con arduino-cli para el Uno y corridos en el ATmega328P propio. Sin simavr en el equipo, la traza
/// esperada sale de los registros y los tiempos calculados a mano (diseno-micros-fisica.md, «Resultado de F9»).
/// </summary>
public sealed class AvrSketchTests(ITestOutputHelper output)
{
    private const ulong Second = 16_000_000;

    public const string Blink = """
        void setup() { pinMode(LED_BUILTIN, OUTPUT); }
        void loop() {
          digitalWrite(LED_BUILTIN, HIGH);
          delay(1000);
          digitalWrite(LED_BUILTIN, LOW);
          delay(1000);
        }
        """;

    [AvrFact]
    public void Blink_cambia_D13_cada_segundo_con_el_retraso_de_delay()
    {
        var host = new TraceHost();
        var chip = host.Chip(AvrBench.Hex("Blink", Blink));
        var clock = System.Diagnostics.Stopwatch.StartNew();
        chip.Run(5 * Second + 1000);
        double wall = clock.Elapsed.TotalSeconds;
        output.WriteLine($"5 s simulados en {wall:0.000} s de pared: ×{5 / wall:0.0} del tiempo real, {chip.Core.Instructions / wall / 1e6:0.0} M instrucciones/s; eventos {chip.Core.EventRuns}, tramos {chip.Core.Slices}");
        // pinMode(OUTPUT) saca primero un nivel bajo; la traza que cuenta empieza en el primer HIGH.
        var edges = host.Edges(13).SkipWhile(e => !e.Level).ToList();
        Assert.Equal(0, chip.Core.IllegalCount);
        Assert.True(edges.Count >= 5, $"D13 cambió {edges.Count} veces");
        Assert.True(edges[0].Level);
        // init() del núcleo tarda unos µs; el primer flanco va antes de 1 ms.
        Assert.InRange(edges[0].Cycle, 1ul, Second / 1000);
        for (int i = 1; i < edges.Count; i++)
        {
            ulong gap = edges[i].Cycle - edges[i - 1].Cycle;
            Assert.Equal(i % 2 == 0, edges[i].Level);
            // delay(1000) vuelve cuando micros() (resolución 4 µs) ha contado 10⁶ µs: entre 1000,000 y 1000,020 ms.
            Assert.InRange(gap, Second, Second + Second / 50_000);
        }
    }

    public const string Sweep = """
        #include <Servo.h>
        Servo myservo;
        int pos = 0;
        void setup() { myservo.attach(9); }
        void loop() {
          for (pos = 0; pos <= 180; pos += 1) { myservo.write(pos); delay(15); }
          for (pos = 180; pos >= 0; pos -= 1) { myservo.write(pos); delay(15); }
        }
        """;

    [AvrFact]
    public void Sweep_da_un_pulso_cada_20_ms_de_544_a_2400_us_segun_el_angulo()
    {
        var host = new TraceHost();
        var chip = host.Chip(AvrBench.Hex("Sweep", Sweep));
        chip.Run(6 * Second);
        var edges = host.Edges(9).SkipWhile(e => !e.Level).ToList();
        var pulses = new List<(double StartMs, double WidthUs)>();
        for (int i = 0; i + 1 < edges.Count; i += 2) pulses.Add((edges[i].Cycle / 16_000.0, (edges[i + 1].Cycle - edges[i].Cycle) / 16.0));
        output.WriteLine(string.Join(" ", pulses.Take(8).Select(p => $"{p.StartMs:0.000}ms/{p.WidthUs:0.0}us")));
        Assert.True(pulses.Count > 250, $"{pulses.Count} pulsos");
        // Servo.h: un pulso cada REFRESH_INTERVAL (20 000 µs) con un solo servo, medido de subida a subida.
        for (int i = 1; i < pulses.Count; i++) Assert.InRange(pulses[i].StartMs - pulses[i - 1].StartMs, 19.99, 20.01);
        // El ancho: map(ángulo, 0, 180, 544, 2400) µs en enteros; Servo.h resta TRIM_DURATION (2 µs) por la entrada en la ISR, así que lo
        // que sale es ese valor con ±3 µs (tic de 0,5 µs del Timer1 y la latencia de la ISR). El ángulo sube un grado cada 15 ms y baja igual.
        static int Map(int angle) => 544 + angle * (2400 - 544) / 180;
        foreach (var (start, width) in pulses)
        {
            int angle = (int)Math.Round((width - 544) * 180 / (2400 - 544));
            Assert.InRange(width, Map(angle) - 3, Map(angle) + 8);
            double t = start % (2 * 181 * 15.05);
            int expected = t < 181 * 15.05 ? (int)(t / 15.05) : 180 - (int)((t - 181 * 15.05) / 15.05);
            Assert.InRange(angle, expected - 2, expected + 2);
        }
        Assert.Contains(pulses, p => Math.Abs(p.WidthUs - Map(180)) <= 8);
        Assert.Contains(pulses, p => p.StartMs > 4000 && Math.Abs(p.WidthUs - Map(0)) <= 8);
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

    /// <summary>Un AHT20 de mentira por las llamadas de I²C: el estado y 20 + 20 bits de HR = 40 % y T = 21,5 °C.</summary>
    private static Func<uint, uint, uint, uint> FakeAht20(List<string> log)
    {
        int raw = (int)Math.Round(0.40 * (1 << 20)), rawT = (int)Math.Round((21.5 + 50) / 200 * (1 << 20));
        byte[] frame = [0x1C, (byte)(raw >> 12), (byte)(raw >> 4), (byte)((raw & 0xF) << 4 | rawT >> 16), (byte)(rawT >> 8), (byte)rawT, 0];
        int index = 0;
        return (kind, a, b) =>
        {
            int address = (int)(a >> 8) & 0x7F, ev = (int)(a >> 16) & 0xFF;
            log.Add(ev switch { 0 => $"R{address:X2}", 1 => $"W{address:X2}", 5 => $"{b:X2}", 6 => "r", 3 => "P", _ => "?" });
            if (ev is 0 or 1) { index = 0; return address == 0x38 ? 0u : 1u; }
            if (ev == 6) return frame[Math.Min(index++, 6)];
            return 0;
        };
    }

    [AvrFact]
    public void Wire_habla_con_el_AHT20_y_la_serie_da_su_humedad_y_temperatura()
    {
        var log = new List<string>();
        var host = new TraceHost { CallHandler = FakeAht20(log) };
        var chip = host.Chip(AvrBench.Hex("WireAht20", WireAht20));
        chip.Run(Second + Second / 10);
        output.WriteLine(string.Join(" ", log.Take(40)));
        output.WriteLine(host.Serial);
        // La inicialización (0xBE 0x08 0x00), la orden de medida (0xAC 0x33 0x00) y la lectura de 7 bytes, cada una con su parada.
        Assert.Equal("W38 BE 08 00 P W38 AC 33 00 P R38 r r r r r r r P", string.Join(" ", log.Take(19)));
        Assert.StartsWith("40.00 21.50\r\n", host.Serial);
        // Entre la orden y la lectura van los 80 ms de delay(80).
        var calls = host.Calls.Where(c => ((c.A >> 16) & 0xFF) is 0 or 1).Select(c => c.Cycle).ToList();
        Assert.InRange((calls[2] - calls[1]) / 16_000.0, 80.0, 80.5);
        // 115 200 con U2X: UBRR = 16, 16 MHz / (8·17) = 117 647 baudios (un 2,1 % de error, como la placa real).
        Assert.Equal(117_647u, host.Uart[0].Baud);
    }
}
