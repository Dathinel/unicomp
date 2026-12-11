// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Avr;
using Unicomp.Core.Cosim;

namespace Unicomp.Core.Tests.Avr;

/// <summary>Los dos casos del reposo que la sexta revisión dejó anotados (23-nov): cada prueba se vio fallar antes del arreglo.</summary>
public sealed class AvrRevision7Tests
{
    // SLEEP, RJMP −1.
    private static readonly byte[] Sleep = [0x88, 0x95, 0xFF, 0xCF];

    /// <summary>
    /// Un flanco en INT0 del 328P levantaba su bandera en Power-down y despertaba. La hoja (External Interrupts): «recognition of falling
    /// or rising edge interrupts on INT0 or INT1 requires the presence of an I/O clock»; la tabla 9-1: «For INT1 and INT0, only level
    /// interrupt». El nivel bajo sí despierta.
    /// </summary>
    [Fact]
    public void En_Power_down_un_flanco_en_INT0_del_328P_no_despierta_y_el_nivel_si()
    {
        var chip = AvrChip.Atmega328P(new TraceHost());
        var c = chip.Core;
        c.LoadProgram(Sleep);
        chip.Ports.Input(c.Cycle, 2, true);          // D2 = INT0 en alto
        c.WriteIo(0x69, 0x02);                       // EICRA: INT0 por flanco de bajada
        c.WriteIo(0x3D, 0x01);                       // EIMSK: INT0
        c.WriteIo(0x53, 0x05);                       // Power-down
        c.Step();
        chip.Ports.Input(c.Cycle, 2, false);
        chip.Run(c.Cycle + 1_000);
        Assert.True(c.Sleeping);
        Assert.Equal(0, c.ReadIo(0x3C) & 0x01);      // EIFR: sin INTF0
        // Por nivel bajo (ISC = 00) sí despierta.
        c.WriteIo(0x69, 0x00);
        chip.Run(c.Cycle + 1_000);
        Assert.False(c.Sleeping);
    }

    /// <summary>
    /// En el 2560 INT3:0 se registran de forma asíncrona (también por flanco) e INT7:4 necesitan el reloj de E/S para el flanco (hoja,
    /// External Interrupts; tabla 11-1: «For INT7:4, only level interrupt»): en Power-down un flanco en INT0 despierta y uno en INT4 no.
    /// </summary>
    [Theory]
    [InlineData(21, 0, true)]                         // D21 = PD0 = INT0
    [InlineData(2, 4, false)]                         // D2 = PE4 = INT4
    public void En_Power_down_el_2560_despierta_por_flanco_solo_con_INT0_a_INT3(int gpio, int intn, bool wakes)
    {
        var chip = AvrChip.Atmega2560(new TraceHost());
        var c = chip.Core;
        c.LoadProgram(Sleep);
        chip.Ports.Input(c.Cycle, gpio, true);
        c.WriteIo(intn < 4 ? 0x69 : 0x6A, (byte)(0x02 << (2 * (intn % 4))));   // flanco de bajada
        c.WriteIo(0x3D, (byte)(1 << intn));
        c.WriteIo(0x53, 0x05);
        c.Step();
        chip.Ports.Input(c.Cycle, gpio, false);
        chip.Run(c.Cycle + 1_000);
        Assert.Equal(!wakes, c.Sleeping);
    }

    /// <summary>
    /// Una entrada «en pasado» (con ciclo ya pasado, entre corridas) con el micro dormido lo despertaba al final de la corrida siguiente;
    /// tiene que despertar al empezarla. Tras SLEEP el programa sube D13: el flanco sale a los pocos ciclos, no a los 10 000.
    /// </summary>
    [Fact]
    public void Una_entrada_en_pasado_despierta_al_empezar_la_corrida()
    {
        var host = new TraceHost();
        var chip = AvrChip.Atmega328P(host);
        var c = chip.Core;
        c.LoadProgram([0x88, 0x95, 0x2D, 0x9A, 0xFF, 0xCF]);   // SLEEP, SBI PORTB,5, RJMP −1
        c.WriteIo(0x24, 0x20);                       // DDRB5: D13 salida
        c.WriteIo(0x68, 0x01);                       // PCICR: PCIE0
        c.WriteIo(0x6B, 0x01);                       // PCMSK0: PB0 = D8
        c.WriteIo(0x53, 0x05);
        c.Step();
        Assert.True(c.Sleeping);
        ulong start = c.Cycle;
        chip.Ports.Input(start - 1, 8, true);        // llegó con un ciclo ya pasado
        chip.Run(start + 10_000);
        var rise = host.Pins.First(p => p.State.Gpio == 13 && p.State.Level);
        Assert.InRange(rise.Cycle, start, start + 50);
    }
}
