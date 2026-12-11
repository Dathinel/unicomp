// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Net.Sockets;
using Unicomp.Core.Avr;
using Unicomp.Core.Cosim;
using static Unicomp.Core.Tests.Avr.AvrRevision3Tests;

namespace Unicomp.Core.Tests.Avr;

/// <summary>Quinta revisión de lectura de F9 (Devin, `devin-ucrevf9e`, 23-nov), todo del reposo: cada prueba se vio fallar antes del arreglo.</summary>
public sealed class AvrRevision5Tests
{
    private const ulong Ms = 16_000;

    // NOP ×4, SEI, SLEEP, RJMP −1.
    private static readonly byte[] SeiSleep = [0, 0, 0, 0, 0, 0, 0, 0, 0x78, 0x94, 0x88, 0x95, 0xFF, 0xCF];

    // SLEEP, RJMP −1.
    private static readonly byte[] Sleep = [0x88, 0x95, 0xFF, 0xCF];

    /// <summary>
    /// Media: un START de la TWI en vuelo acababa dormido en Power-down y su TWINT despertaba al micro. La TWI maestra va con clkI/O,
    /// parado en Power-down (tabla 9-1); solo la detección de dirección como esclava despierta.
    /// </summary>
    [Fact]
    public void Un_START_de_la_TWI_no_acaba_ni_despierta_en_Power_down()
    {
        var chip = AvrChip.Atmega328P(new TraceHost());
        var c = chip.Core;
        c.LoadProgram(SeiSleep);
        c.WriteIo(0xBC, 0xA5);                       // TWCR: TWINT, TWSTA, TWEN, TWIE
        c.WriteIo(0x53, 0x05);                       // Power-down
        chip.Run(2 * Ms);
        Assert.True(c.Sleeping);
        Assert.Equal(0, c.ReadIo(0xBC) & 0x80);
    }

    /// <summary>Media: un reset con el micro dormido dejaba la USART, el ADC y la EEPROM parados para siempre.</summary>
    [Fact]
    public void Tras_un_reset_dormido_el_ADC_convierte()
    {
        var chip = AvrChip.Atmega328P(new TraceHost());
        var c = chip.Core;
        c.LoadProgram(Sleep);
        c.WriteIo(0x53, 0x05);
        c.Step();
        Assert.True(c.Sleeping);
        chip.Reset();
        c.WriteIo(0x7A, 0xC7);                       // ADEN, ADSC, /128
        chip.Run(c.Cycle + 10_000);
        Assert.Equal(1ul, chip.Adc.Conversions);
    }

    /// <summary>
    /// Media: la hoja (ADC Noise Reduction Mode): «If the ADC is enabled, a conversion starts automatically when this mode is entered».
    /// Con ADIE, el fin de la conversión despierta (con I a 0, sin vector).
    /// </summary>
    [Fact]
    public void En_ADC_Noise_Reduction_la_conversion_arranca_sola()
    {
        var chip = AvrChip.Atmega328P(new TraceHost());
        var c = chip.Core;
        c.LoadProgram(Sleep);
        c.WriteIo(0x7A, 0x8F);                       // ADEN, ADIE, /128
        c.WriteIo(0x53, 0x03);                       // ADC Noise Reduction
        c.Step();
        chip.Run(c.Cycle + 10_000);
        Assert.Equal(1ul, chip.Adc.Conversions);
        Assert.False(c.Sleeping);
    }

    /// <summary>Baja: leer el temporizador congelado movía su base y la fase del preescalador se perdía al despertar.</summary>
    [Fact]
    public void Leer_el_temporizador_dormido_no_rompe_la_fase()
    {
        var chip = AvrChip.Atmega328P(new TraceHost());
        var c = chip.Core;
        c.LoadProgram([0xFF, 0xCF]);
        c.WriteIo(0x45, 0x05);                       // Timer0 /1024
        ulong s = c.Cycle;
        chip.Run(s + 500);
        chip.Timer0.Freeze();
        chip.Run(s + 5_400);
        Assert.Equal(0, c.ReadIo(0x46));             // TCNT0: el depurador lo mira dormido
        chip.Run(s + 10_500);
        chip.Timer0.Thaw();
        chip.Run(s + 11_100);
        Assert.Equal(1, chip.Timer0.Count);
    }

    /// <summary>
    /// Baja: la ventana de 4 ciclos de EEMPE corría dormida; son ciclos de la CPU, parada dormida, y EEPE al despertar escribe. (Sexta
    /// tanda: ya no se congela la EEPROM, que sigue con su oscilador; la ventana cuenta los ciclos despiertos.)
    /// </summary>
    [Fact]
    public void La_ventana_de_EEMPE_no_corre_dormida()
    {
        var chip = AvrChip.Atmega328P(new TraceHost());
        var c = chip.Core;
        c.LoadProgram(Sleep);
        c.WriteIo(0x68, 0x01);                       // PCICR: PCIE0
        c.WriteIo(0x6B, 0x01);                       // PCMSK0: PB0 = D8
        c.WriteIo(0x53, 0x05);                       // Power-down
        c.WriteIo(0x3F, 0x04);                       // EEMPE
        c.Step();
        Assert.True(c.Sleeping);
        chip.Run(c.Cycle + 1_000);
        chip.Ports.Input(c.Cycle, 8, true);          // PCINT0 despierta (I a 0: sin vector)
        chip.Run(c.Cycle + 1);
        Assert.False(c.Sleeping);
        c.WriteIo(0x3F, 0x02);                       // EEPE
        Assert.Equal(0x02, c.ReadIo(0x3F) & 0x02);
    }

    /// <summary>Baja: gdb escribía SPSR pero la leía como 0 (el valor vive en el SPI, no en la memoria).</summary>
    [AvrFact]
    public void Gdb_lee_lo_que_escribe_en_SPSR()
    {
        using var mcu = new AvrMcu("U1", new AvrMcuOptions(HexOf(0xCFFF)) { Debug = true });
        using var client = new TcpClient("127.0.0.1", mcu.GdbPort) { ReceiveTimeout = 10_000 };
        var s = client.GetStream();
        Assert.Equal("S05", Ask(s, "?"));
        Assert.Equal("OK", Ask(s, "M80004d,1:01"));
        Assert.Equal("01", Ask(s, "m80004d,1"));
    }

    /// <summary>
    /// Baja: lo que llegaba por RX dormido se entregaba de golpe al despertar y desbordaba la FIFO (DOR). Con clkI/O parado el receptor
    /// no muestrea: esos bytes se pierden, sin DOR.
    /// </summary>
    [Fact]
    public void Lo_que_llega_por_RX_dormido_se_pierde_sin_desbordar()
    {
        var chip = AvrChip.Atmega328P(new TraceHost());
        var c = chip.Core;
        c.LoadProgram([0xFF, 0xCF]);
        c.WriteIo(0xC1, 0x10);                       // UCSR0B: RXEN0
        var u = chip.Usarts[0];
        u.Freeze();
        u.Receive(c.Cycle, "hola!"u8);
        chip.Run(c.Cycle + 2 * Ms);
        u.Thaw();
        chip.Run(c.Cycle + 2 * Ms);
        Assert.Equal(0, c.ReadIo(0xC0) & 0x88);      // ni RXC0 ni DOR0
        Assert.Equal(5, u.Dropped);
    }

    /// <summary>Baja: un pin de 1-Wire que era salida al registrarse y luego pasa a entrada seguía leyendo su nivel viejo.</summary>
    [Fact]
    public void Un_pin_de_1_Wire_que_suelta_sin_transaccion_lee_1()
    {
        using var mcu = new AvrMcu("U1", new AvrMcuOptions(HexOf(0xCFFF)));
        var c = mcu.Chip.Core;
        c.WriteIo(0x2A, 0x80);                       // DDRD7: salida a 0
        mcu.PostBusPinsWide(0, CosimRecords.BusOneWire, UInt128.One << 7);
        c.WriteIo(0x2A, 0x00);                       // suelta
        Assert.Equal(0x80, c.ReadIo(0x29) & 0x80);
    }
}
