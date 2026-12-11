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
using Unicomp.Core.Sync;
using Xunit.Abstractions;
using static Unicomp.Core.Tests.Avr.AvrRevision3Tests;

namespace Unicomp.Core.Tests.Avr;

/// <summary>Cuarta revisión de lectura de F9 (Devin, `devin-ucrevf9d`, 22-nov): cada prueba se vio fallar antes del arreglo.</summary>
public sealed class AvrRevision4Tests(ITestOutputHelper output)
{
    private const ulong Ms = 16_000;

    private static PinRef Pin(string text) => GuideStep.ParsePin(text);

    // NOP ×4, SEI, SLEEP, RJMP −1.
    private static readonly byte[] SeiSleep = [0, 0, 0, 0, 0, 0, 0, 0, 0x78, 0x94, 0x88, 0x95, 0xFF, 0xCF];

    /// <summary>
    /// 1 (media): con «cli; …; sei; sleep» y un flag de una fuente que no despierta en Power-down ya levantado (TOV0), el micro entraba en
    /// su vector en vez de dormir (tabla 9-1 del 328P: en Power-down solo despiertan INT, PCINT, TWI y WDT).
    /// </summary>
    [Fact]
    public void Un_flag_que_no_despierta_no_saca_del_Power_down_tras_sei_sleep()
    {
        var chip = AvrChip.Atmega328P(new TraceHost());
        var c = chip.Core;
        c.LoadProgram(SeiSleep);
        c.WriteIo(0x6E, 0x01);                       // TIMSK0: TOIE0
        c.WriteIo(0x46, 0xFE);                       // TCNT0 a punto de desbordar
        c.WriteIo(0x45, 0x01);                       // Timer0 sin preescalar
        c.WriteIo(0x53, 0x05);                       // Power-down con SE
        chip.Run(2 * Ms);
        Assert.True(c.Sleeping);
        Assert.Equal(6, c.Pc);                      // tras SLEEP (palabra 5), no en el vector
        // En Idle el desborde sí despierta y entra en su vector (el 16, en la palabra 32).
        var idle = AvrChip.Atmega328P(new TraceHost());
        idle.Core.LoadProgram(SeiSleep);
        idle.Core.WriteIo(0x6E, 0x01);
        idle.Core.WriteIo(0x46, 0xFE);
        idle.Core.WriteIo(0x45, 0x01);
        idle.Core.WriteIo(0x53, 0x01);
        idle.Run(40);
        Assert.False(idle.Core.Sleeping);
    }

    /// <summary>2 (baja): el aviso del conversor sin alimentar solo miraba SDA; con SCL por otro conversor muerto el NACK salía callado.</summary>
    [AvrFact]
    public void Con_SCL_por_un_conversor_sin_alimentar_avisa()
    {
        var c = new Circuit.Circuit();
        c.Components.Add(new ComponentInstance("U1", "Placa_Uno_R3"));
        c.Components.Add(new ComponentInstance("U2", "AHT20_BMP280"));
        c.Components.Add(new ComponentInstance("U3", "Conversor_Nivel_BSS138_4ch"));
        c.Components.Add(new ComponentInstance("U4", "Conversor_Nivel_BSS138_4ch"));
        c.Connect(Pin("U1.3V3"), Pin("U2.VDD"));
        c.Connect(Pin("U1.GND"), Pin("U2.GND"));
        c.Connect(Pin("U1.3V3"), Pin("U3.LV"));
        c.Connect(Pin("U1.5V"), Pin("U3.HV"));
        c.Connect(Pin("U1.GND_2"), Pin("U3.GND"));
        c.Connect(Pin("U1.5V"), Pin("U4.HV"));
        c.Connect(Pin("U1.GND_2"), Pin("U4.GND"));
        c.Connect(Pin("U4.LV"), Pin("U4.GND_2"));
        c.Connect(Pin("U2.SDA"), Pin("U3.LV1"));
        c.Connect(Pin("U1.A4"), Pin("U3.HV1"));
        c.Connect(Pin("U2.SCL"), Pin("U4.LV1"));
        c.Connect(Pin("U1.A5"), Pin("U4.HV1"));
        var host = new AvrHost().With("U1", AvrBench.Hex("WireAht20", AvrSketchTests.WireAht20));
        using var live = new LiveSimulation(AvrCosimTests.Catalog.Value) { Micros = host };
        live.Set(c);
        var snap = live.Advance(1.2);
        output.WriteLine(string.Join(" | ", snap.Warnings.Select(w => w.Message)));
        Assert.Contains(snap.Warnings, w => w.Message.Contains("conversor de nivel U4", StringComparison.Ordinal));
    }

    /// <summary>3 (baja): escribir SPSR por gdb (SPI2X) ya no llegaba al registro: solo leerlo tiene efectos.</summary>
    [AvrFact]
    public void Gdb_escribe_SPI2X_en_SPSR()
    {
        using var mcu = new AvrMcu("U1", new AvrMcuOptions(HexOf(0xCFFF)) { Debug = true });
        using var client = new TcpClient("127.0.0.1", mcu.GdbPort) { ReceiveTimeout = 10_000 };
        var s = client.GetStream();
        Assert.Equal("S05", Ask(s, "?"));
        Assert.Equal("OK", Ask(s, "M80004d,1:01"));
        Assert.Equal(1, mcu.Chip.Core.ReadIo(0x4D) & 1);
    }

    /// <summary>4 (baja): un pin de 1-Wire leía 0 en reposo hasta la primera transacción (la línea suelta, con su pull-up, lee 1).</summary>
    [Fact]
    public void Un_pin_de_1_Wire_lee_1_en_reposo()
    {
        using var mcu = new AvrMcu("U1", new AvrMcuOptions(HexOf(0xCFFF)));
        mcu.PostBusPinsWide(0, CosimRecords.BusOneWire, UInt128.One << 7);
        Assert.Equal(0x80, mcu.Chip.Core.ReadIo(0x29) & 0x80);   // PIND7
    }

    /// <summary>4 (baja): dos DS18B20 en la misma línea de D7 del Uno se leen los dos (la línea compartida por varios dispositivos).</summary>
    [AvrFact]
    public void Dos_DS18B20_en_la_misma_linea_se_leen()
    {
        const string sketch = """
            #include <OneWire.h>
            #include <DallasTemperature.h>
            OneWire ow(7);
            DallasTemperature ds(&ow);
            void setup() { Serial.begin(115200); ds.begin(); }
            void loop() { ds.requestTemperatures(); Serial.print(ds.getDeviceCount()); Serial.print(' '); Serial.print(ds.getTempCByIndex(0), 2); Serial.print(' '); Serial.println(ds.getTempCByIndex(1), 2); delay(100); }
            """;
        var basic = AvrCosimTests.Catalog.Value;
        var f4 = CatalogJson.ReadFile(Path.Combine(AppContext.BaseDirectory, "Datos", "catalogo-f4.json"));
        var ids = f4.Components.Select(x => x.Id).ToHashSet();
        var catalog = basic with { Components = [.. basic.Components.Where(x => !ids.Contains(x.Id)), .. f4.Components] };
        var c = new Circuit.Circuit();
        c.Components.Add(new ComponentInstance("U1", "Placa_Uno_R3"));
        c.Components.Add(new ComponentInstance("U2", "DS18B20"));
        c.Components.Add(new ComponentInstance("U3", "DS18B20"));
        c.Components.Add(new ComponentInstance("R1", "Resistencia_10k", 4_700));
        foreach (string u in new[] { "U2", "U3" })
        {
            c.Connect(Pin("U1.5V"), Pin($"{u}.VDD"));
            c.Connect(Pin("U1.GND"), Pin($"{u}.GND"));
            c.Connect(Pin("U1.D7"), Pin($"{u}.DQ"));
        }
        c.Connect(Pin("U1.5V"), Pin("R1.1"));
        c.Connect(Pin("R1.2"), Pin("U1.D7"));
        var host = new AvrHost().With("U1", AvrBench.Hex("Ds18b20Dos", sketch));
        using var live = new LiveSimulation(catalog) { Micros = host };
        live.Set(c);
        live.Advance(2.5);
        string serial = live.Serial("U1");
        output.WriteLine(serial);
        Assert.Contains("2 25.00 25.00", serial, StringComparison.Ordinal);
    }

    /// <summary>5 y 6 (bajas): el generador colaba INT0_vect_num como campo de UDR3 y no traía SREG, SPL ni SPH (están en avr/common.h).</summary>
    [Theory]
    [InlineData("atmega328p")]
    [InlineData("atmega2560")]
    public void El_mapa_del_AVR_trae_SREG_y_SP_y_ningun_vector(string chip)
    {
        var map = PeripheralMap.For(McuFamily.OfAvrChip(chip == "atmega2560" ? "ATmega2560" : "ATmega328P"));
        var regs = map.Peripherals.SelectMany(p => p.Registers).ToDictionary(r => r.Name);
        Assert.Equal(0x80005Fu, regs["SREG"].Addr);
        Assert.Equal(0x80005Du, regs["SPL"].Addr);
        Assert.Equal(0x80005Eu, regs["SPH"].Addr);
        Assert.Contains(regs["SREG"].Fields, f => f.Name == "SREG_I" && f.Lsb == 7);
        Assert.DoesNotContain(regs.Values.SelectMany(r => r.Fields), f => f.Name.Contains("_vect", StringComparison.Ordinal));
    }

    /// <summary>7 (baja): «m» en la dirección −1 (16 dígitos F) devolvía el byte 0 de la flash en vez de E01.</summary>
    [AvrFact]
    public void Gdb_en_la_direccion_menos_uno_da_error()
    {
        using var mcu = new AvrMcu("U1", new AvrMcuOptions(HexOf(0xCFFF)) { Debug = true });
        using var client = new TcpClient("127.0.0.1", mcu.GdbPort) { ReceiveTimeout = 10_000 };
        var s = client.GetStream();
        Assert.Equal("S05", Ask(s, "?"));
        Assert.Equal("E01", Ask(s, "mffffffffffffffff,4"));
    }

    /// <summary>8 (baja): un Ctrl+C entre los dos dígitos de la suma la rompía; también ahí es la pausa.</summary>
    [AvrFact]
    public void Un_Ctrl_C_en_la_suma_no_rompe_el_paquete()
    {
        using var mcu = new AvrMcu("U1", new AvrMcuOptions(HexOf(0xCFFF)) { Debug = true });
        using var client = new TcpClient("127.0.0.1", mcu.GdbPort) { ReceiveTimeout = 10_000 };
        var s = client.GetStream();
        s.Write(Encoding.ASCII.GetBytes("$?#3\u0003f"));
        Assert.Equal('+', (char)s.ReadByte());
    }

    /// <summary>
    /// 9 (baja): en Power-down solo se paraban los temporizadores; el ADC acababa dormido. En ADC Noise Reduction el ADC sigue (tabla 9-1:
    /// clkADC activo). La EEPROM acaba su escritura en cualquier modo (sexta tanda: va con su oscilador, como dice la hoja).
    /// </summary>
    [Fact]
    public void En_Power_down_la_EEPROM_y_el_ADC_se_paran()
    {
        // 0: SLEEP; 1: RJMP −1.
        var chip = AvrChip.Atmega328P(new TraceHost());
        var c = chip.Core;
        c.LoadProgram([0x88, 0x95, 0xFF, 0xCF]);
        c.WriteIo(0x3F, 0x04);                       // EEMPE
        c.WriteIo(0x3F, 0x02);                       // EEPE: 3,4 ms
        c.WriteIo(0x7A, 0xC7);                       // ADEN, ADSC, /128: 3200 ciclos
        c.WriteIo(0x53, 0x05);                       // Power-down
        c.Step();
        chip.Run(c.Cycle + 10 * Ms);
        Assert.True(c.Sleeping);
        Assert.Equal(1, chip.Eeprom.Writes);
        Assert.Equal(0ul, chip.Adc.Conversions);
        var nr = AvrChip.Atmega328P(new TraceHost());
        nr.Core.LoadProgram([0x88, 0x95, 0xFF, 0xCF]);
        nr.Core.WriteIo(0x3F, 0x04);
        nr.Core.WriteIo(0x3F, 0x02);
        nr.Core.WriteIo(0x7A, 0xC7);
        nr.Core.WriteIo(0x53, 0x03);                 // ADC Noise Reduction
        nr.Core.Step();
        nr.Run(nr.Core.Cycle + 10 * Ms);
        Assert.Equal(1, nr.Eeprom.Writes);
        Assert.Equal(1ul, nr.Adc.Conversions);
    }

    /// <summary>10 (baja): mandar a una UART que el chip no tiene (la 1 de un Uno) devolvía true sin entregar nada.</summary>
    [AvrFact]
    public void Mandar_a_una_UART_que_no_existe_da_false()
    {
        var c = new Circuit.Circuit();
        c.Components.Add(new ComponentInstance("U1", "Placa_Uno_R3"));
        var host = new AvrHost().With("U1", File.ReadAllText(HexOf(0xCFFF)));
        using var live = new LiveSimulation(AvrCosimTests.Catalog.Value) { Micros = host };
        live.Set(c);
        live.Advance(0.01);
        Assert.True(live.SendSerial("U1", "x"));
        Assert.False(live.SendSerial("U1", "x", 1));
        Assert.False(live.SendSerial("U1", "x", 3));
    }

    /// <summary>11 (baja): un pin del ESP32 con la señal 255 quedaba como TX de una «UART3» que el ESP32 no tiene.</summary>
    [Fact]
    public void La_senal_255_no_es_una_UART_en_el_ESP32()
    {
        var c = new Circuit.Circuit();
        c.Components.Add(new ComponentInstance("M1", "NodeMCU_32S"));
        var sim = CircuitAnalysis.Simulation(c, AvrCosimTests.Catalog.Value, new HashSet<string> { "M1" });
        var port = new CircuitMcuPort(sim, "M1");
        port.ApplyPinState(0, PinState.Create(16, PinMode.PeripheralOutput, signal: 255));
        Assert.Equal((-1, -1), port.UartPins(3));
        port.ApplyPinState(0, PinState.Create(17, PinMode.PeripheralOutput, signal: 198));
        Assert.Equal((17, -1), port.UartPins(2));
    }

    /// <summary>12 (baja): al despertar, el preescalador volvía a empezar su fase (se perdía hasta un tic por cada vez que dormía).</summary>
    [Fact]
    public void Al_despertar_el_preescalador_sigue_su_fase()
    {
        var chip = AvrChip.Atmega328P(new TraceHost());
        var c = chip.Core;
        c.LoadProgram([0xFF, 0xCF]);                 // RJMP −1
        c.WriteIo(0x45, 0x05);                       // Timer0 /1024
        ulong s = c.Cycle;
        chip.Run(s + 500);
        chip.Timer0.Freeze();
        chip.Run(s + 10_500);
        chip.Timer0.Thaw();
        // 500 + 600 ciclos despierto: un tic de /1024.
        chip.Run(s + 11_100);
        Assert.Equal(1, chip.Timer0.Count);
        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"ciclo {c.Cycle}"));
    }
}
