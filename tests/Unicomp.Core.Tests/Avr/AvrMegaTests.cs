// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Avr;
using Unicomp.Core.Circuit;
using Unicomp.Core.Cosim;
using Unicomp.Core.Editor;
using Unicomp.Core.Guides;
using Xunit.Abstractions;

namespace Unicomp.Core.Tests.Avr;

/// <summary>El ATmega2560 y la placa Mega 2560: más de 40 pines en la frontera, PC de 17 bits, puertos H–L en la E/S extendida y Serial1.</summary>
public sealed class AvrMegaTests(ITestOutputHelper output)
{
    private const ulong Second = 16_000_000;
    private const string Fqbn = "arduino:avr:mega:cpu=atmega2560";

    private static PinRef Pin(string text) => GuideStep.ParsePin(text);

    private static AvrChip Chip(TraceHost host, string hex)
    {
        var chip = AvrChip.Atmega2560(host);
        chip.LoadHex(hex);
        return chip;
    }

    [Fact]
    public void La_placa_Mega_saca_70_pines_por_encima_de_los_40_del_ESP32()
    {
        var board = AvrCosimTests.Catalog.Value.Get("Placa_Mega_2560");
        Assert.Same(McuFamily.Mega, McuFamily.Of(board));
        var boundary = McuFamily.Mega.Boundary(board);
        Assert.Equal(70, boundary.Count);
        Assert.Contains(boundary, b => b.Pin.Name == "D53" && b.Gpio == 53);
        Assert.Contains(boundary, b => b.Pin.Name == "A15" && b.Gpio == 69);
        Assert.Equal(70, McuFamily.Mega.PinCount);
        Assert.Equal(69, PinState.Create(69, PinMode.GpioOutput, true).Gpio);
    }

    [AvrFact]
    public void Blink_en_la_Mega_cambia_D13_que_es_PB7_cada_segundo()
    {
        var host = new TraceHost();
        var chip = Chip(host, AvrBench.Hex("BlinkMega", AvrSketchTests.Blink, Fqbn));
        chip.Run(3 * Second + 1000);
        var edges = host.Edges(13).SkipWhile(e => !e.Level).ToList();
        Assert.Equal(0, chip.Core.IllegalCount);
        Assert.True(edges.Count >= 3, $"D13 cambió {edges.Count} veces");
        for (int i = 1; i < edges.Count; i++) Assert.InRange(edges[i].Cycle - edges[i - 1].Cycle, Second, Second + Second / 50_000);
    }

    public const string Serial1Sketch = """
        void setup() { Serial.begin(115200); Serial1.begin(9600); pinMode(A15, OUTPUT); digitalWrite(A15, HIGH); }
        void loop() {
          Serial1.print("mega ");
          Serial1.println(millis());
          Serial.println("hola");
          delay(100);
        }
        """;

    [AvrFact]
    public void Serial1_sale_por_D18_a_9600_y_A15_por_su_pin_69()
    {
        var host = new TraceHost();
        var chip = Chip(host, AvrBench.Hex("Serial1Mega", Serial1Sketch, Fqbn));
        chip.Run(Second / 2);
        // TraceHost apunta cada byte; la UART se distingue por el baudio (Serial1 a 9615, Serial a 117 647).
        string s1 = new([.. host.Uart.Where(u => u.Baud == 9615).Select(u => (char)u.Value)]);
        string s0 = new([.. host.Uart.Where(u => u.Baud == 117_647).Select(u => (char)u.Value)]);
        output.WriteLine(s1);
        // Una línea por vuelta: delay(100) más lo que tarda el resto; millis() va a saltos de 1,024 ms y queda hasta 1 ms por detrás de micros().
        var lines = s1.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(5, lines.Length);
        for (int k = 0; k < lines.Length; k++)
            Assert.InRange(int.Parse(lines[k]["mega ".Length..], System.Globalization.CultureInfo.InvariantCulture), 100 * k - 2, 100 * k + 2);
        Assert.StartsWith("hola\r\n", s0, StringComparison.Ordinal);
        // TXEN1 toma D18 (PD3) como salida con la señal de la UART1 de la frontera.
        var tx1 = host.Pins.Last(p => p.State.Gpio == 18).State;
        Assert.Equal((PinMode.PeripheralOutput, 17), (tx1.Mode, tx1.Signal));
        Assert.True(host.Pins.Last(p => p.State.Gpio == 69).State.Level);
    }

    [AvrFact]
    public void La_Mega_en_el_montaje_enciende_un_LED_en_A15_y_su_Serial1_llega_al_monitor()
    {
        var c = new Circuit.Circuit();
        c.Components.Add(new ComponentInstance("U1", "Placa_Mega_2560"));
        c.Components.Add(new ComponentInstance("R1", "Resistencia_10k", 220));
        c.Components.Add(new ComponentInstance("D1", "LED_5mm_Rojo"));
        c.Connect(Pin("U1.A15"), Pin("R1.1"));
        c.Connect(Pin("R1.2"), Pin("D1.A"));
        c.Connect(Pin("D1.K"), Pin("U1.GND"));
        var host = new AvrHost().With("U1", AvrBench.Hex("Serial1Mega", Serial1Sketch, Fqbn), "atmega2560");
        using var live = new LiveSimulation(AvrCosimTests.Catalog.Value) { Micros = host };
        live.Set(c);
        var snap = live.Advance(0.35);
        Assert.Null(host.Opened[0].Fault);
        Assert.True(snap.Current("D1") > 0.005);
        Assert.Equal(4, live.Serial("U1", 1).Split('\n', StringSplitOptions.RemoveEmptyEntries).Count(l => l.StartsWith("mega ", StringComparison.Ordinal)));
        Assert.Contains("hola", live.Serial("U1", 0), StringComparison.Ordinal);
        Assert.Equal(9615u, live.SerialBaud("U1", 1));
    }
}
