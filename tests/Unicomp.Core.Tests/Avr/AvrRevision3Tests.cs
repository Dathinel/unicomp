// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using System.Net.Sockets;
using System.Text;
using Unicomp.Core.Avr;
using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Cosim;
using Unicomp.Core.Debug;
using Unicomp.Core.Editor;
using Unicomp.Core.Guides;
using Xunit.Abstractions;

namespace Unicomp.Core.Tests.Avr;

/// <summary>Tercera revisión de lectura de F9 (Devin, 22-nov) y los pendientes de la segunda tanda: cada prueba se vio fallar antes del arreglo.</summary>
public sealed class AvrRevision3Tests(ITestOutputHelper output)
{
    private const ulong Ms = 16_000;

    private static PinRef Pin(string text) => GuideStep.ParsePin(text);

    /// <summary>Un HEX de un programa escrito a mano (palabras), para abrir un AvrMcu sin compilar.</summary>
    internal static string HexOf(params ushort[] words)
    {
        var sb = new StringBuilder();
        var bytes = words.SelectMany(w => new[] { (byte)w, (byte)(w >> 8) }).ToArray();
        for (int at = 0; at < bytes.Length; at += 16)
        {
            int n = Math.Min(16, bytes.Length - at);
            var rec = new List<byte> { (byte)n, (byte)(at >> 8), (byte)at, 0 };
            rec.AddRange(bytes.Skip(at).Take(n));
            rec.Add((byte)(-rec.Sum(b => b) & 0xFF));
            sb.Append(':').Append(Convert.ToHexString([.. rec])).Append('\n');
        }
        sb.Append(":00000001FF\n");
        string file = Path.Combine(Path.GetTempPath(), "unicomp-pruebas", "avr", $"rev3-{Guid.NewGuid():N}.hex");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, sb.ToString());
        return file;
    }

    internal sealed class NoCalls : IMcuCallHandler
    {
        public (uint Status, uint Value) OnCall(ulong t, uint kind, uint a, uint b) => (1, 0);
    }

    private sealed class UartSink : IMcuOutputSink
    {
        public List<(int Uart, byte Value)> Bytes { get; } = [];
        public void OnPinState(ulong t, PinState state) { }
        public void OnPwm(ulong t, in PwmDescriptor pwm) { }
        public void OnUartTx(ulong t, int uart, uint baud, uint frameNs, ReadOnlySpan<byte> bytes) { foreach (byte b in bytes) Bytes.Add((uart, b)); }
        public void OnAdcConversion(ulong t, int row, int atten, int count, int microvolts) { }
        public void OnReset(ulong t, int reason) { }
        public void OnNotice(ulong t, int code, string text) { }
        public void OnUnknown(ulong t, ushort kind) { }
    }

    internal static string Ask(NetworkStream s, string body)
    {
        int sum = 0;
        foreach (char ch in body) sum += ch;
        s.Write(Encoding.ASCII.GetBytes($"${body}#{sum & 0xFF:x2}"));
        Assert.Equal('+', (char)s.ReadByte());
        int b;
        while ((b = s.ReadByte()) != '$') Assert.True(b >= 0);
        var text = new StringBuilder();
        while ((b = s.ReadByte()) != '#') text.Append((char)b);
        s.ReadByte();
        s.ReadByte();
        s.WriteByte((byte)'+');
        return text.ToString();
    }

    /// <summary>1 (media): leer UDR1 por gdb vaciaba la FIFO de Serial1 y escribir UDR3 mandaba un byte por TX3.</summary>
    [Fact]
    public void Gdb_no_lee_ni_escribe_las_UDR1_a_UDR3_de_la_Mega()
    {
        using var mcu = new AvrMcu("U1", new AvrMcuOptions(HexOf(0xCFFF)) { Chip = "atmega2560", Debug = true });
        var c = mcu.Chip.Core;
        c.WriteIo(0xC9, 0x10);                       // UCSR1B: RXEN1
        c.WriteIo(0x131, 0x08);                      // UCSR3B: TXEN3
        mcu.Chip.Usarts[1].Receive(0, "A"u8);
        mcu.Release(2_000_000, CosimLayout.WorldBits.None);
        Assert.NotNull(mcu.Await(new NoCalls()));
        Assert.Equal(0x80, c.ReadIo(0xC8) & 0x80);
        mcu.ReadOutputs(new UartSink());
        using var client = new TcpClient("127.0.0.1", mcu.GdbPort) { ReceiveTimeout = 10_000 };
        var s = client.GetStream();
        Assert.Equal("S05", Ask(s, "?"));
        Ask(s, "m8000ce,1");
        Assert.Equal("OK", Ask(s, "M800136,1:41"));
        // RXC1 sigue a 1 (el byte sigue en la FIFO) y por TX3 no salió nada.
        Assert.Equal(0x80, c.ReadIo(0xC8) & 0x80);
        var sink = new UartSink();
        mcu.ReadOutputs(sink);
        Assert.Empty(sink.Bytes);
    }

    /// <summary>2 (media): PCINT1 de la Mega (PE0 y PJ0–PJ6, PCMSK1 en 0x6C) no hacía nada.</summary>
    [Fact]
    public void PCINT1_de_la_Mega_salta_con_PJ0_y_PE0()
    {
        var chip = AvrChip.Atmega2560(new TraceHost());
        var c = chip.Core;
        c.WriteIo(0x68, 0x02);                       // PCICR: PCIE1
        c.WriteIo(0x6C, 0x02);                       // PCMSK1: PCINT9 = PJ0 = D15
        chip.Ports.Input(0, 15, true);
        Assert.Equal(0x02, c.ReadIo(0x3B) & 0x02);
        c.WriteIo(0x3B, 0x02);
        c.WriteIo(0x6C, 0x01);                       // PCINT8 = PE0 = D0
        chip.Ports.Input(0, 15, false);
        Assert.Equal(0, c.ReadIo(0x3B) & 0x02);
        chip.Ports.Input(0, 0, true);
        Assert.Equal(0x02, c.ReadIo(0x3B) & 0x02);
        Assert.True(c.IrqPending(10));
    }

    /// <summary>
    /// 3 (media-baja): el I²C cruzaba el conversor de nivel aunque su LV estuviera sin alimentar. Con LV suelto el MNA lo deja a la tensión
    /// que le llega por los pull-ups de 10 kΩ desde el lado del módulo (y así conduce, como en la placa); sin alimentar de verdad es LV a masa.
    /// </summary>
    [AvrFact]
    public void Sin_LV_el_conversor_no_deja_cruzar_el_I2C_y_avisa()
    {
        var c = new Circuit.Circuit();
        c.Components.Add(new ComponentInstance("U1", "Placa_Uno_R3"));
        c.Components.Add(new ComponentInstance("U2", "AHT20_BMP280"));
        c.Components.Add(new ComponentInstance("U3", "Conversor_Nivel_BSS138_4ch"));
        c.Connect(Pin("U1.3V3"), Pin("U2.VDD"));
        c.Connect(Pin("U1.GND"), Pin("U2.GND"));
        c.Connect(Pin("U1.5V"), Pin("U3.HV"));
        c.Connect(Pin("U1.GND_2"), Pin("U3.GND"));
        c.Connect(Pin("U3.LV"), Pin("U3.GND_2"));
        c.Connect(Pin("U2.SDA"), Pin("U3.LV1"));
        c.Connect(Pin("U2.SCL"), Pin("U3.LV2"));
        c.Connect(Pin("U1.A4"), Pin("U3.HV1"));
        c.Connect(Pin("U1.A5"), Pin("U3.HV2"));
        var host = new AvrHost().With("U1", AvrBench.Hex("WireAht20", AvrSketchTests.WireAht20));
        using var live = new LiveSimulation(AvrCosimTests.Catalog.Value) { Micros = host };
        live.Set(c);
        var snap = live.Advance(1.2);
        output.WriteLine(string.Join(" | ", snap.Warnings.Select(w => w.Message)));
        Assert.DoesNotContain("50.00 25.00", live.Serial("U1"), StringComparison.Ordinal);
        Assert.Contains(snap.Warnings, w => w.Message.Contains("conversor", StringComparison.OrdinalIgnoreCase) && w.Message.Contains("LV", StringComparison.Ordinal));
    }

    /// <summary>4 (baja): un DS18B20 en A10 de la Mega (pin 64) iba por el bit de D0; ahora el 1-Wire por llamadas lo lee en su pin (y en D7, por debajo de 64).</summary>
    [AvrTheory]
    [InlineData("D7", "7")]
    [InlineData("A10", "A10")]
    public void Un_DS18B20_en_la_Mega_se_lee_por_su_pin(string pin, string arduino)
    {
        string sketch = """
            #include <OneWire.h>
            #include <DallasTemperature.h>
            OneWire ow(PINX);
            DallasTemperature ds(&ow);
            void setup() { Serial.begin(115200); ds.begin(); }
            void loop() { ds.requestTemperatures(); Serial.println(ds.getTempCByIndex(0), 4); delay(100); }
            """.Replace("PINX", arduino, StringComparison.Ordinal);
        var basic = AvrCosimTests.Catalog.Value;
        var f4 = CatalogJson.ReadFile(Path.Combine(AppContext.BaseDirectory, "Datos", "catalogo-f4.json"));
        var ids = f4.Components.Select(x => x.Id).ToHashSet();
        var catalog = basic with { Components = [.. basic.Components.Where(x => !ids.Contains(x.Id)), .. f4.Components] };
        var c = new Circuit.Circuit();
        c.Components.Add(new ComponentInstance("U1", "Placa_Mega_2560"));
        c.Components.Add(new ComponentInstance("U2", "DS18B20"));
        c.Components.Add(new ComponentInstance("R1", "Resistencia_10k", 4_700));
        c.Connect(Pin("U1.5V"), Pin("U2.VDD"));
        c.Connect(Pin("U1.GND"), Pin("U2.GND"));
        c.Connect(Pin("U1." + pin), Pin("U2.DQ"));
        c.Connect(Pin("U1.5V"), Pin("R1.1"));
        c.Connect(Pin("R1.2"), Pin("U1." + pin));
        var host = new AvrHost().With("U1", AvrBench.Hex("Ds18b20" + pin, sketch, "arduino:avr:mega:cpu=atmega2560"), "atmega2560");
        using var live = new LiveSimulation(catalog) { Micros = host };
        live.Set(c);
        live.Advance(2.0);
        string serial = live.Serial("U1");
        output.WriteLine(serial);
        var lines = serial.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.Contains(lines, l => double.TryParse(l, NumberStyles.Float, CultureInfo.InvariantCulture, out double t) && Math.Abs(t - 25) < 0.1);
    }

    /// <summary>6 (baja): una lectura de gdb fuera de toda memoria daba ceros; ahora E01 (y la que empieza dentro se recorta).</summary>
    [AvrFact]
    public void Gdb_fuera_de_la_memoria_da_error_y_recorta_lo_que_se_sale()
    {
        using var mcu = new AvrMcu("U1", new AvrMcuOptions(HexOf(0xCFFF)) { Debug = true });
        using var client = new TcpClient("127.0.0.1", mcu.GdbPort) { ReceiveTimeout = 10_000 };
        var s = client.GetStream();
        Assert.Equal("S05", Ask(s, "?"));
        Assert.Equal("E01", Ask(s, "m803000,4"));
        // La SRAM del 328P acaba en 0x8FF: de 0x8FE se leen 2 bytes.
        Assert.Equal(4, Ask(s, "m8008fe,10").Length);
    }

    /// <summary>9 (baja): un Ctrl+C dentro de un paquete rompía su suma; ahora es la pausa y el paquete sigue valiendo.</summary>
    [AvrFact]
    public void Un_Ctrl_C_dentro_de_un_paquete_no_rompe_el_paquete()
    {
        using var mcu = new AvrMcu("U1", new AvrMcuOptions(HexOf(0xCFFF)) { Debug = true });
        using var client = new TcpClient("127.0.0.1", mcu.GdbPort) { ReceiveTimeout = 10_000 };
        var s = client.GetStream();
        s.Write(Encoding.ASCII.GetBytes("$?\u0003#3f"));
        Assert.Equal('+', (char)s.ReadByte());
    }

    /// <summary>Pendiente: en Power-down los relojes de E/S se paran y los temporizadores 0 y 1 no cuentan.</summary>
    [Fact]
    public void Dormido_en_Power_down_el_Timer0_no_cuenta()
    {
        // 0: SLEEP; 1: RJMP −1.
        var chip = AvrChip.Atmega328P(new TraceHost());
        chip.Core.LoadProgram([0x88, 0x95, 0xFF, 0xCF]);
        var c = chip.Core;
        c.WriteIo(0x45, 1);                          // Timer0 sin preescalar
        c.WriteIo(0x53, 0x05);                       // Power-down con SE
        c.Step();
        int before = chip.Timer0.Count;
        chip.Run(5 * Ms);
        Assert.True(c.Sleeping);
        Assert.Equal(before, chip.Timer0.Count);
        // En Idle (el reloj de E/S sigue) sí cuenta.
        var idle = AvrChip.Atmega328P(new TraceHost());
        idle.Core.LoadProgram([0x88, 0x95, 0xFF, 0xCF]);
        idle.Core.WriteIo(0x45, 1);
        idle.Core.WriteIo(0x53, 0x01);
        idle.Core.Step();
        int start = idle.Timer0.Count;
        idle.Run(idle.Core.Cycle + 100);
        Assert.True(idle.Core.Sleeping);
        Assert.Equal((start + 100) % 256, idle.Timer0.Count);
    }

    /// <summary>Pendiente: Serial3 de la Mega llega al monitor serie (la cuarta UART de la frontera).</summary>
    [AvrFact]
    public void Serial3_de_la_Mega_llega_al_monitor()
    {
        const string sketch = "void setup(){ Serial3.begin(9600); }\nvoid loop(){ Serial3.println(\"tres\"); delay(50); }\n";
        var c = new Circuit.Circuit();
        c.Components.Add(new ComponentInstance("U1", "Placa_Mega_2560"));
        var host = new AvrHost().With("U1", AvrBench.Hex("Serial3Mega", sketch, "arduino:avr:mega:cpu=atmega2560"), "atmega2560");
        using var live = new LiveSimulation(AvrCosimTests.Catalog.Value) { Micros = host };
        live.Set(c);
        live.Advance(0.2);
        Assert.Contains("tres", live.Serial("U1", 3), StringComparison.Ordinal);
        Assert.Equal(9615u, live.SerialBaud("U1", 3));
    }

    /// <summary>
    /// Pendiente: el panel Periféricos con un AVR enseñaba los registros del ESP32. Cada familia tiene su mapa, de un byte por registro
    /// en el espacio de datos de avr-gdb, y los que no se leen son justo los que el gdbstub no lee con efectos.
    /// </summary>
    [Theory]
    [InlineData("atmega328p", "PORTB", 0x800023u)]
    [InlineData("atmega2560", "USART3", 0x800130u)]
    public void El_panel_de_perifericos_tiene_el_mapa_del_AVR(string chip, string peripheral, uint first)
    {
        using var mcu = new AvrMcu("U1", new AvrMcuOptions(HexOf(0xCFFF)) { Chip = chip });
        var map = PeripheralMap.For(McuFamily.OfAvrChip(mcu.Chip.Name));
        Assert.Equal(chip, map.Chip);
        var regs = map.Peripherals.SelectMany(p => p.Registers).ToList();
        Assert.All(regs, r => Assert.Equal(1, r.Bytes));
        Assert.Equal(mcu.Chip.SideEffectRegisters.Order(), regs.Where(r => !r.Readable).Select(r => (int)(r.Addr - 0x800000)).Order());
        var p = map.Peripherals.Single(x => x.Name == peripheral);
        Assert.Equal(first, p.Registers[0].Addr);
        // Tres registros seguidos (PINx/DDRx/PORTx, o UCSRnA/B/C…): un tramo, y cada valor de un byte.
        var (address, bytes) = PeripheralMap.ReadRanges(p)[0];
        Assert.Equal(first, address);
        var values = PeripheralMap.Values(p, [(address, [0x12, 0x34, 0x56, 0x78, 0x9A, 0xBC])]);
        Assert.Equal(0x12u, values[first]);
        Assert.Equal(0x34u, values[first + 1]);
        Assert.True(bytes >= 3);
        // El del ESP32 (sin «bytes» en su JSON) sigue de 4.
        Assert.All(PeripheralMap.For(McuFamily.Esp32).Peripherals.SelectMany(x => x.Registers), r => Assert.Equal(4, r.Bytes));
    }
}
