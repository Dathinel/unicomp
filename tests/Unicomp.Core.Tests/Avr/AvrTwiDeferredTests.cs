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

namespace Unicomp.Core.Tests.Avr;

public sealed class AvrTwiDeferredTests
{
    private static (LiveSimulation Live, AvrChip Chip, I2cBus Bus) Bus()
    {
        var circuit = new Circuit.Circuit();
        foreach (string id in new[] { "U1", "U2" }) circuit.Components.Add(new ComponentInstance(id, "Placa_Uno_R3"));
        void Connect(string a, string b) => circuit.Connect(GuideStep.ParsePin(a), GuideStep.ParsePin(b));
        Connect("U1.GND", "U2.GND");
        foreach (string pin in new[] { "A4", "A5" })
        {
            Connect($"U1.{pin}", $"U2.{pin}");
            circuit.Components.Add(new ComponentInstance(pin, "Resistencia_10k", 4_700));
            Connect($"{pin}.1", "U1.5V"); Connect($"{pin}.2", $"U1.{pin}");
        }
        string hex = File.ReadAllText(AvrRevision3Tests.HexOf(0xCFFF));
        var host = new AvrHost().With("U1", hex).With("U2", hex);
        var live = new LiveSimulation(AvrCosimTests.Catalog.Value) { Micros = host };
        live.Set(circuit); live.Advance(0.001);
        foreach (var m in host.Opened) m.Chip.Core.WriteIo(AvrTwi.Twcr, 0x44);
        var chip = host.Opened.Single(m => m.Reference == "U2").Chip;
        chip.Core.WriteIo(AvrTwi.Twar, 17); chip.Core.WriteIo(AvrTwi.Twcr, 0x45);
        live.Advance(0.001);
        var bus = live.Bus("U1")!;
        bus.MasterWaits = false; bus.MasterCanWait = null;
        Assert.False(bus.MasterWaits);
        return (live, chip, bus);
    }

    private static void Status(AvrCore core, int status, bool mega = false)
    {
        Assert.True(core.IrqPending(mega ? 39 : AvrChip.VTwi));
        Assert.Equal(status, core.ReadIo(AvrTwi.Twsr) & 0xF8);
        core.WriteIo(AvrTwi.Twcr, 0xC5);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void RESET_antes_de_direccion_futura_conserva_dato_y_STOP(bool general)
    {
        var (live, chip, bus) = Bus(); using var simulation = live;
        var c = chip.Core; ulong start = c.Cycle;
        ulong at = chip.Twi.TimeOriginNs + AvrChip.CyclesToNs(start + 12_800);
        uint address = general ? 0u : 8u << 8;
        Assert.Equal(0u, bus.Event(at, address | 1u << 16, 0));
        chip.Run(start + 6_400); chip.SetResetPin(false);
        chip.Run(start + 8_000); chip.SetResetPin(true);
        c.WriteIo(AvrTwi.Twar, 17); c.WriteIo(AvrTwi.Twcr, 0x45);
        chip.Run(start + 12_798); Assert.False(c.IrqPending(AvrChip.VTwi));
        chip.Run(start + 12_802); Status(c, general ? 0x70 : 0x60);
        Assert.Equal(0u, bus.Event(at + 10_000, address | 5u << 16, 0x42));
        Assert.Equal(0u, bus.Event(at + 30_000, address | 3u << 16, 0));
        chip.Run(start + 12_962);
        Assert.Equal(0x42, c.ReadIo(AvrTwi.Twdr)); Status(c, general ? 0x90 : 0x80);
        chip.Run(start + 13_282); Status(c, 0xA0);
        Assert.False(chip.Twi.Busy);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Direccion_futura_rechazada_no_contamina_la_siguiente(bool nextAlreadyQueued)
    {
        var (live, chip, bus) = Bus(); using var simulation = live;
        var c = chip.Core; ulong start = c.Cycle;
        ulong at = chip.Twi.TimeOriginNs + AvrChip.CyclesToNs(start + 12_800);
        Assert.Equal(0u, bus.Event(at, 8u << 8 | 1u << 16, 0));
        Assert.Equal(0u, bus.Event(at + 10_000, 8u << 8 | 5u << 16, 0x42));
        Assert.Equal(0u, bus.Event(at + 30_000, 8u << 8 | 3u << 16, 0));
        chip.Run(start + 6_400); c.WriteIo(AvrTwi.Twar, 18);
        if (nextAlreadyQueued) Assert.Equal(0u, bus.Event(at + 100_000, 9u << 8 | 1u << 16, 0));
        chip.Run(start + 13_602);
        Assert.False(c.IrqPending(AvrChip.VTwi));
        Assert.Equal(nextAlreadyQueued, chip.Twi.Busy);
        chip.Run(start + 14_402);
        if (!nextAlreadyQueued) Assert.Equal(0u, bus.Event(at + 100_000, 9u << 8 | 1u << 16, 0));
        Assert.Equal(0xFF, c.ReadIo(AvrTwi.Twdr));
        Status(c, 0x60);
        Assert.Equal(0u, bus.Event(at + 110_000, 9u << 8 | 5u << 16, 0x5A));
        Assert.Equal(0u, bus.Event(at + 130_000, 9u << 8 | 3u << 16, 0));
        chip.Run(start + 14_562);
        Assert.Equal(0x5A, c.ReadIo(AvrTwi.Twdr)); Status(c, 0x80);
        chip.Run(start + 14_882); Status(c, 0xA0);
        Assert.False(chip.Twi.Busy);
    }

    [Theory]
    [InlineData(false, false)] [InlineData(true, false)]
    [InlineData(false, true)] [InlineData(true, true)]
    public void Cola_ordena_por_sello_y_conserva_el_orden_en_empates(bool mega, bool sameTime)
    {
        var chip = mega ? AvrChip.Atmega2560(new TraceHost()) : AvrChip.Atmega328P(new TraceHost());
        var c = chip.Core; c.LoadProgram([0xFF, 0xCF]);
        c.WriteIo(AvrTwi.Twar, 17); c.WriteIo(AvrTwi.Twcr, 0x45);
        chip.Twi.At(800_000); Assert.True(chip.Twi.Address(0, false));
        chip.Twi.At(sameTime ? 800_000ul : 820_000ul); Assert.Equal(0, chip.Twi.Write(0x42, force: true));
        chip.Twi.At(sameTime ? 800_000ul : 810_000ul); Assert.Equal(0, chip.Twi.Write(0x5A, force: true));
        chip.Twi.At(sameTime ? 800_000ul : 830_000ul); chip.Twi.StopCondition();
        chip.Run(12_798); Assert.False(c.IrqPending(mega ? 39 : AvrChip.VTwi));
        chip.Run(13_300); Status(c, 0x70, mega);
        Assert.Equal(sameTime ? 0x42 : 0x5A, c.ReadIo(AvrTwi.Twdr)); Status(c, 0x90, mega);
        Assert.Equal(sameTime ? 0x5A : 0x42, c.ReadIo(AvrTwi.Twdr)); Status(c, 0x90, mega);
        Status(c, 0xA0, mega);
        Assert.False(chip.Twi.Busy);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Transmisora_futura_termina_con_C0_o_C8_sin_STOP_espurio(bool last)
    {
        var chip = AvrChip.Atmega328P(new TraceHost()); var c = chip.Core;
        c.LoadProgram([0xFF, 0xCF]);
        c.WriteIo(AvrTwi.Twar, 16); c.WriteIo(AvrTwi.Twcr, 0x45);
        chip.Twi.At(800_000); Assert.True(chip.Twi.Address(8, true));
        chip.Run(12_802);
        Assert.Equal(0xA8, c.ReadIo(AvrTwi.Twsr) & 0xF8);
        c.WriteIo(AvrTwi.Twdr, 0x5A); c.WriteIo(AvrTwi.Twcr, last ? (byte)0x85 : (byte)0xC5);
        chip.Twi.At(810_000); Assert.Equal(0x5A, chip.Twi.Read(masterAck: last, force: true));
        chip.Twi.At(820_000); chip.Twi.Read(masterAck: true, force: true);
        chip.Twi.At(830_000); chip.Twi.StopCondition();
        chip.Run(13_300); Status(c, last ? 0xC8 : 0xC0);
        Assert.False(chip.Twi.Busy);
        chip.Twi.At(900_000); Assert.True(chip.Twi.Address(8, false));
        chip.Run(14_402); Status(c, 0x60);
    }
}
