// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Avr;

namespace Unicomp.Core.Tests.Avr;

/// <summary>Sexta revisión de lectura de F9 (Devin, `devin-ucrevf9f`, 23-nov), del reposo: cada prueba se vio fallar antes del arreglo.</summary>
public sealed class AvrRevision6Tests
{
    private const ulong Ms = 16_000;

    // SLEEP, RJMP −1.
    private static readonly byte[] Sleep = [0x88, 0x95, 0xFF, 0xCF];

    /// <summary>
    /// Media: una escritura de EEPROM en curso se paraba en Power-down. La hoja del 328P («Preventing EEPROM Corruption» / EEPROM en
    /// reposo): «When entering Power-down sleep mode while an EEPROM write operation is active, the EEPROM write operation will continue,
    /// and will complete before the Write Access time has passed».
    /// </summary>
    [Fact]
    public void Una_escritura_de_EEPROM_acaba_en_Power_down()
    {
        var chip = AvrChip.Atmega328P(new TraceHost());
        var c = chip.Core;
        c.LoadProgram(Sleep);
        c.WriteIo(0x40, 0x5A);                       // EEDR
        c.WriteIo(0x3F, 0x04);                       // EEMPE
        c.WriteIo(0x3F, 0x02);                       // EEPE: 3,4 ms
        c.WriteIo(0x53, 0x05);                       // Power-down
        c.Step();
        chip.Run(c.Cycle + 5 * Ms);
        Assert.True(c.Sleeping);
        Assert.Equal(1, chip.Eeprom.Writes);
        Assert.Equal(0x5A, c.Eeprom[0]);
        Assert.Equal(0, c.ReadIo(0x3F) & 0x02);
    }

    /// <summary>
    /// Baja: una escritura de E/S con el periférico parado (gdb con el micro dormido) se apuntaba en ciclos absolutos y al volver se
    /// corría otra vez: el temporizador arrancado dormido daba su primer tic tarde.
    /// </summary>
    [Fact]
    public void Arrancar_un_temporizador_parado_cuenta_desde_su_tiempo()
    {
        var chip = AvrChip.Atmega328P(new TraceHost());
        var c = chip.Core;
        c.LoadProgram([0xFF, 0xCF]);
        ulong s = c.Cycle;
        chip.Run(s + 500);
        chip.Timer0.Freeze();
        chip.Run(s + 5_400);
        c.WriteIo(0x45, 0x05);                       // TCCR0B: /1024, escrito con el temporizador parado
        chip.Run(s + 10_500);
        chip.Timer0.Thaw();
        // Arrancó a los 500 ciclos de su tiempo: 1100 despierto dan un tic de /1024.
        chip.Run(s + 11_100);
        Assert.Equal(1, chip.Timer0.Count);
    }

    /// <summary>Baja: EECR leído dormido enseñaba EEMPE caducado aunque la CPU (que cuenta la ventana) estuviera parada.</summary>
    [Fact]
    public void EECR_leido_dormido_conserva_EEMPE()
    {
        var chip = AvrChip.Atmega328P(new TraceHost());
        var c = chip.Core;
        c.LoadProgram(Sleep);
        c.WriteIo(0x53, 0x05);
        c.WriteIo(0x3F, 0x04);                       // EEMPE
        c.Step();
        chip.Run(c.Cycle + 1_000);
        Assert.True(c.Sleeping);
        Assert.Equal(0x04, c.ReadIo(0x3F) & 0x04);
    }

    /// <summary>Baja: con una fuente de despertar ya pendiente, el SLEEP en ADC Noise Reduction no llega a dormir y no debe arrancar la conversión.</summary>
    [Fact]
    public void Si_el_SLEEP_no_duerme_el_ADC_no_arranca()
    {
        var chip = AvrChip.Atmega328P(new TraceHost());
        var c = chip.Core;
        c.LoadProgram(Sleep);
        c.WriteIo(0x68, 0x01);                       // PCICR: PCIE0
        c.WriteIo(0x6B, 0x01);                       // PCMSK0: PB0
        chip.Ports.Input(c.Cycle, 8, true);          // PCIF0 ya pendiente
        c.WriteIo(0x7A, 0x8F);                       // ADEN, ADIE, /128
        c.WriteIo(0x53, 0x03);                       // ADC Noise Reduction
        c.Step();
        chip.Run(c.Cycle + 10_000);
        Assert.False(c.Sleeping);
        Assert.Equal(0ul, chip.Adc.Conversions);
    }

    /// <summary>
    /// Baja: SM = 4 y 5 (reservados en la hoja) paraban los relojes como Power-down pero despertaban con todo como Idle. Ahora son Idle
    /// en las dos cosas (y un aviso dice que el modo está reservado).
    /// </summary>
    [Fact]
    public void Un_modo_reservado_se_trata_como_Idle()
    {
        var host = new TraceHost();
        var chip = AvrChip.Atmega328P(host);
        var c = chip.Core;
        c.LoadProgram(Sleep);
        c.WriteIo(0x45, 0x01);                       // Timer0 sin preescalar
        c.WriteIo(0x53, 0x09);                       // SM = 4, SE
        c.Step();
        int start = chip.Timer0.Count;
        chip.Run(c.Cycle + 100);
        Assert.True(c.Sleeping);
        Assert.Equal((start + 100) % 256, chip.Timer0.Count);
        Assert.Contains(host.Notices, n => n.Contains("reservado", StringComparison.Ordinal));
    }
}
