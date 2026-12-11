// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Diagnostics;
using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Cosim;
using Unicomp.Core.Devices;
using Unicomp.Core.Devices.Wasm;
using Unicomp.Core.Editor;
using Unicomp.Core.Guides;
using Unicomp.Core.Sync;
using Unicomp.Core.Tests.Cosim;

namespace Unicomp.Core.Tests.Devices;

/// <summary>
/// El banco de modelos de una simulación (§4.2): crea los modelos del registro, pone sus salidas en el MNA, les da flancos
/// y agenda, y aísla al que falla. Cada prueba usa su propia pieza clonada para no cruzarse con las demás.
/// </summary>
public class DeviceBankTests
{
    private static ComponentCatalog Catalog => EstacionMeteoTests.Catalog;

    private static PinRef Pin(string text) => GuideStep.ParsePin(text);

    /// <summary>El catálogo con una copia del módulo AHT20+BMP280 con otro id (sin sus descriptores).</summary>
    private static ComponentCatalog WithClone(string id) =>
        Catalog with { Components = [.. Catalog.Components, Catalog.Get("AHT20_BMP280") with { Id = id }] };

    /// <summary>Un modelo en C# de prueba: una salida que invierte su entrada (como un 74HC14) y dos avisos agendados al revés.</summary>
    private sealed class Follower : IDeviceModel
    {
        private IDeviceHost? _host;

        public DeviceInfo Info { get; } = new("seguidor", "Seguidor", 1, DeviceLevel.CSharp,
            [new("VDD", DevicePinRole.Power), new("GND", DevicePinRole.Ground), new("IN", DevicePinRole.Input, "SDA"), new("OUT", DevicePinRole.Output, "SCL")]);

        public List<PinEvent> Edges { get; } = [];

        public List<(int Tag, double Time)> Timers { get; } = [];

        public void Attach(IDeviceHost host)
        {
            _host = host;
            host.Schedule(2e-3, 2);
            host.Schedule(1e-3, 1);
        }

        public void OnPin(PinEvent e)
        {
            Edges.Add(e);
            _host!.SetPin("OUT", !e.Level);
        }

        public void OnTimer(int tag, double time) => Timers.Add((tag, time));
    }

    private sealed class Thrower : IDeviceModel
    {
        public DeviceInfo Info { get; } = new("roto", "Roto", 1, DeviceLevel.CSharp, [new("VDD", DevicePinRole.Power), new("GND", DevicePinRole.Ground)]);

        public void Attach(IDeviceHost host) => host.Schedule(1e-4, 0);

        public void OnTimer(int tag, double time) => throw new InvalidOperationException("división del modelo por cero");
    }

    [Fact]
    public void Las_salidas_entradas_y_agenda_de_un_modelo_van_por_el_MNA()
    {
        const string id = "Prueba_Seguidor";
        Follower? model = null;
        DeviceRegistry.Register([new DeviceFactory("seguidor", DeviceLevel.CSharp, id, _ => model = new Follower(), "prueba-seguidor")]);
        try
        {
            var c = new Circuit.Circuit();
            c.Components.Add(new ComponentInstance("V1", "Bateria_9V_clip"));
            c.Components.Add(new ComponentInstance("U1", id));
            c.Components.Add(new ComponentInstance("R1", "Resistencia_10k", 10_000));
            c.Connect(Pin("V1.VCC"), Pin("U1.VDD"));
            c.Connect(Pin("V1.GND"), Pin("U1.GND"));
            // SDA (la entrada IN) queda a media tensión entre el pull-up de 10 kΩ del módulo y R1 a GND; sin R1 sube a VDD.
            c.Connect(Pin("U1.SDA"), Pin("R1.1"));
            c.Connect(Pin("R1.2"), Pin("V1.GND"));
            var catalog = WithClone(id);
            var sim = CircuitAnalysis.Simulation(c, catalog);
            Assert.Empty(sim.Devices.Failures);
            Assert.NotNull(model);
            var entry = Assert.Single(sim.Devices.For("U1"));
            int sda = sim.Nodes.Node(Pin("U1.SDA")), scl = sim.Nodes.Node(Pin("U1.SCL"));
            for (int i = 0; i < 30; i++) { sim.Simulator.Step(1e-4); sim.Devices.Advance(sim.Simulator.Time); }
            Assert.Equal([(1, 1e-3), (2, 2e-3)], model.Timers.Select(t => (t.Tag, Math.Round(t.Time, 9))).ToList());
            Assert.Empty(model.Edges);
            // La salida empieza al aire: SCL queda en el pull-up del módulo.
            Assert.InRange(sim.Simulator.Voltage(scl), 8.9, 9.01);

            ((Unicomp.Core.Simulation.Resistor)sim.Elements["R1"]).Ohms = 1e9;
            for (int i = 0; i < 3; i++) { sim.Simulator.Step(1e-4); sim.Devices.Advance(sim.Simulator.Time); }
            var edge = Assert.Single(model.Edges);
            Assert.True(edge.Level);
            Assert.Equal("IN", edge.Pin);
            Assert.True(sim.Simulator.Voltage(sda) > 8.9);
            // El modelo pone su salida baja (50 Ω a GND contra el pull-up de 10 kΩ).
            sim.Simulator.Step(1e-4);
            Assert.InRange(sim.Simulator.Voltage(scl), 0, 0.1);
            Assert.False(((DevicePinDriver)sim.Simulator.Elements.Single(e => e is DevicePinDriver)).Level(0));
        }
        finally
        {
            DeviceRegistry.Unregister("prueba-seguidor");
        }
    }

    [Fact]
    public void Un_modelo_que_lanza_queda_en_rojo_y_el_resto_sigue()
    {
        const string id = "Prueba_Roto";
        DeviceRegistry.Register([new DeviceFactory("roto", DeviceLevel.CSharp, id, _ => new Thrower(), "prueba-roto")]);
        try
        {
            var c = new Circuit.Circuit();
            c.Components.Add(new ComponentInstance("U1", id));
            var sim = CircuitAnalysis.Simulation(c, WithClone(id));
            var entry = Assert.Single(sim.Devices.Entries);
            sim.Simulator.Step(1e-3);
            sim.Devices.Advance(sim.Simulator.Time);
            Assert.Contains("división del modelo por cero", entry.Fault, StringComparison.Ordinal);
            Assert.Contains("U1", entry.Fault, StringComparison.Ordinal);
        }
        finally
        {
            DeviceRegistry.Unregister("prueba-roto");
        }
    }

    [Fact]
    public void Un_id_repetido_para_la_misma_pieza_no_pisa_al_oficial()
    {
        var bmp = DeviceDescriptors.BuiltIn.Single(d => d.Id == "bmp280");
        Assert.Throws<InvalidDataException>(() => DeviceRegistry.Register(DeviceRegistry.DescriptorFactories(bmp)));
        Assert.Equal(["aht20", "bmp280"], DeviceRegistry.For("AHT20_BMP280").Select(f => f.Id));
    }

    [Fact]
    public void La_estacion_tiene_sus_dos_sensores_en_el_banco_con_registros_y_transacciones()
    {
        var c = EstacionMeteoTests.Estacion();
        c.Components.Add(new ComponentInstance("U4", "AHT20_BMP280"));
        c.Connect(Pin("U3.3V3"), Pin("U4.VDD"));
        c.Connect(Pin("U3.GND"), Pin("U4.GND"));
        c.Connect(Pin("U3.G21"), Pin("U4.SDA"));
        c.Connect(Pin("U3.G22"), Pin("U4.SCL"));
        var firmware = new StationFirmware();
        using var live = new LiveSimulation(Catalog) { Micros = new FakeHost().With("U3", () => firmware) };
        live.Set(c);
        live.Advance(1.2);
        var devices = live.Inspect("U4");
        Assert.Equal(["aht20", "bmp280"], devices.Select(d => d.Info.Id));
        var bmp = devices[1];
        Assert.Equal(DeviceLevel.Descriptor, bmp.Info.Level);
        var ctrl = Assert.Single(bmp.Registers, r => r.Name == "ctrl_meas");
        Assert.Equal(0xF4, ctrl.Address);
        Assert.Equal(["osrs_t", "osrs_p", "mode"], ctrl.Fields.Select(f => f.Name));
        Assert.Equal(0x58ul, Assert.Single(bmp.Registers, r => r.Name == "id").Value);
        Assert.Contains(bmp.Transactions, t => t.Bus == "I²C" && t.Text.StartsWith("W 0x77 F4", StringComparison.Ordinal) && t.Time > 1e-3);
        Assert.Contains(devices[0].Transactions, t => t.Text.StartsWith("W 0x38 AC 33 00", StringComparison.Ordinal));
        Assert.Equal(["T", "P"], bmp.Quantities.Select(q => q.Quantity.Name));
        Assert.True(live.SetQuantity("U4", "T", 31));
        Assert.Equal(31, live.Inspect("U4")[0].Quantities[0].Value);
    }

    /// <summary>
    /// Determinismo (§2.4.2) con el MNA disperso: la estación con el micro falso y el I²C (que mide el pull-up con el óhmetro en
    /// cada inicio) da las mismas tensiones, bit a bit, avanzada en tramos de tamaños distintos.
    /// </summary>
    [Fact]
    public void La_estacion_con_I2C_da_lo_mismo_bit_a_bit_con_tramos_distintos()
    {
        long[] Run(int seed)
        {
            var c = EstacionMeteoTests.Estacion();
            c.Components.Add(new ComponentInstance("U4", "AHT20_BMP280"));
            c.Connect(Pin("U3.3V3"), Pin("U4.VDD"));
            c.Connect(Pin("U3.GND"), Pin("U4.GND"));
            c.Connect(Pin("U3.G21"), Pin("U4.SDA"));
            c.Connect(Pin("U3.G22"), Pin("U4.SCL"));
            var firmware = new StationFirmware();
            using var live = new LiveSimulation(Catalog) { Micros = new FakeHost().With("U3", () => firmware) };
            live.Set(c);
            var random = new Random(seed);
            int left = 13_000;
            while (left > 0)
            {
                int steps = Math.Min(left, seed == 0 ? 500 : random.Next(1, 300));
                live.Advance(steps * LiveSimulation.StepSeconds);
                left -= steps;
            }
            var snap = live.Snapshot!;
            return [.. c.Components.SelectMany(x => Catalog.Get(x.DefinitionId).Pins.Select(p => new PinRef(x.Reference, p.Name)))
                .Select(p => BitConverter.DoubleToInt64Bits(snap.Voltage(p) ?? 0))];
        }
        var first = Run(0);
        Assert.Equal(first, Run(1));
        Assert.Equal(first, Run(2));
    }

    [WasmFact]
    public void Un_dispositivo_Wasm_con_un_bucle_sin_fin_no_cuelga_la_estacion()
    {
        const string id = "Prueba_Bucle";
        var d = DeviceDescriptors.Parse(WasmDeviceTests.BusOnly(id));
        byte[] wasm = WasmDevice.FromWat(WasmDeviceTests.Bucle);
        DeviceRegistry.Register([new DeviceFactory("bucle", DeviceLevel.Wasm, id, _ => new WasmDevice(d, d.Catalog[0], wasm), "prueba-bucle")]);
        try
        {
            var c = EstacionMeteoTests.Estacion();
            c.Components.Add(new ComponentInstance("U4", "AHT20_BMP280"));
            c.Components.Add(new ComponentInstance("U5", id));
            foreach (string u in new[] { "U4", "U5" })
            {
                c.Connect(Pin("U3.3V3"), Pin($"{u}.VDD"));
                c.Connect(Pin("U3.GND"), Pin($"{u}.GND"));
                c.Connect(Pin("U3.G21"), Pin($"{u}.SDA"));
                c.Connect(Pin("U3.G22"), Pin($"{u}.SCL"));
            }
            var firmware = new StationFirmware();
            using var live = new LiveSimulation(WithClone(id)) { Micros = new FakeHost().With("U3", () => firmware) };
            live.Set(c);
            var clock = Stopwatch.StartNew();
            var snap = live.Advance(1.2);
            clock.Stop();
            // El escaneo llega a 0x40, el módulo se queda sin combustible y contesta NACK; los sensores de verdad siguen.
            Assert.Equal([0x38, 0x77], firmware.Found);
            Assert.Equal(25.0f, firmware.Tref, 0.01f);
            Assert.Contains(snap.Warnings, w => w.Code == "MICRO_BUS" && w.Message.Contains("sin combustible", StringComparison.Ordinal));
            var u5 = Assert.Single(live.Inspect("U5"));
            Assert.Contains("sin combustible", u5.Fault, StringComparison.Ordinal);
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(60), $"tardó {clock.Elapsed}");
        }
        finally
        {
            DeviceRegistry.Unregister("prueba-bucle");
        }
    }
}
