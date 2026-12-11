// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Avr;
using Unicomp.Core.Cosim;

namespace Unicomp.Core.Tests.Avr;

public sealed class AvrF9PendingTests
{
    private static AvrChip Chip(bool mega, TraceHost? host = null)
    {
        var chip = mega ? AvrChip.Atmega2560(host ?? new TraceHost()) : AvrChip.Atmega328P(host ?? new TraceHost());
        byte[] image = new byte[chip.Core.Flash.Length * 2];
        image[^12] = 0x88; image[^11] = 0x95; // SLEEP desde NRWW.
        image[^8] = 0x04; image[^7] = 0x91; // LPM r16,Z para fusibles y bloqueos.
        // SPM seguido de RJMP ., en el extremo de la sección de arranque.
        image[^4] = 0xE8; image[^3] = 0x95; image[^2] = 0xFF; image[^1] = 0xCF;
        chip.Core.LoadProgram(image);
        return chip;
    }

    private static void Spm(AvrChip chip, byte command, int address, ushort data = 0)
    {
        var c = chip.Core;
        c.Pc = c.Flash.Length - 2;
        c.Data[30] = (byte)address; c.Data[31] = (byte)(address >> 8);
        if (c.Flash.Length > 0x10000) c.WriteIo(0x5B, (byte)(address >> 16));
        c.Data[0] = (byte)data; c.Data[1] = (byte)(data >> 8);
        c.WriteIo(0x57, command); c.Step();
    }

    [Theory]
    [InlineData(false, 0x100)]
    [InlineData(true, 0x20100)]
    public void SPM_borra_programa_y_ejecuta_la_flash_nueva(bool mega, int address)
    {
        var chip = Chip(mega); var c = chip.Core;
        Spm(chip, 3, address);
        Assert.Equal(0x41, c.ReadIo(0x57) & 0x41);
        chip.Run(c.Cycle + 80_000);
        Assert.Equal(0xFFFF, c.Flash[address / 2]);
        Assert.Equal(0x40, c.ReadIo(0x57) & 0x41);
        Spm(chip, 1, address, 0xE50A); // LDI r16,0x5A
        Spm(chip, 5, address);
        chip.Run(c.Cycle + 80_000);
        Spm(chip, 0x11, address);
        Assert.Equal(0, c.ReadIo(0x57) & 0x41);
        c.Pc = address / 2; c.Step();
        Assert.Equal(0x5A, c.Data[16]);
        Assert.Equal(0xFFFF, c.Flash[address / 2 + 1]);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void SPM_fuera_del_boot_y_fuera_de_ventana_no_programa(bool mega)
    {
        var chip = Chip(mega); var c = chip.Core;
        c.WriteIo(0x57, 3); c.Cycle += 5;
        Assert.Equal(0, c.ReadIo(0x57) & 0x1F);
        c.Pc = c.Flash.Length - 2; c.Step();
        Assert.Equal(0, c.Flash[0]);
        c.LoadProgram([0xE8, 0x95]); c.Pc = 0;
        c.WriteIo(0x57, 3); c.Step();
        Assert.Equal(0x95E8, c.Flash[0]);
    }

    [Theory]
    [InlineData(false, false)] [InlineData(false, true)]
    [InlineData(true, false)] [InlineData(true, true)]
    public void OCM_tabla_AND_OR_y_DDR(bool a, bool b)
    {
        var chip = Chip(true); var c = chip.Core;
        c.WriteIo(0x24, 0x80);
        chip.Ports.SetTimerOutput(13, "Timer0", new(null, a, Peripheral: false), null, (_, _) => { });
        chip.Ports.SetTimerOutput(13, "Timer1", new(null, b, Peripheral: false), null, (_, _) => { });
        Assert.Equal(a && b, chip.Ports.Emitted(13)!.Value.Level);
        c.WriteIo(0x25, 0x80);
        Assert.Equal(a || b, chip.Ports.Emitted(13)!.Value.Level);
        c.WriteIo(0x24, 0);
        Assert.Equal(PinMode.Input, chip.Ports.Emitted(13)!.Value.Mode);
        chip.Ports.SetTimerOutput(13, "Timer1", null, null, (_, _) => { });
        c.WriteIo(0x24, 0x80);
        Assert.Equal(a, chip.Ports.Emitted(13)!.Value.Level);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void SPM_NRWW_para_CPU_pero_no_Timer0(bool mega)
    {
        var chip = Chip(mega); var c = chip.Core;
        c.WriteIo(0x45, 1);
        Spm(chip, 3, chip.Spm.NrwwStart);
        int pc = c.Pc;
        chip.Run(c.Cycle + 100);
        Assert.Equal(pc, c.Pc);
        Assert.NotEqual(0, c.ReadIo(0x46));
        Assert.Equal(1, c.ReadIo(0x57) & 1);
        chip.Run(AvrSpm.ProgrammingCycles + 20);
        Assert.Equal(0, c.ReadIo(0x57) & 0x41);
        Assert.Equal(0xFFFF, c.Flash[chip.Spm.NrwwStart / 2]);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void SPM_lock_bits_solo_se_programan_y_sobreviven_RESET(bool mega)
    {
        var chip = Chip(mega); var c = chip.Core;
        Spm(chip, 9, 1, 0xFB); // BLB01: prohíbe escribir la aplicación.
        Spm(chip, 9, 1, 0xFF);
        chip.Reset();
        Assert.Equal(0xFB, chip.Spm.LockBits);
        Spm(chip, 3, 0x100);
        Assert.Equal(0, c.ReadIo(0x57) & 1);
        Assert.Equal(0, c.Flash[0x80]);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void SPM_READY_y_fusibles_de_boot(bool mega)
    {
        var chip = Chip(mega); var c = chip.Core;
        int vector = mega ? 40 : 25;
        chip.Spm.HighFuse = 0xDE; // BOOTSZ = 11, BOOTRST programado.
        chip.Reset();
        Assert.Equal(c.Flash.Length - (mega ? 512 : 256), c.Pc);
        c.WriteIo(0x57, 0x80);
        Assert.True(c.IrqPending(vector));
        Spm(chip, 0x83, 0x100);
        Assert.False(c.IrqPending(vector));
        chip.Run(c.Cycle + 80_000);
        Assert.True(c.IrqPending(vector));
        Spm(chip, 0x91, 0);
        c.WriteIo(0x55, 1); c.WriteIo(0x55, 2);
        c.Step(); c.Step();
        c.Sreg = AvrCore.FlagI;
        c.Run(c.Cycle + 1);
        Assert.Equal(chip.Spm.BootStart / 2 + vector * 2, c.Pc);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void SPM_reset_conserva_escritura_en_curso_y_borra_buffer(bool mega)
    {
        var chip = Chip(mega); var c = chip.Core;
        Spm(chip, 3, 0x100); chip.Run(c.Cycle + 80_000);
        Spm(chip, 1, 0x100, 0x1234); Spm(chip, 5, 0x100);
        chip.Reset();
        c.Pc = c.Flash.Length - 1;
        chip.Run(c.Cycle + 80_000);
        Assert.Equal(0x1234, c.Flash[0x80]);
        Spm(chip, 3, 0x100); chip.Run(c.Cycle + 80_000);
        Spm(chip, 5, 0x100); chip.Run(c.Cycle + 80_000);
        Assert.Equal(0xFFFF, c.Flash[0x80]);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void SPM_LPM_lee_fusibles_y_lock_y_consume_la_orden(bool mega)
    {
        var chip = Chip(mega); var c = chip.Core;
        Spm(chip, 9, 1, 0xFB);
        foreach (var (address, expected) in new[] { (0, chip.Spm.LowFuse), (1, (byte)0xFB), (2, chip.Spm.ExtendedFuse), (3, chip.Spm.HighFuse) })
        {
            c.Pc = c.Flash.Length - 4; c.Data[30] = (byte)address; c.Data[31] = 0;
            c.WriteIo(0x57, 9); c.Step();
            Assert.Equal(expected, c.Data[16]);
            Assert.Equal(0, c.ReadIo(0x57) & 0x1F);
        }
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void SPM_termina_en_ADC_Noise_Reduction_y_despierta_por_READY(bool mega)
    {
        var chip = Chip(mega); var c = chip.Core;
        Spm(chip, 0x83, 0x100);
        c.WriteIo(0x53, 3); c.Pc = c.Flash.Length - 6; c.Step();
        Assert.True(c.Sleeping);
        chip.Run(c.Cycle + 80_000);
        Assert.False(chip.Spm.Busy);
        Assert.False(c.Sleeping);
        Assert.True(c.IrqPending(mega ? 40 : 25));
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void SPM_termina_con_el_pin_RESET_bajo(bool mega)
    {
        var chip = Chip(mega); var c = chip.Core;
        Spm(chip, 3, 0x100);
        chip.SetResetPin(false);
        chip.Run(c.Cycle + 80_000);
        Assert.False(chip.Spm.Busy);
        Assert.Equal(0xFFFF, c.Flash[0x80]);
        chip.SetResetPin(true);
        Assert.Equal(0xFFFF, c.Flash[0x80]);
    }

    [Theory]
    [InlineData(false, false, false)] [InlineData(false, false, true)]
    [InlineData(false, true, false)] [InlineData(false, true, true)]
    [InlineData(true, false, false)] [InlineData(true, false, true)]
    [InlineData(true, true, false)] [InlineData(true, true, true)]
    public void SPM_no_termina_sin_energia_durante_RESET(bool mega, bool program, bool notifyAndRecover)
    {
        var host = new TraceHost(); var chip = Chip(mega, host); var c = chip.Core;
        if (program)
        {
            Spm(chip, 3, 0x100); chip.Run(c.Cycle + 80_000);
            Spm(chip, 1, 0x100, 0x1234);
        }
        ushort before = c.Flash[0x80];
        Spm(chip, program ? (byte)5 : (byte)3, 0x100);
        ulong start = c.Cycle;
        chip.Run(start + 16_000); chip.SetResetPin(false, false);
        chip.Run(start + 32_000); host.Vcc = 0;
        if (notifyAndRecover)
        {
            chip.SetResetPin(false, true);
            host.Vcc = 5; chip.SetResetPin(false, false);
        }
        chip.Run(start + 80_000);
        Assert.Equal(before, c.Flash[0x80]);
        Assert.False(chip.Spm.Busy);
        Assert.Equal(0, c.ReadIo(0x57) & 1);
        host.Vcc = 5; chip.SetResetPin(true); chip.Run(c.Cycle + 80_000);
        Assert.Equal(before, c.Flash[0x80]);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void SPM_y_EEPROM_se_excluyen_y_EEPROM_borra_buffer(bool mega)
    {
        var chip = Chip(mega); var c = chip.Core;
        Spm(chip, 3, 0x100);
        c.WriteIo(AvrEeprom.Eecr, 4); c.WriteIo(AvrEeprom.Eecr, 2);
        Assert.Equal(0, c.ReadIo(AvrEeprom.Eecr) & 2);
        chip.Run(c.Cycle + 80_000);
        Spm(chip, 1, 0x100, 0x1234);
        c.WriteIo(AvrEeprom.Eecr, 4); c.WriteIo(AvrEeprom.Eecr, 2);
        Spm(chip, 5, 0x100);
        Assert.Equal(0, c.ReadIo(0x57) & 1);
        chip.Run(c.Cycle + 80_000);
        Spm(chip, 5, 0x100); chip.Run(c.Cycle + 80_000);
        Assert.Equal(0xFFFF, c.Flash[0x80]);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void SPM_redecodifica_operando_de_dos_palabras_en_limite_de_pagina(bool mega)
    {
        var chip = Chip(mega); var c = chip.Core;
        byte[] image = c.Flash.SelectMany(w => new[] { (byte)w, (byte)(w >> 8) }).ToArray();
        image[0xFE] = 0x00; image[0xFF] = 0x91; // LDS r16, dirección en la página siguiente.
        c.LoadProgram(image);
        Spm(chip, 3, 0x100); chip.Run(c.Cycle + 80_000);
        Spm(chip, 1, 0x100, 0x0200); Spm(chip, 5, 0x100); chip.Run(c.Cycle + 80_000);
        Spm(chip, 0x11, 0);
        c.Data[0x200] = 0x6B; c.Pc = 0x7F; c.Step();
        Assert.Equal(0x6B, c.Data[16]);
    }

    [Fact]
    public void OCM_combina_fases_PWM_y_restaura_OC0A_al_desconectar_OC1C()
    {
        var chip = Chip(true); var c = chip.Core;
        c.Pc = c.Flash.Length - 1;
        c.WriteIo(0x24, 0x80);
        c.WriteIo(0x47, 63); c.WriteIo(0x44, 0x83); c.WriteIo(0x45, 1);
        c.WriteIo(0x8D, 0); c.WriteIo(0x8C, 127);
        c.WriteIo(0x80, 0x09); c.WriteIo(0x81, 0x09); // OC1C, PWM rápido de 8 bits.
        chip.Run(256);
        for (ulong cycle = 256; cycle < 768; cycle += 2)
        {
            chip.Run(cycle);
            bool a = c.ReadIo(0x46) <= 63, b = c.ReadIo(0x84) <= 127;
            c.WriteIo(0x25, 0);
            Assert.Equal(a && b, chip.Ports.Emitted(13)!.Value.Level);
            c.WriteIo(0x25, 0x80);
            Assert.Equal(a || b, chip.Ports.Emitted(13)!.Value.Level);
        }
        c.WriteIo(0x80, 1);
        Assert.False(chip.Ports.TimerModulated(13));
        Assert.Equal(PinMode.PeripheralOutput, chip.Ports.Emitted(13)!.Value.Mode);
    }
}
