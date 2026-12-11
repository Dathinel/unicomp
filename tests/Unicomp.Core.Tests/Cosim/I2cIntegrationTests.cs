// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Circuit;
using Unicomp.Core.Cosim;
using Unicomp.Core.Sync;
using Unicomp.Core.Tests.Rp2040;

namespace Unicomp.Core.Tests.Cosim;

public sealed class I2cIntegrationTests
{
    private sealed class Target(int sda, int scl) : II2cTarget
    {
        public ulong TimeOriginNs { get; set; }
        public ulong Stamp { get; private set; }
        public ulong? AddressStamp { get; private set; }
        public bool Pending { get; set; }
        public bool Busy { get; set; }
        public int Stops { get; private set; }
        public List<byte> Bytes { get; } = [];
        public int SdaGpio => sda;
        public int SclGpio => scl;
        public void At(ulong worldNs) => Stamp = worldNs;
        public bool Answers(int address, bool read) => address == 8;
        public int PollAddress(int address, bool read) => Pending ? -1 : Answers(address, read) ? 0 : 1;
        public bool Address(int address, bool read) { AddressStamp = Stamp; return Answers(address, read); }
        public int Write(byte value, bool force = false) { Bytes.Add(value); return 0; }
        public int Read(bool masterAck, bool force = false) => Busy && !force ? -1 : 0x5A;
        public void StopCondition() => Stops++;
    }

    private static (I2cBus Bus, Target First, Target Second) Setup()
    {
        var c = new Circuit.Circuit();
        c.Components.Add(new ComponentInstance("U1", "Placa_Pico"));
        foreach (int pin in new[] { 4, 5, 26, 27 })
        {
            string r = $"R{pin}";
            c.Components.Add(new ComponentInstance(r, "Resistencia_10k", 4_700));
            c.Connect(new PinRef(r, "1"), new PinRef("U1", "3V3"));
            c.Connect(new PinRef(r, "2"), new PinRef("U1", $"GP{pin}"));
        }
        var catalog = Rp2040CosimTests.Catalog.Value;
        var sim = CircuitAnalysis.Simulation(c, catalog, new HashSet<string> { "U1" });
        sim.Simulator.Step(1e-4);
        var first = new Target(4, 5);
        var second = new Target(26, 27);
        var bus = new I2cBus(sim, c, catalog, "U1") { MasterWaits = true };
        int Node(string pin) => sim.Nodes.Node(new PinRef("U1", pin));
        bus.Micros = () => new[] { first, second }.Select(t =>
            ("U1", Node($"GP{t.SdaGpio}"), Node($"GP{t.SclGpio}"), Node("3V3"), Node("GND"), 3.0, (II2cTarget)t));
        return (bus, first, second);
    }

    private static uint Event(I2cBus bus, int index, int kind, uint data = 0, ulong at = 100_000, int address = 8) =>
        bus.Event(at, (uint)index | (uint)address << 8 | (uint)kind << 16, data);

    private static uint Pins(int sda, int scl) => (uint)(sda + 1) | (uint)(scl + 1) << 8;

    [Fact]
    public void Dos_buses_con_la_misma_direccion_conservan_destino_STOP_y_log()
    {
        var (bus, first, second) = Setup();
        Assert.Equal(0u, Event(bus, 0, 1, Pins(4, 5)));
        Assert.Equal(0u, Event(bus, 1, 1, Pins(26, 27)));
        Assert.Equal(0u, Event(bus, 0, 5, 0x42));
        Assert.Equal(0u, Event(bus, 1, 5, 0x71));
        Assert.Equal(0u, Event(bus, 0, 3));
        Assert.Equal(0, second.Stops);
        Assert.Equal(0u, Event(bus, 1, 5, 0x72));
        Assert.Equal(0u, Event(bus, 1, 3));
        Assert.Equal(new byte[] { 0x42 }, first.Bytes);
        Assert.Equal(new byte[] { 0x71, 0x72 }, second.Bytes);
        Assert.Equal(1, first.Stops);
        Assert.Equal(1, second.Stops);
        Assert.Equal(new[] { "W 0x08 42", "W 0x08 71 72" }, bus.Log);
        Assert.Empty(bus.Warnings);
    }

    [Fact]
    public void Direccion_pendiente_conserva_sello_y_pines_aunque_el_otro_bus_termine()
    {
        var (bus, first, second) = Setup();
        first.Pending = true;
        Assert.Equal(I2cBus.StretchWrite, Event(bus, 0, 1, Pins(4, 5), at: 800_000));
        Assert.Equal(0u, Event(bus, 1, 1, Pins(26, 27), at: 900_000));
        Assert.Equal(0u, Event(bus, 1, 3));
        first.Pending = false;
        Assert.Equal(0u, Event(bus, 0, 1, Pins(4, 5), at: 1_000_000));
        Assert.Equal(800_000ul, first.AddressStamp);
        Assert.Equal(900_000ul, second.AddressStamp);
        Assert.Equal(0, first.Stops);
        Assert.Empty(bus.Warnings);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SCL_y_NACK_de_un_bus_no_detienen_ni_borran_el_otro(bool nack)
    {
        var (bus, first, second) = Setup();
        Assert.Equal(0u, Event(bus, 0, 1, Pins(4, 5)));
        Assert.Equal(nack ? 1u : 0u, Event(bus, 1, 1, Pins(26, 27), address: nack ? 9 : 8));
        second.Busy = true;
        Assert.Equal(nack ? 1u : I2cBus.StretchWrite, Event(bus, 1, 5, 0x71));
        Assert.Equal(0u, Event(bus, 0, 5, 0x42));
        Assert.Equal(new byte[] { 0x42 }, first.Bytes);
        Assert.Empty(second.Bytes);
        Assert.Equal(0u, Event(bus, 1, 3));
        Assert.Equal(0u, Event(bus, 0, 5, 0x43));
    }

    [Fact]
    public void Capacidad_negociada_tarde_habilita_espera_y_conserva_modulo_anterior()
    {
        var (bus, first, _) = Setup();
        bool capable = false;
        bus.MasterWaits = false;
        bus.MasterCanWait = () => capable;
        Assert.Equal(0u, Event(bus, 0, 0, Pins(4, 5)));
        first.Busy = true;
        Assert.Equal(0x5Au, Event(bus, 0, 6));
        capable = true;
        Assert.Equal(I2cBus.StretchRead, Event(bus, 0, 6));
        first.Busy = false;
        Assert.Equal(0x5Au, Event(bus, 0, 6));
    }
}
