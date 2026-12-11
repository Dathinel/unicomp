// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Diagnostics;
using System.Globalization;
using Unicomp.Core.Circuit;
using Unicomp.Core.Cosim;
using Unicomp.Core.Editor;
using Unicomp.Core.Guides;
using Unicomp.Core.Stm32;
using Xunit.Abstractions;

namespace Unicomp.Core.Tests.Stm32;

/// <summary>
/// Los STM32 en Renode contra el MNA (F11): el criterio de terminado (Blink y el AHT20 por Wire en una Blue Pill compilada con el núcleo
/// STM32 de Arduino, AnalogReadSerial en la Nucleo) y los otros ejemplos de guias\firmware\f11_* (Servo, interrupción externa).
/// </summary>
public sealed class Stm32CosimTests(ITestOutputHelper output)
{
    private static PinRef Pin(string text) => GuideStep.ParsePin(text);

    private static Circuit.Circuit Board(string id, params (string Reference, string Id, double? Value)[] parts)
    {
        var c = new Circuit.Circuit();
        c.Components.Add(new ComponentInstance("U1", id));
        foreach (var (r, d, v) in parts) c.Components.Add(new ComponentInstance(r, d, v));
        return c;
    }

    [Fact]
    public void Las_placas_STM32_del_catalogo_son_de_su_familia_con_sus_pines()
    {
        var bp = Stm32Bench.Catalog.Value.Get("Placa_Blue_Pill");
        var nucleo = Stm32Bench.Catalog.Value.Get("Placa_Nucleo_F401RE");
        Assert.Same(McuFamily.Stm32F1, McuFamily.Of(bp));
        Assert.Same(McuFamily.Stm32F4, McuFamily.Of(nucleo));
        // La Blue Pill saca PA0–PA15, PB0–PB15 menos PB2 y PC13–PC15 (PA13 y PA14 por la cabecera SWD).
        var boundary = McuFamily.Stm32F1.Boundary(bp);
        Assert.Equal(34, boundary.Count);
        Assert.Contains(boundary, b => b.Pin.Name == "PC13" && b.Gpio == 45);
        Assert.DoesNotContain(boundary, b => b.Pin.Name == "PB2");
        Assert.Equal(48, McuFamily.Stm32F4.Boundary(nucleo).Count);
        Assert.Equal("PC13", bp.Electrical.Mcu!.BuiltinLed);
        Assert.True(bp.Electrical.Mcu.BuiltinLedActiveLow);
        Assert.Equal("PA5", nucleo.Electrical.Mcu!.BuiltinLed);
        Assert.False(nucleo.Electrical.Mcu.BuiltinLedActiveLow);
        Assert.Equal(45, bp.Electrical.Mcu.Number("PC13"));
        Assert.Equal("PC13", bp.Electrical.Mcu.Label(45));
        Assert.NotNull(nucleo.Electrical.Mcu.AdcUnit(McuFamily.Stm32Gpio("PC0")!.Value));
        Assert.Null(bp.Electrical.Mcu.AdcUnit(McuFamily.Stm32Gpio("PB5")!.Value));
        Assert.Equal(45, bp.Electrical.Mcu.ArduinoNames()["LED_BUILTIN"]);
        Assert.Equal(McuFamily.Stm32Gpio("PB9"), nucleo.Electrical.Mcu.ArduinoNames()["SDA"]);
    }

    [Fact]
    public void Los_avisos_del_codigo_conocen_los_pines_del_STM32()
    {
        var card = Stm32Bench.Catalog.Value.Get("Placa_Blue_Pill").Electrical.Mcu!;
        var files = new Dictionary<string, string> { ["s.ino"] = "void setup(){ analogRead(PA0); analogRead(PB5); analogRead(A9); }" };
        var found = Unicomp.Core.Code.BoardLint.Check(files, card);
        var only = Assert.Single(found);
        Assert.StartsWith("PB5 no tiene ADC: analogRead solo lee PA0", only.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void El_panel_Perifericos_tiene_los_mapas_de_los_STM32()
    {
        var f1 = Unicomp.Core.Debug.PeripheralMap.For(McuFamily.Stm32F1);
        Assert.Equal("stm32f103", f1.Chip);
        Assert.Contains(f1.Peripherals.Single(p => p.Name == "GPIOC").Registers, r => r.Name == "ODR" && r.Readable && r.Addr == 0x4001100C);
        Assert.Contains(f1.Peripherals.Single(p => p.Name == "I2C1").Registers, r => r.Name == "SR1" && !r.Readable);
        Assert.Contains(f1.Peripherals.Single(p => p.Name == "USART1").Registers, r => r.Name == "DR" && !r.Readable);
        var f4 = Unicomp.Core.Debug.PeripheralMap.For(McuFamily.Stm32F4);
        Assert.Equal("stm32f401", f4.Chip);
        Assert.Contains(f4.Peripherals.Single(p => p.Name == "GPIOA").Registers, r => r.Name == "MODER" && r.Addr == 0x40020000);
        Assert.Contains(f4.Peripherals, p => p.Name == "USART6");
    }

    [Stm32Fact]
    public void Blink_en_la_Blue_Pill_enciende_PC13_al_reves_y_el_LED_de_PB12_cada_segundo()
    {
        var c = Board("Placa_Blue_Pill", ("R1", "Resistencia_10k", 220), ("D1", "LED_5mm_Rojo", null));
        c.Connect(Pin("U1.PB12"), Pin("R1.1"));
        c.Connect(Pin("R1.2"), Pin("D1.A"));
        c.Connect(Pin("D1.K"), Pin("U1.GND"));
        using var host = new Stm32Host().With("U1", Stm32Bench.Example("f11_blink"));
        using var live = new LiveSimulation(Stm32Bench.Catalog.Value) { Micros = host };
        live.Set(c);
        var edges = new List<(double T, bool On, bool Board)>();
        bool? last = null;
        var clock = Stopwatch.StartNew();
        double current = 0;
        while ((live.Snapshot?.Time ?? 0) < 4.3)
        {
            var snap = live.Advance(0.002);
            double i = snap.Current("D1");
            bool on = i > 0.002;
            if (on) current = i;
            if (on != last) edges.Add((snap.Time, on, snap.BoardLeds.Contains("U1")));
            last = on;
        }
        var engine = host.Opened[0];
        output.WriteLine($"4,3 s simulados en {clock.Elapsed.TotalSeconds:0.00} s de pared (arranque de Renode {engine.StartupTime.TotalSeconds:0.0} s); " +
            $"flancos: {string.Join(", ", edges.Select(e => $"{e.T.ToString("0.000", CultureInfo.InvariantCulture)}{(e.On ? "↑" : "↓")}{(e.Board ? "*" : "")}"))}; {current * 1000:0.0} mA");
        Assert.Null(engine.Fault);
        var ons = edges.Where(e => e.On).Select(e => e.T).ToList();
        Assert.True(ons.Count >= 2, $"{ons.Count} encendidos");
        Assert.InRange(ons[1] - ons[0], 1.995, 2.005);
        // El LED de la placa (PC13 a 0) va a la vez que el de PB12 (a 1).
        Assert.All(edges.Skip(1), e => Assert.Equal(e.On, e.Board));
        // 3,3 V − ~1,9 V del LED rojo sobre 220 Ω: unos 6 mA.
        Assert.InRange(current, 0.004, 0.008);
    }

    [Stm32Fact]
    public void Wire_lee_el_AHT20_por_PB7_y_PB6_de_la_Blue_Pill_sin_avisos()
    {
        var c = Board("Placa_Blue_Pill", ("U2", "AHT20_BMP280", null));
        c.Connect(Pin("U1.3V3"), Pin("U2.VDD"));
        c.Connect(Pin("U1.GND"), Pin("U2.GND"));
        c.Connect(Pin("U2.SDA"), Pin("U1.PB7"));
        c.Connect(Pin("U2.SCL"), Pin("U1.PB6"));
        using var host = new Stm32Host().With("U1", Stm32Bench.Example("f11_wire_aht20"));
        using var live = new LiveSimulation(Stm32Bench.Catalog.Value) { Micros = host };
        live.Set(c);
        live.Advance(0.02);
        Assert.True(live.SetQuantity("U2", "T", 31.25));
        Assert.True(live.SetQuantity("U2", "HR", 62.5));
        var snap = live.Advance(1.2);
        string serial = live.Serial("U1");
        output.WriteLine(serial);
        Assert.Null(host.Opened[0].Fault);
        Assert.Empty(snap.Warnings.Select(w => w.Message));
        Assert.Contains("62.50 31.25", serial, StringComparison.Ordinal);
    }

    [Stm32Fact]
    public void AnalogReadSerial_en_la_Nucleo_lee_el_divisor_de_A0_por_el_ST_LINK()
    {
        var c = Board("Placa_Nucleo_F401RE", ("R1", "Resistencia_10k", 10_000), ("R2", "Resistencia_10k", 4_700));
        c.Connect(Pin("U1.3V3"), Pin("R1.1"));
        c.Connect(Pin("R1.2"), Pin("U1.PA0"));
        c.Connect(Pin("U1.PA0"), Pin("R2.1"));
        c.Connect(Pin("R2.2"), Pin("U1.GND"));
        using var host = new Stm32Host().With("U1", Stm32Bench.Example("f11_analogreadserial", Stm32Bench.Nucleo));
        using var live = new LiveSimulation(Stm32Bench.Catalog.Value) { Micros = host };
        live.Set(c);
        var snap = live.Advance(1.0);
        string serial = live.Serial("U1");
        var lines = serial.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        output.WriteLine(string.Join(" ", lines));
        double v = snap.Voltage(Pin("U1.PA0"))!.Value - snap.Voltage(Pin("U1.GND"))!.Value;
        int expected = (int)Math.Round(v / 3.3 * 4095) >> 2;
        Assert.Null(host.Opened[0].Fault);
        Assert.True(lines.Length >= 8, $"{lines.Length} líneas: «{serial}»");
        Assert.All(lines, l => Assert.InRange(int.Parse(l, CultureInfo.InvariantCulture), expected - 1, expected + 1));
    }

    [Stm32Fact]
    public void La_interrupcion_externa_de_PA0_cuenta_las_pulsaciones_del_boton()
    {
        var c = Board("Placa_Blue_Pill", ("SW1", "Pulsador_6x6", null));
        c.Connect(Pin("U1.PA0"), Pin("SW1.1"));
        c.Connect(Pin("SW1.2"), Pin("U1.GND"));
        using var host = new Stm32Host().With("U1", Stm32Bench.Example("f11_interrupcion"));
        using var live = new LiveSimulation(Stm32Bench.Catalog.Value) { Micros = host };
        live.Set(c);
        live.Advance(0.1);
        bool led0 = live.Snapshot!.BoardLeds.Contains("U1");
        for (int k = 0; k < 3; k++)
        {
            live.SetClosed("SW1", true);
            var a = live.Advance(0.05);
            live.SetClosed("SW1", false);
            var b = live.Advance(0.05);
            Assert.InRange(a.Voltage(Pin("U1.PA0"))!.Value, -0.1, 0.3);
            // Suelto, el pull-up interno lo sube.
            Assert.InRange(b.Voltage(Pin("U1.PA0"))!.Value, 2.5, 3.4);
        }
        string serial = live.Serial("U1");
        output.WriteLine(serial);
        Assert.Null(host.Opened[0].Fault);
        Assert.Contains("pulsaciones: 3", serial, StringComparison.Ordinal);
        Assert.NotEqual(led0, live.Snapshot!.BoardLeds.Contains("U1"));
    }

    private sealed class Sink : IMcuOutputSink, IMcuCallHandler
    {
        public List<(ulong T, PinState S)> Pins { get; } = [];

        public void OnPinState(ulong t, PinState state) => Pins.Add((t, state));

        public void OnPwm(ulong t, in PwmDescriptor pwm) { }

        public System.Text.StringBuilder Serial { get; } = new();

        public List<(uint Kind, uint A, uint B)> Calls { get; } = [];

        public void OnUartTx(ulong t, int uart, uint baud, uint frameNs, ReadOnlySpan<byte> bytes)
        {
            if (uart == 0) Serial.Append(System.Text.Encoding.ASCII.GetString(bytes));
        }

        public void OnAdcConversion(ulong t, int row, int atten, int count, int microvolts) { }

        public void OnReset(ulong t, int reason) { }

        public void OnNotice(ulong t, int code, string text) { }

        public void OnUnknown(ulong t, ushort kind) { }

        public (uint Status, uint Value) OnCall(ulong t, uint kind, uint a, uint b)
        {
            Calls.Add((kind, a, b));
            // Un dispositivo SPI que contesta 0x5A a cada byte; en I²C nadie contesta.
            return (0, kind == CosimRecords.CallI2c ? 1u : kind == CosimRecords.CallSpi ? 0x5Au : 0u);
        }

        public void Run(RenodeMcu engine, double seconds, ulong stepNs = 1_000_000)
        {
            for (ulong t = engine.ReachedNs + stepNs; t <= (ulong)(seconds * 1e9); t += stepNs)
            {
                engine.Release(t, CosimLayout.WorldBits.None);
                Assert.NotNull(engine.Await(this));
                engine.ReadOutputs(this);
            }
        }
    }

    [Stm32Fact]
    public void SPI_transfer_manda_el_byte_con_sus_pines_y_lee_la_respuesta_del_dispositivo()
    {
        const string sketch = """
            #include <SPI.h>
            void setup() { Serial.begin(115200); pinMode(PA4, OUTPUT); digitalWrite(PA4, HIGH); SPI.begin(); }
            void loop() {
              digitalWrite(PA4, LOW);
              uint8_t r = SPI.transfer(0xA5);
              digitalWrite(PA4, HIGH);
              Serial.println(r);
              delay(50);
            }
            """;
        using var engine = new RenodeMcu("U1", new RenodeMcuOptions(Stm32Bench.Elf("Spi", sketch), McuFamily.Stm32F1));
        Assert.True(engine.WaitReady(), engine.Fault?.Detail);
        Assert.True(engine.PostBusPins(0, CosimRecords.BusSpiCs, 1ul << 4));
        var sink = new Sink();
        sink.Run(engine, 0.3);
        output.WriteLine(sink.Serial.ToString());
        Assert.Null(engine.Fault);
        Assert.Contains("90\r\n", sink.Serial.ToString(), StringComparison.Ordinal);
        // El byte con SCK, MOSI y MISO (PA5, PA7, PA6, más uno) y el CS de PA4 bajando antes.
        var bytes = sink.Calls.Where(c => c.Kind == CosimRecords.CallSpi && ((c.A >> 8) & 0xFF) == 0).ToList();
        Assert.Contains((CosimRecords.CallSpi, 0u, 0xA5u | 6u << 8 | 8u << 16 | 7u << 24), bytes);
        Assert.Contains(sink.Calls, c => c.Kind == CosimRecords.CallSpi && c.A == (1u << 8 | 4u << 16 | 1u << 24));
    }

    [Stm32Fact]
    public void Servo_saca_un_pulso_cada_20_ms_de_544_a_2400_us_en_PA8()
    {
        using var engine = new RenodeMcu("U1", new RenodeMcuOptions(Stm32Bench.Example("f11_servo"), McuFamily.Stm32F1));
        Assert.True(engine.WaitReady(), engine.Fault?.Detail);
        var sink = new Sink();
        var clock = Stopwatch.StartNew();
        for (ulong t = 1_000_000; t <= 3_000_000_000; t += 1_000_000)
        {
            engine.Release(t, CosimLayout.WorldBits.None);
            Assert.NotNull(engine.Await(sink));
            engine.ReadOutputs(sink);
        }
        double wall = clock.Elapsed.TotalSeconds;
        var pa8 = sink.Pins.Where(p => p.S.Gpio == 8 && p.S.Mode == PinMode.GpioOutput).ToList();
        var rises = new List<ulong>();
        var widths = new List<double>();
        for (int i = 1; i < pa8.Count; i++)
        {
            if (pa8[i].S.Level && !pa8[i - 1].S.Level) rises.Add(pa8[i].T);
            if (!pa8[i].S.Level && pa8[i - 1].S.Level && rises.Count > 0) widths.Add((pa8[i].T - rises[^1]) / 1000.0);
        }
        output.WriteLine($"3 s en {wall:0.00} s de pared (×{3 / wall:0.00}), {engine.Counters.Instructions} instrucciones; {rises.Count} pulsos, de {widths.Min():0} a {widths.Max():0} µs; " +
            $"periodo {(rises[^1] - rises[1]) / (double)(rises.Count - 2) / 1e6:0.000} ms");
        Assert.True(rises.Count > 140);
        Assert.InRange((rises[^1] - rises[1]) / (double)(rises.Count - 2) / 1e6, 19.95, 20.05);
        // Cada ángulo dura 15 ms y los pulsos van cada 20: el de 0° (544 µs) puede no salir; el más corto queda en los primeros grados (≈10,3 µs por grado).
        Assert.InRange(widths.Min(), 540, 600);
        Assert.InRange(widths.Max(), 2380, 2420);
    }
}
