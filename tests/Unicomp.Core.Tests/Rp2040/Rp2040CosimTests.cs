// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Cosim;
using Unicomp.Core.Editor;
using Unicomp.Core.Guides;
using Unicomp.Core.Rp2040;
using Xunit.Abstractions;

namespace Unicomp.Core.Tests.Rp2040;

/// <summary>Abre los RP2040 de un montaje en el proceso, cada referencia con su imagen (lo que hace la App con lo compilado).</summary>
internal sealed class Rp2040Host : IMcuHost
{
    private readonly Dictionary<string, string> _images = new(StringComparer.Ordinal);

    public List<Rp2040Mcu> Opened { get; } = [];

    public Rp2040Host With(string reference, string image)
    {
        _images[reference] = image;
        return this;
    }

    public IReadOnlySet<string> Emulated(Circuit.Circuit circuit, ComponentCatalog catalog) =>
        circuit.Components.Where(c => _images.ContainsKey(c.Reference) && catalog.Find(c.DefinitionId) is { } d && McuFamily.IsRp2040(d)).Select(c => c.Reference).ToHashSet();

    public IMcuEngine Open(string reference, ComponentDefinition board)
    {
        var engine = new Rp2040Mcu(reference, new Rp2040McuOptions(_images[reference]) { PicoW = board.Id == "Placa_Pico_W" });
        Opened.Add(engine);
        return engine;
    }
}

/// <summary>
/// La Pico emulada contra el MNA (la frontera de F1 con la familia RP2040): el LED de Blink en GP15, el divisor de AnalogReadSerial en
/// GP26 por el USB del monitor, el AHT20 de descriptor por Wire en GP4/GP5 y el REPL de MicroPython por la UART 0 del monitor.
/// </summary>
public sealed class Rp2040CosimTests(ITestOutputHelper output)
{
    private static PinRef Pin(string text) => GuideStep.ParsePin(text);

    /// <summary>El catálogo de las pruebas con las placas de F10 (Datos\catalogo-f10.json).</summary>
    public static readonly Lazy<ComponentCatalog> Catalog = new(() =>
    {
        var basic = CatalogJson.ReadFile(Path.Combine(AppContext.BaseDirectory, "Datos", "catalogo.json"));
        var extra = CatalogJson.ReadFile(Path.Combine(AppContext.BaseDirectory, "Datos", "catalogo-f10.json"));
        var ids = extra.Components.Select(c => c.Id).ToHashSet();
        return basic with { Components = [.. basic.Components.Where(c => !ids.Contains(c.Id)), .. extra.Components] };
    });

    private static Circuit.Circuit Pico(params (string Reference, string Id, double? Value)[] parts)
    {
        var c = new Circuit.Circuit();
        c.Components.Add(new ComponentInstance("U1", "Placa_Pico"));
        foreach (var (r, id, v) in parts) c.Components.Add(new ComponentInstance(r, id, v));
        return c;
    }

    [Fact]
    public void Las_placas_Pico_son_de_la_familia_RP2040_con_sus_pines()
    {
        foreach (string id in new[] { "Placa_Pico", "Placa_Pico_W" })
        {
            var board = Catalog.Value.Get(id);
            Assert.Same(McuFamily.Rp2040, McuFamily.Of(board));
            var boundary = McuFamily.Rp2040.Boundary(board);
            // GP0–GP22 y GP26–GP28: GP23, GP24, GP25 y GP29 son internos de la placa.
            Assert.Equal(26, boundary.Count);
            Assert.Contains(boundary, b => b.Pin.Name == "GP26" && b.Gpio == 26);
            Assert.DoesNotContain(boundary, b => b.Gpio == 25);
            Assert.Equal("rp2040", board.Electrical.Mcu!.Engine!.Kind);
            Assert.Equal(26, board.Electrical.Mcu.Number("GP26"));
            Assert.NotNull(board.Electrical.Mcu.AdcUnit(26));
        }
        Assert.Equal("GP25", Catalog.Value.Get("Placa_Pico").Electrical.Mcu!.BuiltinLed);
        Assert.Equal(3, McuFamily.Rp2040.Uarts);
        Assert.True(McuFamily.Rp2040.NativeUsb);
    }

    [Fact]
    public void El_panel_Perifericos_tiene_el_mapa_del_RP2040()
    {
        var map = Unicomp.Core.Debug.PeripheralMap.For(McuFamily.Rp2040);
        Assert.Equal("rp2040", map.Chip);
        var sio = map.Peripherals.Single(p => p.Name == "SIO");
        Assert.Contains(sio.Registers, r => r.Name == "GPIO_OUT" && r.Readable && r.Addr == 0xD0000010);
        Assert.Contains(sio.Registers, r => r.Name == "FIFO_RD" && !r.Readable);
        Assert.Contains(map.Peripherals.Single(p => p.Name == "UART1").Registers, r => r.Name == "UARTDR" && !r.Readable && r.Addr == 0x40038000);
        Assert.Contains(map.Peripherals.Single(p => p.Name == "PIO1").Registers, r => r.Name == "CTRL" && r.Addr == 0x50300000);
    }

    public const string BlinkGp15 = """
        void setup() { pinMode(15, OUTPUT); }
        void loop() { digitalWrite(15, HIGH); delay(1000); digitalWrite(15, LOW); delay(1000); }
        """;

    [ArduinoPicoFact]
    public void Blink_enciende_el_LED_de_GP15_cada_segundo_en_el_MNA()
    {
        var c = Pico(("R1", "Resistencia_10k", 220), ("D1", "LED_5mm_Rojo", null));
        c.Connect(Pin("U1.GP15"), Pin("R1.1"));
        c.Connect(Pin("R1.2"), Pin("D1.A"));
        c.Connect(Pin("D1.K"), Pin("U1.GND"));
        var host = new Rp2040Host().With("U1", Rp2040Bench.Uf2("BlinkGp15", BlinkGp15));
        using var live = new LiveSimulation(Catalog.Value) { Micros = host };
        live.Set(c);
        var edges = new List<(double T, bool On)>();
        bool? last = null;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        double current = 0;
        while ((live.Snapshot?.Time ?? 0) < 4.3)
        {
            var snap = live.Advance(0.002);
            double i = snap.Current("D1");
            bool on = i > 0.002;
            if (on) current = i;
            if (on != last) edges.Add((snap.Time, on));
            last = on;
        }
        output.WriteLine($"4,3 s simulados en {clock.Elapsed.TotalSeconds:0.00} s de pared; flancos: {string.Join(", ", edges.Select(e => e.T.ToString("0.000", CultureInfo.InvariantCulture)))}; {current * 1000:0.0} mA");
        Assert.Null(host.Opened[0].Fault);
        var ons = edges.Where(e => e.On).Select(e => e.T).ToList();
        Assert.True(ons.Count >= 2, $"{ons.Count} encendidos");
        Assert.InRange(ons[1] - ons[0], 1.995, 2.005);
        // 3,3 V − ~1,9 V del LED rojo sobre 220 Ω más la salida de 4 mA del pad: unos 5–6 mA.
        Assert.InRange(current, 0.003, 0.008);
    }

    [ArduinoPicoFact]
    public void AnalogReadSerial_lee_el_divisor_de_GP26_y_lo_saca_por_el_USB()
    {
        var c = Pico(("R1", "Resistencia_10k", 10_000), ("R2", "Resistencia_10k", 10_000));
        c.Connect(Pin("U1.3V3"), Pin("R1.1"));
        c.Connect(Pin("R1.2"), Pin("U1.GP26"));
        c.Connect(Pin("U1.GP26"), Pin("R2.1"));
        c.Connect(Pin("R2.2"), Pin("U1.GND"));
        var host = new Rp2040Host().With("U1", Rp2040Bench.Uf2("AnalogReadSerial", Rp2040SketchTests.AnalogReadSerial));
        using var live = new LiveSimulation(Catalog.Value) { Micros = host };
        live.Set(c);
        var snap = live.Advance(1.5);
        string serial = live.Serial("U1");
        var lines = serial.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        output.WriteLine(string.Join(" ", lines.Take(15)));
        double v = snap.Voltage(Pin("U1.GP26"))!.Value - snap.Voltage(Pin("U1.GND"))!.Value;
        int expected = (int)Math.Round(v / 3.3 * 4096) >> 2;
        Assert.Null(host.Opened[0].Fault);
        Assert.True(lines.Length >= 8, $"{lines.Length} líneas: «{serial}»");
        Assert.All(lines.Skip(1).SkipLast(1), l => Assert.InRange(int.Parse(l, CultureInfo.InvariantCulture), expected - 1, expected + 1));
    }

    [ArduinoPicoFact]
    public void Wire_lee_el_AHT20_por_GP4_y_GP5_sin_avisos()
    {
        var c = Pico(("U2", "AHT20_BMP280", null));
        c.Connect(Pin("U1.3V3"), Pin("U2.VDD"));
        c.Connect(Pin("U1.GND"), Pin("U2.GND"));
        c.Connect(Pin("U2.SDA"), Pin("U1.GP4"));
        c.Connect(Pin("U2.SCL"), Pin("U1.GP5"));
        var host = new Rp2040Host().With("U1", Rp2040Bench.Uf2("WireAht20", Rp2040SketchTests.WireAht20));
        using var live = new LiveSimulation(Catalog.Value) { Micros = host };
        live.Set(c);
        live.Advance(0.05);
        Assert.True(live.SetQuantity("U2", "T", 31.25));
        Assert.True(live.SetQuantity("U2", "HR", 62.5));
        var snap = live.Advance(1.2);
        string serial = live.Serial("U1");
        output.WriteLine(serial);
        Assert.Null(host.Opened[0].Fault);
        Assert.Empty(snap.Warnings.Select(w => w.Message));
        Assert.Contains("62.50 31.25", serial, StringComparison.Ordinal);
    }

    [MicroPythonPicoFact]
    public void El_REPL_de_MicroPython_contesta_por_el_monitor_y_Pin_25_enciende_el_LED()
    {
        var host = new Rp2040Host().With("U1", Rp2040Bench.MicroPython!);
        using var live = new LiveSimulation(Catalog.Value) { Micros = host };
        live.Set(Pico());
        live.Advance(0.5);
        Assert.True(live.SendSerial("U1", "\r\nprint(1+1)\r\n"u8.ToArray()));
        live.Advance(0.3);
        Assert.True(live.SendSerial("U1", "import machine; machine.Pin(25, machine.Pin.OUT).value(1)\r\n"u8.ToArray()));
        live.Advance(0.3);
        string serial = live.Serial("U1");
        output.WriteLine(serial);
        Assert.Contains("print(1+1)\r\n2\r\n>>> ", serial, StringComparison.Ordinal);
        Assert.True((host.Opened[0].Chip.Gpio.PadOut >> 25 & 1) != 0 && (host.Opened[0].Chip.Gpio.PadOe >> 25 & 1) != 0, "GP25 no salió alto");
    }

    [ArduinoPicoFact]
    public void Un_DS18B20_se_lee_por_OneWire_en_GP22()
    {
        const string sketch = """
            #include <OneWire.h>
            #include <DallasTemperature.h>
            OneWire ow(22);
            DallasTemperature ds(&ow);
            void setup() { Serial.begin(115200); ds.begin(); }
            void loop() { ds.requestTemperatures(); Serial.println(ds.getTempCByIndex(0), 4); delay(100); }
            """;
        var basic = Catalog.Value;
        var f4 = CatalogJson.ReadFile(Path.Combine(AppContext.BaseDirectory, "Datos", "catalogo-f4.json"));
        var ids = f4.Components.Select(x => x.Id).ToHashSet();
        var catalog = basic with { Components = [.. basic.Components.Where(x => !ids.Contains(x.Id)), .. f4.Components] };
        var c = Pico(("U2", "DS18B20", null), ("R1", "Resistencia_10k", 4_700));
        c.Connect(Pin("U1.3V3"), Pin("U2.VDD"));
        c.Connect(Pin("U1.GND"), Pin("U2.GND"));
        c.Connect(Pin("U1.GP22"), Pin("U2.DQ"));
        c.Connect(Pin("U1.3V3"), Pin("R1.1"));
        c.Connect(Pin("R1.2"), Pin("U1.GP22"));
        var host = new Rp2040Host().With("U1", Rp2040Bench.Uf2("Ds18b20", sketch));
        using var live = new LiveSimulation(catalog) { Micros = host };
        live.Set(c);
        var snap = live.Advance(2.0);
        string serial = live.Serial("U1");
        output.WriteLine($"llamadas {host.Opened[0].Counters.Calls}; avisos: {string.Join(" | ", snap.Warnings.Select(w => w.Message))}");
        output.WriteLine(serial);
        var lines = serial.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.Contains(lines, l => double.TryParse(l, NumberStyles.Float, CultureInfo.InvariantCulture, out double t) && Math.Abs(t - 25) < 0.1);
    }
}
