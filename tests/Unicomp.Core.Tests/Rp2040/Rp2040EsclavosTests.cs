// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Circuit;
using Unicomp.Core.Cosim;
using Unicomp.Core.Editor;
using Unicomp.Core.Guides;
using Unicomp.Core.Rp2040;
using Xunit.Abstractions;

namespace Unicomp.Core.Tests.Rp2040;

/// <summary>
/// SPI e I²C del RP2040 en modo esclavo (§4.4.3.3 y §4.3.6) y los formatos TI y Microwire del SPI (§4.4.3.9–10). Primero contra el bloque
/// solo; después, con Arduino-Pico, una Pico que es maestra con un bloque y esclava con el otro, cableados en el montaje.
/// </summary>
public sealed class Rp2040EsclavosTests(ITestOutputHelper output)
{
    private const ulong Us = 1_000_000, Ms = 1_000_000_000;

    private static (Rp2040Chip Chip, RpTraceHost Host) Idle() => Rp2040CpuTests.Program([0xE7FE]);

    private static void W(RpPeripheral p, uint offset, uint value) => p.Write(offset, value, 0xFFFFFFFF);

    [Fact]
    public void El_I2C_esclavo_recibe_contesta_y_estira_SCL()
    {
        var (chip, _) = Idle();
        var i2c = chip.I2cs[1];
        W(i2c, 0x00, 0x04);                            // IC_CON: esclavo (MASTER_MODE 0, SLAVE_DISABLE 0), rápido
        W(i2c, 0x08, 0x30);                            // IC_SAR
        W(i2c, 0x6C, 1);
        chip.Gpio.Write(26 * 8 + 4, RpGpio.FuncI2c, 0xFFFFFFFF);
        chip.Gpio.Write(27 * 8 + 4, RpGpio.FuncI2c, 0xFFFFFFFF);
        var t = i2c;
        Assert.Equal((26, 27), (t.SdaGpio, t.SclGpio));
        Assert.False(t.Answers(0x31, false));
        Assert.True(t.Address(0x30, false));
        Assert.Equal(0, t.Write(0x42));
        Assert.Equal(0, t.Write(0x43));
        Assert.Equal(1u << 10, i2c.Read(0x34) & 1u << 10);                 // START_DET
        Assert.Equal(0x42u | 1u << 11, i2c.Read(0x10));                    // FIRST_DATA_BYTE en el primero
        Assert.Equal(0x43u, i2c.Read(0x10));
        t.StopCondition();
        Assert.Equal(1u << 9, i2c.Read(0x34) & 1u << 9);                   // STOP_DET
        // Lectura: sin nada en la FIFO de envío pide (RD_REQ) y estira SCL hasta que el programa escribe.
        Assert.True(t.Address(0x30, true));
        Assert.Equal(-1, t.Read(masterAck: true));
        Assert.True(t.Busy);
        Assert.Equal(1u << 5, i2c.Read(0x34) & 1u << 5);
        W(i2c, 0x10, 0x55);
        Assert.False(t.Busy);
        Assert.Equal(0x55, t.Read(masterAck: false));
        Assert.Equal(1u << 7, i2c.Read(0x34) & 1u << 7);                   // RX_DONE: el maestro no quiere más
    }

    [Fact]
    public void El_SPI_esclavo_cambia_un_byte_por_otro()
    {
        var (chip, _) = Idle();
        var spi = chip.Spis[1];
        foreach (int pin in new[] { 8, 9, 10, 11 }) chip.Gpio.Write((uint)pin * 8 + 4, RpGpio.FuncSpi, 0xFFFFFFFF);
        W(spi, 0x00, 7);                               // 8 bits, Motorola
        W(spi, 0x04, 2 | 4);                           // SSE y MS (esclavo)
        W(spi, 0x08, 0x5A);
        var t = spi;
        Assert.Equal((9, 10, 8, 11), (t.CsGpio, t.SckGpio, t.RxGpio, t.TxGpio));
        Assert.Equal(0x5A, t.Exchange(0x12));
        Assert.Equal(0x12u, spi.Read(0x08));
        // Sin nada que mandar sale 0; la FIFO de recepción llena da RORRIS.
        Assert.Equal(0, t.Exchange(1));
        for (int i = 0; i < 9; i++) t.Exchange((byte)i);
        Assert.Equal(1u, spi.Read(0x18) & 1);
    }

    private static List<byte> LogSpi(RpTraceHost host, Func<byte, uint> reply)
    {
        var sent = new List<byte>();
        host.CallHandler = (kind, a, b) =>
        {
            if (kind != CosimRecords.CallSpi || (a >> 8 & 0xFF) == 1) return 0;
            sent.Add((byte)b);
            return reply((byte)b);
        };
        return sent;
    }

    /// <summary>Microwire: el maestro manda la orden de 8 bits y después lee DSS bits del esclavo (semidúplex).</summary>
    [Fact]
    public void El_SPI_en_Microwire_manda_la_orden_y_lee_la_respuesta()
    {
        var (chip, host) = Idle();
        var sent = LogSpi(host, b => b == 0xA5 ? 0x11u : 0x77u);
        var spi = chip.Spis[0];
        W(chip.Clocks, 0x48, 1u << 11);               // CLK_PERI encendido, de clk_sys
        W(spi, 0x00, 7 | 2u << 4);                    // 8 bits, FRF = Microwire
        W(spi, 0x10, 2);
        W(spi, 0x04, 2);
        W(spi, 0x08, 0xA5);
        chip.RunUntil(chip.NowPs + 50 * Us);
        Assert.Equal(new byte[] { 0xA5, 0x00 }, sent);
        Assert.Equal(0x77u, spi.Read(0x08));
        Assert.Empty(host.Notices);
    }

    /// <summary>TI: el FSS (en el pin CSn) está bajo en reposo y da un pulso alto antes de cada trama; el dato va igual que en Motorola.</summary>
    [Fact]
    public void El_SPI_en_formato_TI_deja_el_FSS_bajo_en_reposo()
    {
        var (chip, host) = Idle();
        var sent = LogSpi(host, _ => 0x3C);
        var spi = chip.Spis[0];
        W(chip.Clocks, 0x48, 1u << 11);               // CLK_PERI encendido, de clk_sys
        W(spi, 0x00, 7 | 1u << 4);                    // 8 bits, FRF = TI
        W(spi, 0x10, 2);
        W(spi, 0x04, 2);
        Assert.False(spi.PinDrive(1).Out);
        W(spi, 0x08, 0xC3);
        chip.RunUntil(chip.NowPs + 50 * Us);
        Assert.Equal(new byte[] { 0xC3 }, sent);
        Assert.Equal(0x3Cu, spi.Read(0x08));
        Assert.False(spi.PinDrive(1).Out);
        Assert.Empty(host.Notices);
    }

    private static PinRef Pin(string text) => GuideStep.ParsePin(text);

    private string RunPico(string name, string sketch, double seconds, params (string A, string B)[] wires)
    {
        var c = new Circuit.Circuit();
        c.Components.Add(new ComponentInstance("U1", "Placa_Pico"));
        foreach (var (a, b) in wires) c.Connect(Pin(a), Pin(b));
        int r = 0;
        foreach (var (a, _) in wires.Where(w => w.A.EndsWith("GP4", StringComparison.Ordinal) || w.A.EndsWith("GP5", StringComparison.Ordinal)))
        {
            c.Components.Add(new ComponentInstance($"R{++r}", "Resistencia_10k", 4_700));
            c.Connect(Pin("U1.3V3"), Pin($"R{r}.1"));
            c.Connect(Pin($"R{r}.2"), Pin(a));
        }
        var host = new Rp2040Host().With("U1", Rp2040Bench.Uf2(name, sketch));
        using var live = new LiveSimulation(Rp2040CosimTests.Catalog.Value) { Micros = host };
        live.Set(c);
        var snap = live.Advance(seconds);
        output.WriteLine(string.Join(" | ", snap.Warnings.Select(w => w.Message)));
        // Ni pull-ups que faltan ni pines de bus sin encontrar: antes, la primera transacción buscaba GPIO21/22 (los del ESP32).
        Assert.DoesNotContain(snap.Warnings, w => w.Message.Contains("I²C", StringComparison.Ordinal) || w.Message.Contains("pull-up", StringComparison.Ordinal));
        string serial = live.Serial("U1");
        output.WriteLine(serial);
        return serial;
    }

    /// <summary>Wire (I2C0, GP4/GP5) como maestro y Wire1 (I2C1, GP26/GP27) como esclavo en la misma Pico, con pull-ups a 3V3.</summary>
    [ArduinoPicoFact]
    public void Una_Pico_es_maestra_y_esclava_I2C_de_si_misma()
    {
        const string sketch = """
            #include <Wire.h>
            volatile int got = -1, count = 0;
            void rx(int n) { while (Wire1.available()) { got = Wire1.read(); count++; } }
            void req() { Wire1.write("hola"); }
            void setup() { Serial.begin(115200); Wire1.begin(0x30); Wire1.onReceive(rx); Wire1.onRequest(req); Wire.begin(); }
            void loop() {
              Wire.beginTransmission(0x30); Wire.write(42); int e = Wire.endTransmission(); delay(5);
              Serial.printf("rx %d %d e%d ", got, count, e);
              Wire.requestFrom(0x30, 4); while (Wire.available()) Serial.print((char)Wire.read()); Serial.println(); delay(20);
            }
            """;
        string serial = RunPico("I2cEsclavoPico", sketch, 0.4, ("U1.GP4", "U1.GP26"), ("U1.GP5", "U1.GP27"));
        Assert.Contains("rx 42 ", serial, StringComparison.Ordinal);
        Assert.Contains("e0 hola", serial, StringComparison.Ordinal);
    }

    /// <summary>
    /// Dos Picos: U1 maestra («master_reader» de Wire) y U2 esclava («slave_sender» con Wire.begin(0x30)), unidas por GP4/GP5 con pull-ups a
    /// 3V3. La esclava estira SCL hasta que su onRequest llena la FIFO y la maestra lee «pico» entero.
    /// </summary>
    [ArduinoPicoFact]
    public void Una_Pico_lee_de_otra_Pico_esclava_I2C()
    {
        const string master = """
            #include <Wire.h>
            void setup() { Wire.begin(); Serial.begin(115200); }
            void loop() { Wire.requestFrom(0x30, 4); while (Wire.available()) Serial.print((char)Wire.read()); Serial.println(); delay(20); }
            """;
        const string slave = """
            #include <Wire.h>
            void req() { Wire.write("pico"); }
            void setup() { Wire.begin(0x30); Wire.onRequest(req); }
            void loop() { delay(100); }
            """;
        var c = new Circuit.Circuit();
        c.Components.Add(new ComponentInstance("U1", "Placa_Pico"));
        c.Components.Add(new ComponentInstance("U2", "Placa_Pico"));
        c.Connect(Pin("U1.GND"), Pin("U2.GND"));
        c.Connect(Pin("U1.GP4"), Pin("U2.GP4"));
        c.Connect(Pin("U1.GP5"), Pin("U2.GP5"));
        foreach (var (r, line) in new[] { ("R1", "U1.GP4"), ("R2", "U1.GP5") })
        {
            c.Components.Add(new ComponentInstance(r, "Resistencia_10k", 4_700));
            c.Connect(Pin("U1.3V3"), Pin($"{r}.1"));
            c.Connect(Pin($"{r}.2"), Pin(line));
        }
        var host = new Rp2040Host().With("U1", Rp2040Bench.Uf2("WireLectorPico", master)).With("U2", Rp2040Bench.Uf2("WireEsclavaPico", slave));
        using var live = new LiveSimulation(Rp2040CosimTests.Catalog.Value) { Micros = host };
        live.Set(c);
        var snap = live.Advance(0.6);
        output.WriteLine(string.Join(" | ", snap.Warnings.Select(w => w.Message)));
        // Ni pull-ups que faltan ni pines de bus sin encontrar: antes, la primera transacción buscaba GPIO21/22 (los del ESP32).
        Assert.DoesNotContain(snap.Warnings, w => w.Message.Contains("I²C", StringComparison.Ordinal) || w.Message.Contains("pull-up", StringComparison.Ordinal));
        string serial = live.Serial("U1");
        output.WriteLine(serial);
        Assert.Contains("pico\r\npico", serial, StringComparison.Ordinal);
    }

    /// <summary>SPI (SPI0 con su CSn) como maestro y SPISlave1 (SPI1) como esclavo en la misma Pico, como el ejemplo SPItoMyself.</summary>
    [ArduinoPicoFact]
    public void Una_Pico_es_maestra_y_esclava_SPI_de_si_misma()
    {
        const string sketch = """
            #include <SPI.h>
            #include <SPISlave.h>
            SPISettings st(1000000, MSBFIRST, SPI_MODE0);
            volatile uint8_t got[4]; volatile int n = 0;
            void recv(uint8_t *d, size_t len) { for (size_t i = 0; i < len && n < 4; i++) got[n++] = d[i]; }
            uint8_t out[4] = {'p', 'i', 'c', 'o'};
            void sent() { SPISlave1.setData(out, 4); }
            void setup() {
              Serial.begin(115200);
              SPISlave1.setRX(8); SPISlave1.setCS(9); SPISlave1.setSCK(10); SPISlave1.setTX(11);
              sent(); SPISlave1.onDataRecv(recv); SPISlave1.onDataSent(sent); SPISlave1.begin(st);
              SPI.setRX(0); SPI.setCS(1); SPI.setSCK(2); SPI.setTX(3); SPI.begin(true);
            }
            void loop() {
              uint8_t b[4] = {'h', 'o', 'l', 'a'};
              SPI.beginTransaction(st); SPI.transfer(b, 4); SPI.endTransaction(); delay(5);
              Serial.printf("M %c%c%c%c S %c%c%c%c\n", b[0], b[1], b[2], b[3], got[0], got[1], got[2], got[3]); n = 0; delay(20);
            }
            """;
        string serial = RunPico("SpiEsclavoPico", sketch, 0.4, ("U1.GP3", "U1.GP8"), ("U1.GP11", "U1.GP0"), ("U1.GP2", "U1.GP10"), ("U1.GP1", "U1.GP9"));
        Assert.Contains("M pico S hola", serial, StringComparison.Ordinal);
    }
}
