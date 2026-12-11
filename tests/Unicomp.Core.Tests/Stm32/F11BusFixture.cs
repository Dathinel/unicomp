// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Circuit;
using Unicomp.Core.Cosim;
using Unicomp.Core.Simulation;
using Unicomp.Core.Sync;

namespace Unicomp.Core.Tests.Stm32;

internal sealed class F11BusFixture
{
    public CircuitSimulation Simulation { get; }
    public CircuitMcuPort Port { get; }
    public I2cBus Bus { get; }
    public McuPins Pins { get; }
    public int[] Sda { get; } = [23, 19, 41];
    public int[] Scl { get; } = [22, 26, 8];

    public F11BusFixture(bool pico = false)
    {
        if (pico) { Sda = [4, 6, 8]; Scl = [5, 7, 9]; }
        var catalog = pico ? Rp2040.Rp2040CosimTests.Catalog.Value : Stm32Bench.Catalog.Value;
        var family = pico ? McuFamily.Rp2040 : McuFamily.Stm32F4;
        var c = new Circuit.Circuit();
        c.Components.Add(new ComponentInstance("U1", pico ? "Placa_Pico" : "Placa_Nucleo_F401RE"));
        for (int bus = 0; bus < 3; bus++)
        {
            string device = "S" + bus;
            c.Components.Add(new ComponentInstance(device, "AHT20_BMP280"));
            foreach (var (a, b) in new[] { ("3V3", "VDD"), ("GND", "GND"), (family.Label(Sda[bus]), "SDA"), (family.Label(Scl[bus]), "SCL") })
                c.Connect(new PinRef("U1", a), new PinRef(device, b));
        }
        Simulation = CircuitAnalysis.Simulation(c, catalog, new HashSet<string> { "U1" });
        Port = new CircuitMcuPort(Simulation, "U1", family: family);
        Pins = Assert.IsType<McuPins>(Simulation.Elements["U1"]);
        for (int bus = 0; bus < 3; bus++)
        {
            Port.ApplyPinState(0, PinState.Create(Sda[bus], PinMode.PeripheralOutput, level: true, openDrain: true, signal: I2cBus.Signals[bus].Sda));
            Port.ApplyPinState(0, PinState.Create(Scl[bus], PinMode.PeripheralOutput, level: true, openDrain: true, signal: I2cBus.Signals[bus].Scl));
        }
        Simulation.Simulator.Step(0.001);
        Bus = new I2cBus(Simulation, c, catalog, "U1");
    }

    public void Attach(params II2cTarget[] targets) => Bus.Micros = () => targets.Select((target, bus) =>
        ("AVR" + bus, Pins.Nodes[3 + Pins.IndexOf(Sda[bus])], Pins.Nodes[3 + Pins.IndexOf(Scl[bus])], Pins.Nodes[1], Pins.Nodes[0], 2.7, target));

    public uint Event(int bus, int ev, uint data = 0, int address = 0x38) => Bus.Event(1_000_000, (uint)(bus | address << 8 | ev << 16), data);
}

public sealed class Stm32CosimF11BusTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void N4_Cada_bus_escribe_y_lee_su_propio_sensor(bool pico)
    {
        var f = new F11BusFixture(pico);
        for (int bus = 0; bus < 3; bus++) Assert.Equal(0u, f.Event(bus, 1, address: 0x77));
        for (int bus = 0; bus < 3; bus++) Assert.Equal(0u, f.Event(bus, 5, 0xF5));
        for (int bus = 0; bus < 3; bus++) Assert.Equal(0u, f.Event(bus, 5, (uint)(0x20 * (bus + 1))));
        for (int bus = 0; bus < 3; bus++) f.Event(bus, 3);
        for (int bus = 0; bus < 3; bus++)
        {
            Assert.Equal(0u, f.Event(bus, 1, address: 0x77));
            Assert.Equal(0u, f.Event(bus, 5, 0xF5));
            Assert.Equal(0u, f.Event(bus, 0, address: 0x77));
        }
        for (int bus = 0; bus < 3; bus++) Assert.Equal((uint)(0x20 * (bus + 1)), f.Event(bus, 6, 1));
        for (int bus = 0; bus < 3; bus++) f.Event(bus, 3);
    }

    [Fact]
    public void N4_Tres_buses_conservan_destinatario_fallo_y_registro()
    {
        var f = new F11BusFixture();
        for (int bus = 0; bus < 3; bus++) Assert.Equal(0u, f.Event(bus, 1));
        Assert.Empty(f.Bus.Log);
        Assert.Equal(1u, f.Event(255, 1));
        Assert.Equal(0xFFu, f.Event(255, 6));
        for (int bus = 0; bus < 3; bus++) Assert.Equal(0u, f.Event(bus, 5, (uint)(0xA0 + bus)));
        Assert.Equal(0u, f.Event(1, 3));
        Assert.Equal(1u, f.Event(1, 1, address: 0x79));
        Assert.Equal(0u, f.Event(0, 5, 0x11));
        Assert.Equal(0u, f.Event(2, 5, 0x22));
        f.Event(0, 3); f.Event(2, 3); f.Event(1, 3);
        Assert.Equal(new[] { "W 0x38 A1", "W 0x38 A0 11", "W 0x38 A2 22", "W 0x79 NACK" }, f.Bus.Log);
    }

    [Fact]
    public void N4_Un_STOP_y_un_reinicio_no_afectan_a_los_otros_Avr()
    {
        var f = new F11BusFixture();
        var chips = Enumerable.Range(0, 3).Select(_ => Unicomp.Core.Avr.AvrChip.Atmega328P(new Avr.TraceHost())).ToArray();
        foreach (var chip in chips) { chip.Twi.TimeOriginNs = 1_000_000; chip.Core.WriteIo(0xBA, 16); chip.Core.WriteIo(0xBC, 0x45); }
        f.Attach(chips.Select(c => c.Twi).ToArray());
        for (int bus = 0; bus < 3; bus++) Assert.Equal(0u, f.Event(bus, 1, address: 8));
        foreach (var chip in chips)
        {
            Assert.Equal(0x60, chip.Core.ReadIo(0xB9) & 0xF8);
            chip.Core.WriteIo(0xBC, 0xC5);
            Assert.False(chip.Twi.Busy);
        }
        f.Event(1, 3);
        Assert.Equal(0xA0, chips[1].Core.ReadIo(0xB9) & 0xF8);
        Assert.Equal(0x60, chips[0].Core.ReadIo(0xB9) & 0xF8);
        Assert.Equal(0x60, chips[2].Core.ReadIo(0xB9) & 0xF8);
        Assert.Equal(0u, f.Event(0, 5, 0x42));
        Assert.Equal(0x42, chips[0].Core.ReadIo(0xBB));
        Assert.Equal(0u, f.Event(2, 0, address: 8));
        Assert.Equal(0xA0, chips[2].Core.ReadIo(0xB9) & 0xF8);
        chips[2].Core.WriteIo(0xBC, 0xC5);
        Assert.Equal(0xA8, chips[2].Core.ReadIo(0xB9) & 0xF8);
        Assert.Equal(0x80, chips[0].Core.ReadIo(0xB9) & 0xF8);
    }

    [Fact]
    public void N3_Rp2040_retirar_PWM_conserva_el_reposo_I2c()
    {
        var f = new F11BusFixture(pico: true);
        var (chip, host) = Rp2040.Rp2040CpuTests.Program([0xE7FE]);
        chip.Pwm.Write(0x28, 1, uint.MaxValue);
        foreach (int pin in new[] { 4, 5 }) chip.Gpio.Write((uint)(pin * 8 + 4), 4, uint.MaxValue);
        foreach (var p in host.Pins) f.Port.ApplyPinState(p.Ns, p.State);
        foreach (var p in host.Pwms) f.Port.ApplyPwm(p.Ns, p.Pwm);
        Assert.Contains(host.Pwms, p => p.Pwm.Active && p.Pwm.Gpio == 4);
        host.Pins.Clear(); host.Pwms.Clear();
        foreach (int pin in new[] { 4, 5 }) chip.Gpio.Write((uint)(pin * 8 + 4), 3, uint.MaxValue);
        foreach (var p in host.Pins) f.Port.ApplyPinState(p.Ns, p.State);
        foreach (var p in host.Pwms) f.Port.ApplyPwm(p.Ns, p.Pwm);
        f.Simulation.Simulator.Step(0.001);
        Assert.True(f.Pins.State(f.Pins.IndexOf(4)).Level);
        Assert.True(f.Pins.State(f.Pins.IndexOf(5)).Level);
        Assert.Equal(0u, f.Event(0, 1));
    }
}
