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
using Unicomp.Core.Simulation;
using Unicomp.Core.Sync;

namespace Unicomp.Core.Tests.Avr;

public sealed class AvrRevision11Tests
{
    private static AvrChip Chip(bool mega = false, TraceHost? host = null)
    {
        var chip = mega ? AvrChip.Atmega2560(host ?? new TraceHost()) : AvrChip.Atmega328P(host ?? new TraceHost());
        chip.Core.LoadProgram([0xFF, 0xCF]);
        return chip;
    }

    [Fact]
    public void TWI_rehabilitar_antes_del_sello_no_borra_la_direccion_futura()
    {
        var chip = Chip(); var c = chip.Core;
        c.WriteIo(AvrTwi.Twar, 16); c.WriteIo(AvrTwi.Twcr, 0x45);
        chip.Twi.At(800_000); Assert.True(chip.Twi.Address(8, false));
        chip.Run(6_400); c.WriteIo(AvrTwi.Twcr, 0);
        chip.Run(8_000); c.WriteIo(AvrTwi.Twcr, 0x45);
        chip.Run(12_798); Assert.False(c.IrqPending(AvrChip.VTwi));
        chip.Run(12_802);
        Assert.True(c.IrqPending(AvrChip.VTwi));
        Assert.Equal(0x60, c.ReadIo(AvrTwi.Twsr) & 0xF8);
        c.WriteIo(AvrTwi.Twcr, 0xC5);
        chip.Twi.At(810_000); Assert.Equal(0, chip.Twi.Write(0x5A));
        chip.Run(13_000); Assert.Equal(0x5A, c.ReadIo(AvrTwi.Twdr));
    }

    [Theory]
    [InlineData(false, true, true)] [InlineData(true, true, true)]
    [InlineData(false, false, true)] [InlineData(true, false, true)]
    [InlineData(false, true, false)] [InlineData(true, true, false)]
    public void TWI_el_ACK_espera_la_configuracion_en_el_sello(bool reverse, bool enabledAtRequest, bool initiallyEnabled)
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
        using var live = new LiveSimulation(AvrCosimTests.Catalog.Value) { Micros = host };
        live.Set(circuit); live.Advance(0.001);
        string master = reverse ? "U2" : "U1", slave = reverse ? "U1" : "U2";
        var chip = host.Opened.Single(m => m.Reference == slave).Chip; var c = chip.Core;
        foreach (var m in host.Opened) m.Chip.Core.WriteIo(AvrTwi.Twcr, 0x44);
        c.WriteIo(AvrTwi.Twar, 16); c.WriteIo(AvrTwi.Twcr, 0x45);
        live.Advance(0.001);
        if (!initiallyEnabled) c.WriteIo(AvrTwi.Twcr, 0);
        ulong start = c.Cycle, at = start + 12_800;
        var bus = live.Bus(master)!;
        uint sla = 8u << 8 | 1u << 16;
        Assert.Equal(I2cBus.StretchWrite, bus.Event(chip.Twi.TimeOriginNs + AvrChip.CyclesToNs(at), sla, 0));
        Assert.Equal(I2cBus.StretchWrite, bus.Event(chip.Twi.TimeOriginNs + AvrChip.CyclesToNs(at + 16), sla, 0));
        chip.Run(start + 6_400); c.WriteIo(AvrTwi.Twcr, 0);
        chip.Run(start + 8_000);
        if (enabledAtRequest) c.WriteIo(AvrTwi.Twcr, 0x45);
        chip.Run(at + 2);
        c.WriteIo(AvrTwi.Twar, 18); // El ACK corresponde al sello original, no a la configuración del reintento.
        Assert.Equal(enabledAtRequest ? 0u : 1u, bus.Event(chip.Twi.TimeOriginNs + AvrChip.CyclesToNs(at + 16_000), sla, 0));
        Assert.Equal(enabledAtRequest, c.IrqPending(AvrChip.VTwi));
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void TWI_maestro_sin_espera_conserva_datos_y_STOP_futuros(bool general)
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
        using var live = new LiveSimulation(AvrCosimTests.Catalog.Value) { Micros = host };
        live.Set(circuit); live.Advance(0.001);
        foreach (var m in host.Opened) m.Chip.Core.WriteIo(AvrTwi.Twcr, 0x44);
        var chip = host.Opened.Single(m => m.Reference == "U2").Chip; var c = chip.Core;
        c.WriteIo(AvrTwi.Twar, 17); c.WriteIo(AvrTwi.Twcr, 0x45);
        live.Advance(0.001);
        var bus = live.Bus("U1")!;
        bus.MasterWaits = false; bus.MasterCanWait = null;
        Assert.False(bus.MasterWaits);
        ulong start = c.Cycle;
        ulong at = chip.Twi.TimeOriginNs + AvrChip.CyclesToNs(start + 12_800);
        uint address = general ? 0u : 8u << 8;
        Assert.Equal(0u, bus.Event(at, address | 1u << 16, 0));
        Assert.Equal(0u, bus.Event(at + 10_000, address | 5u << 16, 0x42));
        Assert.Equal(0u, bus.Event(at + 20_000, address | 5u << 16, 0x5A));
        Assert.Equal(0u, bus.Event(at + 30_000, address | 3u << 16, 0));
        Assert.False(c.IrqPending(AvrChip.VTwi));
        chip.Run(start + 12_802);
        Assert.Equal(general ? 0x70 : 0x60, c.ReadIo(AvrTwi.Twsr) & 0xF8);
        foreach (byte value in new byte[] { 0x42, 0x5A })
        {
            c.WriteIo(AvrTwi.Twcr, 0xC5); chip.Run(c.Cycle + 200);
            Assert.True(c.IrqPending(AvrChip.VTwi));
            Assert.Equal(general ? 0x90 : 0x80, c.ReadIo(AvrTwi.Twsr) & 0xF8);
            Assert.Equal(value, c.ReadIo(AvrTwi.Twdr));
        }
        c.WriteIo(AvrTwi.Twcr, 0xC5); chip.Run(c.Cycle + 200);
        Assert.True(c.IrqPending(AvrChip.VTwi));
        Assert.Equal(0xA0, c.ReadIo(AvrTwi.Twsr) & 0xF8);
        c.WriteIo(AvrTwi.Twcr, 0xC5); chip.Run(c.Cycle + 200);
        Assert.False(c.IrqPending(AvrChip.VTwi));
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void COM0A_01_con_TOP_fijo_conserva_GPIO(bool mega)
    {
        var chip = Chip(mega); var c = chip.Core;
        int ddr = mega ? 0x24 : 0x2A, port = ddr + 1, gpio = mega ? 13 : 6;
        byte bit = mega ? (byte)0x80 : (byte)0x40;
        c.WriteIo(ddr, bit); c.WriteIo(port, bit);
        c.WriteIo(0x44, 0x43); c.WriteIo(0x45, 3);
        Assert.True(chip.Ports.Emitted(gpio)!.Value.Level);
        chip.Run(20_000); Assert.True(chip.Ports.Emitted(gpio)!.Value.Level);
        c.WriteIo(port, 0); Assert.False(chip.Ports.Emitted(gpio)!.Value.Level);
        c.WriteIo(port, bit); Assert.True(chip.Ports.Emitted(gpio)!.Value.Level);
    }

    [Theory]
    [InlineData(5, 8)] [InlineData(8, 5)] [InlineData(5, 7)] [InlineData(8, 6)]
    public void USART_captura_el_ancho_al_START(int queuedBits, int startBits)
    {
        var chip = Chip(); var c = chip.Core;
        c.WriteIo(0xC1, 0x10); c.WriteIo(0xC2, (byte)((queuedBits - 5) << 1));
        chip.Usart0.Receive(1_000, [0xFF]);
        chip.Run(500); c.WriteIo(0xC2, (byte)((startBits - 5) << 1));
        chip.Run(1_002); c.WriteIo(0xC2, (byte)((queuedBits - 5) << 1));
        chip.Run(1_200);
        Assert.Equal((1 << startBits) - 1, c.ReadIo(0xC6));
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void MCUSR_acumula_causas_con_RESET_sostenido(bool mega)
    {
        var chip = Chip(mega); var c = chip.Core;
        c.WriteIo(0x54, 0);
        chip.SetResetPin(false, false); chip.Run(100);
        chip.SetResetPin(false, true); chip.Run(200);
        chip.SetResetPin(false, false); chip.SetResetPin(true, false);
        Assert.Equal(6, c.ReadIo(0x54));
    }

    [Fact]
    public void El_puerto_envia_brownout_aunque_RESET_ya_este_bajo()
    {
        var circuit = new Circuit.Circuit();
        circuit.Components.Add(new ComponentInstance("U1", "Placa_Uno_R3"));
        var sim = CircuitAnalysis.Simulation(circuit, AvrCosimTests.Catalog.Value, new HashSet<string> { "U1" });
        var pins = (McuPins)sim.Elements["U1"];
        var supply = sim.Outputs.Single(o => o.Source.Nodes[0] == pins.Nodes[1]).Source;
        var reset = new Dc(5);
        sim.Simulator.Add(new VoltageSource(pins.Nodes[2], pins.Nodes[0], reset));
        sim.Simulator.OperatingPoint();
        var port = new CircuitMcuPort(sim, "U1", family: McuFamily.Avr);
        Assert.True(port.Level(McuEdge.En));
        var edges = new List<McuEdge>();
        reset.Level = 0; sim.Simulator.OperatingPoint(); port.CollectEdges(0, 1_000, edges);
        Assert.Contains(edges, e => e.Gpio == McuEdge.En && !e.Level && !e.Brownout);
        edges.Clear(); supply.Waveform = new Dc(0); sim.Simulator.OperatingPoint();
        port.CollectEdges(1_000, 2_000, edges);
        Assert.Contains(edges, e => e.Gpio == McuEdge.En && !e.Level && e.Brownout);
        edges.Clear(); port.CollectEdges(2_000, 3_000, edges);
        Assert.DoesNotContain(edges, e => e.Gpio == McuEdge.En);
        supply.Waveform = new Dc(5); sim.Simulator.OperatingPoint();
        port.CollectEdges(3_000, 4_000, edges);
        Assert.Contains(edges, e => e.Gpio == McuEdge.En && !e.Level && !e.Brownout);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void EEPROM_no_termina_sin_energia_durante_RESET(bool recoverBeforeDeadline)
    {
        var host = new TraceHost(); var chip = Chip(host: host); var c = chip.Core;
        c.WriteIo(AvrEeprom.Eedr, 0x5A); c.WriteIo(AvrEeprom.Eecr, 4); c.WriteIo(AvrEeprom.Eecr, 2);
        chip.Run(16_000); chip.SetResetPin(false, false);
        chip.Run(32_000); host.Vcc = 0; chip.SetResetPin(false, true);
        chip.Run(40_000);
        if (recoverBeforeDeadline) { host.Vcc = 5; chip.SetResetPin(false, false); }
        chip.Run(80_000);
        Assert.Equal(0, chip.Eeprom.Writes);
        Assert.Equal(0xFF, c.Eeprom[0]);
        Assert.Equal(0, c.ReadIo(AvrEeprom.Eecr) & 2);
    }

    [Theory]
    [InlineData(100ul)] [InlineData(200ul)]
    public void ASSR_y_TCNT2_comparten_la_fase_de_TOSC(ulong origin)
    {
        var chip = Chip(); var c = chip.Core;
        chip.Run(origin); c.WriteIo(0xB6, 0x20); c.WriteIo(0xB1, 1);
        c.Hold(origin + 976); Assert.Equal(1, c.ReadIo(0xB6) & 1);
        c.Hold(origin + 977); Assert.Equal(0, c.ReadIo(0xB6) & 1);
        c.Hold(origin + 1_464); Assert.Equal(0, c.ReadIo(0xB2));
        c.Hold(origin + 1_465); Assert.Equal(1, c.ReadIo(0xB2));
    }

    [Theory]
    [InlineData(1, 1_565ul)] [InlineData(2, 4_983ul)]
    public void PSRASY_no_cambia_los_flancos_del_cristal(byte cs, ulong firstTick)
    {
        var chip = Chip(); var c = chip.Core;
        chip.Run(100); c.WriteIo(0xB6, 0x20); c.WriteIo(0xB1, cs);
        chip.Run(1_200); c.WriteIo(0x43, 2);
        c.Hold(firstTick - 1); Assert.Equal(0, c.ReadIo(0xB2));
        c.Hold(firstTick); Assert.Equal(1, c.ReadIo(0xB2));
    }

    [Fact]
    public void ASSR_y_TCNT2_conservan_su_fase_al_congelarse()
    {
        var chip = Chip(); var c = chip.Core;
        chip.Run(100); c.WriteIo(0xB6, 0x20); c.WriteIo(0xB1, 1);
        chip.Run(600); chip.Timer2.Freeze(); chip.Run(10_000); chip.Timer2.Thaw();
        c.Hold(10_476); Assert.Equal(1, c.ReadIo(0xB6) & 1);
        c.Hold(10_477); Assert.Equal(0, c.ReadIo(0xB6) & 1);
        c.Hold(10_964); Assert.Equal(0, c.ReadIo(0xB2));
        c.Hold(10_965); Assert.Equal(1, c.ReadIo(0xB2));
    }
}
