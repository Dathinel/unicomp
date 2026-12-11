// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Cosim;
using Unicomp.Core.Editor;
using Unicomp.Core.Guides;
using Unicomp.Core.Simulation;
using Unicomp.Core.Warnings;
using Xunit.Abstractions;

namespace Unicomp.Core.Tests.Cosim;

/// <summary>
/// F1.3–F1.5 con el micro falso: la frontera de pines contra el MNA de la estación (ADC interpolado, pull-ups, salidas
/// Thevenin, flancos con sello), el I²C por transacción con su comprobación eléctrica y el KY-024 por flancos.
/// </summary>
public class CosimStationTests(ITestOutputHelper output)
{
    private static ComponentCatalog Catalog => EstacionMeteoTests.Catalog;

    private static PinRef Pin(string text) => GuideStep.ParsePin(text);

    /// <summary>La estación con el módulo AHT20+BMP280 en el bus de Wire (G21/G22) y el ESP32 (U3) con firmware.</summary>
    private static Circuit.Circuit Estacion(double ntc = 12540, bool sensors = true)
    {
        var c = EstacionMeteoTests.Estacion(ntc: ntc);
        if (!sensors) return c;
        c.Components.Add(new ComponentInstance("U4", "AHT20_BMP280"));
        c.Connect(Pin("U3.3V3"), Pin("U4.VDD"));
        c.Connect(Pin("U3.GND"), Pin("U4.GND"));
        c.Connect(Pin("U3.G21"), Pin("U4.SDA"));
        c.Connect(Pin("U3.G22"), Pin("U4.SCL"));
        return c;
    }

    private static (LiveSimulation Live, StationFirmware Firmware, FakeHost Host) Run(Circuit.Circuit circuit, double seconds, ComponentCatalog? catalog = null,
        bool internalPullups = true)
    {
        var firmware = new StationFirmware(internalPullups);
        var host = new FakeHost().With("U3", () => firmware);
        var live = new LiveSimulation(catalog ?? Catalog) { Micros = host };
        live.Set(circuit);
        live.Advance(seconds);
        return (live, firmware, host);
    }

    private static double NtcOhms(double celsius) => 10000 * Math.Exp(3950 * (1 / (celsius + 273.15) - 1 / 298.15));

    [Theory]
    [InlineData(10.0)]
    [InlineData(25.0)]
    [InlineData(60.0)]
    public void El_firmware_lee_la_NTC_con_las_tensiones_del_MNA(double celsius)
    {
        var (live, fw, _) = Run(Estacion(NtcOhms(celsius), sensors: false), 1.05);
        using (live)
        {
            var snap = live.Snapshot!;
            double g32 = (snap.Voltage(Pin("U3.G32"))!.Value - snap.Voltage(Pin("U3.GND"))!.Value) * 1000;
            double g35 = (snap.Voltage(Pin("U3.G35"))!.Value - snap.Voltage(Pin("U3.GND"))!.Value) * 1000;
            float expected = StationFirmware.Temperature(Math.Round(g32), Math.Round(g35) / 0.5);
            output.WriteLine($"{celsius} °C: G32 {g32:0.000} mV (firmware {fw.VT:0.000}), 3V3 {fw.V33:0.0} mV, T firmware {fw.T:0.000} °C, con las tensiones del MNA {expected:0.000} °C");
            Assert.Equal(1, fw.Frames);
            Assert.InRange(fw.VT - g32, -0.6, 0.6);
            Assert.InRange(fw.T - expected, -0.2f, 0.2f);
            Assert.InRange(fw.T - celsius, -1.0f, 1.0f);
            // G35 es 3V3/2: el firmware lo multiplica por 2.
            Assert.InRange(fw.V33, 3290f, 3310f);
            Assert.DoesNotContain(snap.Warnings, w => w.Code.StartsWith("MICRO_CERRADO", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void INPUT_PULLUP_sin_red_lee_1_y_una_salida_se_lee_a_si_misma()
    {
        var reads = new List<(string What, bool Level)>();
        int g4Edges = 0;
        var fw = new LambdaFirmware(start: m =>
        {
            m.SetPin(PinState.Create(4, PinMode.Input, pullUp: true, inputEnabled: true));
            m.SetPin(PinState.Create(5, PinMode.Input, inputEnabled: true));
            m.At(3_000_000, x => reads.Add(("G4 pull-up", x.DigitalRead(4))));
            m.At(3_000_000, x => reads.Add(("G5 al aire", x.DigitalRead(5))));
            m.At(4_000_000, x =>
            {
                x.SetPin(PinState.Create(4, PinMode.GpioOutput, false, inputEnabled: true));
                reads.Add(("G4 tras digitalWrite(4, 0)", x.DigitalRead(4)));
            });
        }, pin: (m, g, l) => { if (g == 4 && m.Now > 4_000_000) g4Edges++; });
        var live = new LiveSimulation(Catalog) { Micros = new FakeHost().With("U3", () => fw) };
        using (live)
        {
            live.Set(Estacion(sensors: false));
            var snap = live.Advance(0.01);
            Assert.Equal([("G4 pull-up", true), ("G5 al aire", false), ("G4 tras digitalWrite(4, 0)", false)], reads);
            Assert.Equal(0, g4Edges);
            Assert.Contains(snap.Warnings, w => w.Code == "MICRO_FRONTERA" && w.Message.Contains("G5 de U3 está al aire", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void Un_LED_en_G2_con_220_ohm_consume_lo_que_da_la_salida_de_33_ohm()
    {
        var c = new Circuit.Circuit();
        c.Components.Add(new ComponentInstance("U3", "ESP32_DevKit_38P"));
        c.Components.Add(new ComponentInstance("R1", "Resistencia_10k", 220));
        c.Components.Add(new ComponentInstance("D1", "LED_5mm_Rojo"));
        c.Connect(Pin("U3.G2"), Pin("R1.1"));
        c.Connect(Pin("R1.2"), Pin("D1.A"));
        c.Connect(Pin("D1.K"), Pin("U3.GND"));
        var fw = new LambdaFirmware(start: m => m.SetPin(PinState.Create(2, PinMode.GpioOutput, true, drive: 2)));
        using var live = new LiveSimulation(Catalog) { Micros = new FakeHost().With("U3", () => fw) };
        live.Set(c);
        double amps = live.Advance(0.005).Current("D1");

        // La misma rama con una fuente de 3,3 V detrás de 33 Ω.
        var reference = new Circuit.Circuit();
        reference.Components.Add(new ComponentInstance("B1", "Bateria_9V_clip", 3.3));
        reference.Components.Add(new ComponentInstance("RO", "Resistencia_10k", 33));
        reference.Components.Add(new ComponentInstance("R1", "Resistencia_10k", 220));
        reference.Components.Add(new ComponentInstance("D1", "LED_5mm_Rojo"));
        reference.Connect(Pin("B1.VCC"), Pin("RO.1"));
        reference.Connect(Pin("RO.2"), Pin("R1.1"));
        reference.Connect(Pin("R1.2"), Pin("D1.A"));
        reference.Connect(Pin("D1.K"), Pin("B1.GND"));
        using var plain = new LiveSimulation(Catalog);
        plain.Set(reference);
        double expected = plain.Advance(0.005).Current("D1");
        output.WriteLine($"LED en G2: {amps * 1000:0.000} mA; con 3,3 V y 33 Ω: {expected * 1000:0.000} mA");
        Assert.True(expected > 0.005);
        Assert.Equal(expected, amps, expected * 0.002);
    }

    [Fact]
    public void Una_salida_Thevenin_cae_segun_su_intensidad()
    {
        var sim = new Simulator(4);
        sim.Add(new VoltageSource(1, 0, new Dc(3.3)));
        var pins = sim.Add(new McuPins(0, 1, 3, [2], [4]));
        sim.Add(new Resistor(2, 0, 1000));
        foreach (int drive in new[] { 0, 3 })
        {
            pins.SetState(0, PinState.Create(4, PinMode.GpioOutput, true, drive: drive));
            sim.Step(1e-4);
            Assert.Equal(3.3 * 1000 / (1000 + McuPins.HighOhms[drive]), sim.Voltage(2), 4);
        }
        pins.SetState(0, PinState.Create(4, PinMode.GpioOutput, true, openDrain: true));
        sim.Step(1e-4);
        Assert.True(sim.Voltage(2) < 0.001);
        pins.SetState(0, PinState.Create(4, PinMode.Input, pullUp: true));
        sim.Step(1e-4);
        Assert.Equal(3.3 * 1000 / (1000 + McuPins.PullOhms), sim.Voltage(2), 5);
        pins.SetState(0, PinState.Create(4, PinMode.PeripheralOutput, true));
        pins.SetPwm(0, 0.25);
        sim.Step(1e-4);
        double ohms = 0.25 * McuPins.HighOhms[2] + 0.75 * McuPins.LowOhms[2];
        Assert.Equal(0.25 * 3.3 * 1000 / (1000 + ohms), sim.Voltage(2), 4);
    }

    [Fact]
    public void I2C_encuentra_los_dos_sensores_y_lee_lo_que_dice_el_estimulo()
    {
        var (live, fw, _) = Run(Estacion(), 2.15);
        using (live)
        {
            Assert.Equal([0x38, 0x77], fw.Found);
            Assert.Equal(25.0f, fw.Tref, 0.01f);
            Assert.Equal(50.0f, fw.HR, 0.01f);
            Assert.Equal(1013.25f, fw.P, 0.01f);
            var bus = live.Bus("U3")!;
            Assert.Contains(bus.Log, l => l.StartsWith("W 0x38 AC 33 00", StringComparison.Ordinal));
            Assert.Contains(bus.Log, l => l.StartsWith("W 0x77 F7 R 0x77 →", StringComparison.Ordinal) || l.StartsWith("R 0x77 →", StringComparison.Ordinal));

            Assert.True(live.SetQuantity("U4", "T", 40));
            Assert.True(live.SetQuantity("U4", "HR", 72.5));
            Assert.True(live.SetQuantity("U4", "P", 905.4));
            Assert.False(live.SetQuantity("U4", "Viento", 3));
            live.Advance(3);
            output.WriteLine($"Tref {fw.Tref} HR {fw.HR} P {fw.P}");
            Assert.Equal(40.0f, fw.Tref, 0.01f);
            Assert.Equal(72.5f, fw.HR, 0.01f);
            Assert.Equal(905.4f, fw.P, 0.01f);
            Assert.Contains("# I2C: 0x38 0x77", live.Serial("U3"), StringComparison.Ordinal);
            Assert.DoesNotContain(live.Snapshot!.Warnings, w => w.Code == "MICRO_BUS");
        }
    }

    [Fact]
    public void El_BMP280_reproduce_el_ejemplo_del_datasheet()
    {
        var bmp = DeviceDescriptors.BuiltIn.Single(d => d.Id == "bmp280");
        var q = new Dictionary<string, double> { ["T"] = 25.08, ["P"] = 100653.27 / 100 };
        var dev = new DescriptorDevice(bmp, "U4", q);
        Assert.Equal(2508, dev.Evaluate("t_100"));
        Assert.InRange(dev.Evaluate("adc_T"), 519_888 - 64, 519_888 + 64);
        // T = 25,08 °C vale para 51 valores de t_fine; con el de la cuenta despejada la presión cae unas cuentas al lado.
        Assert.InRange(dev.Evaluate("adc_P"), 415_148 - 8, 415_148 + 8);
        Assert.InRange(dev.Evaluate("p_q8") / 256, 100653.27 - 0.1, 100653.27 + 0.1);
    }

    [Fact]
    public void El_AHT20_tarda_80_ms_y_su_CRC_es_el_de_la_hoja()
    {
        var aht = DeviceDescriptors.BuiltIn.Single(d => d.Id == "aht20");
        var dev = new DescriptorDevice(aht, "U4", new Dictionary<string, double> { ["T"] = 21.5, ["HR"] = 43.25 });
        foreach (byte b in new byte[] { 0xAC, 0x33, 0x00 }) dev.Write(b, 0.5);
        dev.Stop(0.5);
        dev.Start(read: true, 0.55);
        Assert.Equal(0x80 | 0x18, dev.Read());
        dev.Start(read: true, 0.581);
        var bytes = Enumerable.Range(0, 7).Select(_ => dev.Read()).ToArray();
        Assert.Equal(0x18, bytes[0]);
        Assert.Equal(DescriptorDevice.Crc8(bytes[..6]), bytes[6]);
        uint sRh = (uint)bytes[1] << 12 | (uint)bytes[2] << 4 | (uint)bytes[3] >> 4;
        uint sT = ((uint)bytes[3] & 0x0F) << 16 | (uint)bytes[4] << 8 | bytes[5];
        Assert.Equal(43.25, sRh * 100.0 / 1048576, 3);
        Assert.Equal(21.5, sT * 200.0 / 1048576 - 50, 3);
        // CRC-8 con polinomio 0x31 e inicio 0xFF (CRC-8/NRSC-5): su valor de comprobación de «123456789» es 0xF7.
        Assert.Equal(0xF7, DescriptorDevice.Crc8("123456789"u8.ToArray()));
    }

    [Fact]
    public void Sin_pull_ups_el_bus_da_NACK_y_avisa_la_causa()
    {
        // El módulo sin sus resistencias de 10 kΩ en SDA y SCL.
        var bare = Catalog with
        {
            Components = [.. Catalog.Components.Select(d => d.Id != "AHT20_BMP280" ? d : d with
            {
                Electrical = d.Electrical with { Params = new Dictionary<string, double> { ["iq"] = 0.001, ["pullup"] = 0 } },
            })],
        };
        var (live, fw, _) = Run(Estacion(), 1.05, bare, internalPullups: false);
        using (live)
        {
            Assert.Empty(fw.Found);
            Assert.True(float.IsNaN(fw.P));
            var w = Assert.Single(live.Snapshot!.Warnings, w => w.Code == "MICRO_BUS");
            Assert.Equal(Severity.Error, w.Severity);
            Assert.Contains("falta la resistencia de pull-up de SDA", w.Message, StringComparison.Ordinal);
        }
        // Con los pull-ups internos de 45 kΩ el bus sube, pero despacio: el tiempo de subida da la causa.
        var (live2, fw2, _) = Run(Estacion(), 1.05, bare, internalPullups: true);
        using (live2)
        {
            Assert.Empty(fw2.Found);
            var w = Assert.Single(live2.Snapshot!.Warnings, w => w.Code == "MICRO_BUS");
            output.WriteLine(w.Message);
            Assert.Contains("tiempo de subida de SDA", w.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void El_sensor_sin_alimentacion_no_contesta()
    {
        var c = Estacion(sensors: false);
        c.Components.Add(new ComponentInstance("U4", "AHT20_BMP280"));
        c.Connect(Pin("U3.GND"), Pin("U4.GND"));
        c.Connect(Pin("U3.G21"), Pin("U4.SDA"));
        c.Connect(Pin("U3.G22"), Pin("U4.SCL"));
        var (live, fw, _) = Run(c, 1.05);
        using (live)
        {
            Assert.DoesNotContain(0x38, fw.Found);
            Assert.Contains(live.Snapshot!.Warnings, w => w.Code == "MICRO_BUS" && w.Message.Contains("no tiene alimentación", StringComparison.Ordinal));
        }
    }

    [Theory]
    [InlineData(20.0)]
    [InlineData(150.0)]
    public void El_firmware_mide_el_viento_del_KY024_con_flancos_con_sello(double kmh)
    {
        var c = EstacionMeteoTests.EstacionConKy024(0);
        var (live, fw, _) = Run(c, 0.001);
        using (live)
        {
            live.SetStimulus("KY1", kmh / StationFirmware.VA);
            live.Advance(3.0);
            output.WriteLine($"{kmh} km/h: el firmware mide {fw.V:0.000} km/h ({fw.F:0.0000} Hz)");
            Assert.InRange(fw.V, kmh * 0.99, kmh * 1.01);
        }
    }

    [Fact]
    public void Matar_el_micro_deja_el_montaje_en_rojo_y_la_simulacion_sigue()
    {
        var host = new FakeHost().With("U3", () => new StationFirmware());
        using var live = new LiveSimulation(Catalog) { Micros = host };
        live.Set(Estacion(sensors: false));
        live.Advance(0.05);
        host.Opened.Single().Micro.Kill();
        var snap = live.Advance(0.05);
        var w = Assert.Single(snap.Warnings, w => w.Code == "MICRO_CERRADO");
        Assert.Equal(("U3", Severity.Error), (w.ComponentId, w.Severity));
        Assert.StartsWith("El micro U3 se cerró (código -1)", w.Message, StringComparison.Ordinal);
        Assert.Equal(0.1, snap.Time, 9);
        // Rearmar abre un micro nuevo.
        live.Reset();
        Assert.DoesNotContain(live.Advance(0.01).Warnings, x => x.Code == "MICRO_CERRADO");
        Assert.Equal(2, host.Opened.Count);
    }
}
