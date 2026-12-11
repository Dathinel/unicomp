// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using Unicomp.Core.Avr;
using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Cosim;
using Unicomp.Core.Editor;
using Unicomp.Core.Guides;
using Xunit.Abstractions;

namespace Unicomp.Core.Tests.Avr;

/// <summary>Abre los AVR de un montaje en el proceso, cada referencia con su HEX (lo que hace la App con lo compilado).</summary>
internal sealed class AvrHost : IMcuHost
{
    private readonly Dictionary<string, (string Hex, string Chip)> _hex = new(StringComparer.Ordinal);

    public List<AvrMcu> Opened { get; } = [];

    public AvrHost With(string reference, string hexText, string chip = "atmega328p")
    {
        string file = Path.Combine(Path.GetTempPath(), "unicomp-pruebas", "avr", $"{reference}-{Guid.NewGuid():N}.hex");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, hexText);
        _hex[reference] = (file, chip);
        return this;
    }

    public IReadOnlySet<string> Emulated(Circuit.Circuit circuit, ComponentCatalog catalog) =>
        circuit.Components.Where(c => _hex.ContainsKey(c.Reference) && catalog.Find(c.DefinitionId) is { } d && McuFamily.IsAvr(d)).Select(c => c.Reference).ToHashSet();

    public IMcuEngine Open(string reference, ComponentDefinition board)
    {
        var engine = new AvrMcu(reference, new AvrMcuOptions(_hex[reference].Hex) { Chip = _hex[reference].Chip });
        Opened.Add(engine);
        return engine;
    }
}

/// <summary>
/// Los ejemplos de Arduino en un Uno emulado contra el MNA (la frontera de F1 con la familia AVR): el LED de Blink, el potenciómetro de
/// AnalogReadSerial, el pulso del servo de Sweep y el AHT20 por Wire. Los valores esperados salen de los tiempos y registros calculados.
/// </summary>
public sealed class AvrCosimTests(ITestOutputHelper output)
{
    private static PinRef Pin(string text) => GuideStep.ParsePin(text);

    /// <summary>El catálogo de las pruebas con las placas de F9 (Datos\catalogo-f9.json).</summary>
    public static readonly Lazy<ComponentCatalog> Catalog = new(() =>
    {
        var basic = CatalogJson.ReadFile(Path.Combine(AppContext.BaseDirectory, "Datos", "catalogo.json"));
        var extra = CatalogJson.ReadFile(Path.Combine(AppContext.BaseDirectory, "Datos", "catalogo-f9.json"));
        var ids = extra.Components.Select(c => c.Id).ToHashSet();
        return basic with { Components = [.. basic.Components.Where(c => !ids.Contains(c.Id)), .. extra.Components] };
    });

    private static Circuit.Circuit Uno(params (string Reference, string Id, double? Value)[] parts)
    {
        var c = new Circuit.Circuit();
        c.Components.Add(new ComponentInstance("U1", "Placa_Uno_R3"));
        foreach (var (r, id, v) in parts) c.Components.Add(new ComponentInstance(r, id, v));
        return c;
    }

    [Fact]
    public void Las_placas_del_catalogo_son_de_la_familia_AVR_con_sus_pines()
    {
        foreach (string id in new[] { "Placa_Uno_R3", "Placa_Nano" })
        {
            var board = Catalog.Value.Get(id);
            Assert.Same(McuFamily.Avr, McuFamily.Of(board));
            var boundary = McuFamily.Avr.Boundary(board);
            Assert.Equal(id == "Placa_Nano" ? 22 : 20, boundary.Count);
            Assert.Contains(boundary, b => b.Pin.Name == "D13" && b.Gpio == 13);
            Assert.Contains(boundary, b => b.Pin.Name == "A0" && b.Gpio == 14);
            Assert.Equal("avr", board.Electrical.Mcu!.Engine!.Kind);
        }
        Assert.NotNull(Catalog.Value.Get("Placa_Nano").Footprint);
    }

    [AvrFact]
    public void Blink_enciende_el_LED_de_D13_cada_segundo_en_el_MNA()
    {
        var c = Uno(("R1", "Resistencia_10k", 220), ("D1", "LED_5mm_Rojo", null));
        c.Connect(Pin("U1.D13"), Pin("R1.1"));
        c.Connect(Pin("R1.2"), Pin("D1.A"));
        c.Connect(Pin("D1.K"), Pin("U1.GND"));
        var host = new AvrHost().With("U1", AvrBench.Hex("Blink", AvrSketchTests.Blink));
        using var live = new LiveSimulation(Catalog.Value) { Micros = host };
        live.Set(c);
        var edges = new List<(double T, bool On)>();
        bool? last = null;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while ((live.Snapshot?.Time ?? 0) < 3.3)
        {
            var snap = live.Advance(0.002);
            bool on = snap.Current("D1") > 0.005;
            if (on != last) edges.Add((snap.Time, on));
            last = on;
        }
        output.WriteLine($"3,3 s simulados en {clock.Elapsed.TotalSeconds:0.00} s de pared; flancos: {string.Join(", ", edges.Select(e => e.T.ToString("0.000", CultureInfo.InvariantCulture)))}");
        Assert.Null(host.Opened[0].Fault);
        var ons = edges.Where(e => e.On).Select(e => e.T).ToList();
        Assert.True(ons.Count >= 2, "el LED no se encendió dos veces");
        // Un encendido cada 2 s (1 s encendido, 1 s apagado), medido a la resolución del muestreo (2 ms) más el cuanto.
        Assert.InRange(ons[1] - ons[0], 1.995, 2.005);
        double current = live.Snapshot!.Current("D1");
        Assert.True(current is 0 or > 0.01 and < 0.02, $"corriente del LED {current * 1000:0.0} mA");
    }

    public const string AnalogReadSerial = """
        void setup() { Serial.begin(9600); }
        void loop() {
          int sensorValue = analogRead(A0);
          Serial.println(sensorValue);
          delay(1);
        }
        """;

    [AvrFact]
    public void AnalogReadSerial_imprime_lo_que_da_el_divisor_en_A0()
    {
        // Divisor 10 kΩ / 4,7 kΩ desde 5V: A0 ≈ 1,6 V.
        var c = Uno(("R1", "Resistencia_10k", 10_000), ("R2", "Resistencia_10k", 4_700));
        c.Connect(Pin("U1.5V"), Pin("R1.1"));
        c.Connect(Pin("R1.2"), Pin("U1.A0"));
        c.Connect(Pin("U1.A0"), Pin("R2.1"));
        c.Connect(Pin("R2.2"), Pin("U1.GND"));
        var host = new AvrHost().With("U1", AvrBench.Hex("AnalogReadSerial", AnalogReadSerial));
        using var live = new LiveSimulation(Catalog.Value) { Micros = host };
        live.Set(c);
        var snap = live.Advance(0.3);
        double a0 = snap.Voltage(Pin("U1.A0"))!.Value - snap.Voltage(Pin("U1.GND"))!.Value;
        double vcc = snap.Voltage(Pin("U1.5V"))!.Value - snap.Voltage(Pin("U1.GND"))!.Value;
        int expected = (int)Math.Floor(a0 * 1024 / vcc);
        var lines = live.Serial("U1").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        output.WriteLine($"A0 = {a0:0.0000} V de {vcc:0.000} V → {expected}; {lines.Length} líneas: {string.Join(" ", lines.Take(5))}");
        Assert.True(lines.Length > 20, $"solo {lines.Length} líneas");
        foreach (string l in lines.Skip(1).SkipLast(1)) Assert.Equal(expected, int.Parse(l, CultureInfo.InvariantCulture));
        // A 9600 baudios cada línea de 5 caracteres («490\r\n») ocupa 5,2 ms más el delay(1) y la conversión: unas 57 en 0,3 s.
        Assert.InRange(lines.Length, 40, 60);
        Assert.Equal(9615u, live.SerialBaud("U1"));
    }

    /// <summary>
    /// El AHT20+BMP280 del catálogo es de 3,3 V: con el Uno a 5 V va por el conversor de nivel de BSS138 (LV a 3V3, HV a 5V), como en la
    /// placa real. El bus cruza el conversor, los pull-ups son los del módulo, y no sale ni un aviso.
    /// </summary>
    [AvrFact]
    public void Wire_lee_el_AHT20_de_3_3_V_por_el_conversor_de_nivel_sin_avisos()
    {
        var c = Uno(("U2", "AHT20_BMP280", null), ("U3", "Conversor_Nivel_BSS138_4ch", null));
        c.Connect(Pin("U1.3V3"), Pin("U2.VDD"));
        c.Connect(Pin("U1.GND"), Pin("U2.GND"));
        c.Connect(Pin("U1.3V3"), Pin("U3.LV"));
        c.Connect(Pin("U1.5V"), Pin("U3.HV"));
        c.Connect(Pin("U1.GND_2"), Pin("U3.GND"));
        c.Connect(Pin("U2.SDA"), Pin("U3.LV1"));
        c.Connect(Pin("U2.SCL"), Pin("U3.LV2"));
        c.Connect(Pin("U1.A4"), Pin("U3.HV1"));
        c.Connect(Pin("U1.A5"), Pin("U3.HV2"));
        var host = new AvrHost().With("U1", AvrBench.Hex("WireAht20", AvrSketchTests.WireAht20));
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
        // El lado bajo queda a 3,3 V y el alto a 5 V con los pull-ups del conversor.
        Assert.InRange(snap.Voltage(Pin("U2.SDA"))!.Value - snap.Voltage(Pin("U1.GND"))!.Value, 3.2, 3.4);
        Assert.InRange(snap.Voltage(Pin("U1.A4"))!.Value - snap.Voltage(Pin("U1.GND"))!.Value, 4.8, 5.05);
        // El AHT20 da 20 bits de cada magnitud (paso de 0,0001 % y 0,0002 °C): el sketch imprime con dos decimales justo lo que se puso.
        Assert.Contains("62.50 31.25", serial, StringComparison.Ordinal);
    }

    /// <summary>El conversor en el MNA: bajar el lado de 5 V baja el de 3,3 V (por el diodo y el MOSFET) y al revés; suelto, cada lado en su tensión.</summary>
    [Fact]
    public void El_conversor_de_nivel_pasa_los_ceros_en_los_dos_sentidos()
    {
        double Run(bool lowSide, bool pull)
        {
            var c = new Circuit.Circuit();
            c.Components.Add(new ComponentInstance("U3", "Conversor_Nivel_BSS138_4ch"));
            // La placa sin programa da 5V y 3V3 (alimentada por USB).
            c.Components.Add(new ComponentInstance("U1", "Placa_Uno_R3"));
            c.Connect(Pin("U1.5V"), Pin("U3.HV"));
            c.Connect(Pin("U1.3V3"), Pin("U3.LV"));
            c.Connect(Pin("U1.GND"), Pin("U3.GND"));
            if (pull) c.Connect(Pin(lowSide ? "U3.LV1" : "U3.HV1"), Pin("U3.GND"));
            using var live = new LiveSimulation(Catalog.Value);
            live.Set(c);
            var snap = live.Advance(0.001);
            return snap.Voltage(Pin(lowSide ? "U3.HV1" : "U3.LV1"))!.Value - snap.Voltage(Pin("U3.GND"))!.Value;
        }
        Assert.InRange(Run(true, false), 4.9, 5.01);
        Assert.InRange(Run(false, false), 3.2, 3.31);
        Assert.InRange(Run(true, true), 0, 0.2);
        Assert.InRange(Run(false, true), 0, 0.8);
    }

    [AvrFact]
    public void Un_Nano_en_la_protoboard_corre_Blink_igual()
    {
        var c = new Circuit.Circuit();
        c.Components.Add(new ComponentInstance("U1", "Placa_Nano"));
        c.Components.Add(new ComponentInstance("R1", "Resistencia_10k", 330));
        c.Components.Add(new ComponentInstance("D1", "LED_5mm_Rojo"));
        c.Connect(Pin("U1.D13"), Pin("R1.1"));
        c.Connect(Pin("R1.2"), Pin("D1.A"));
        c.Connect(Pin("D1.K"), Pin("U1.GND_2"));
        var host = new AvrHost().With("U1", AvrBench.Hex("BlinkNano", AvrSketchTests.Blink, "arduino:avr:nano:cpu=atmega328"));
        using var live = new LiveSimulation(Catalog.Value) { Micros = host };
        live.Set(c);
        Assert.True(live.Advance(0.5).Current("D1") > 0.005);
        Assert.True(live.Advance(1.0).Current("D1") < 0.001);
    }

    [Fact]
    public void Los_avisos_del_codigo_entienden_los_pines_del_Uno()
    {
        var card = Catalog.Value.Get("Placa_Uno_R3").Electrical.Mcu!;
        var files = new Dictionary<string, string> { ["s.ino"] = "void setup(){ Serial.begin(9600); pinMode(1, OUTPUT); analogRead(0); analogRead(A5); analogRead(13); }" };
        var found = Unicomp.Core.Code.BoardLint.Check(files, card);
        // analogRead(0) es A0 y A5 tiene ADC; D13 no; D1 es el TX del puente USB.
        Assert.Single(found, d => d.Message.Contains("D13 no tiene ADC", StringComparison.Ordinal));
        Assert.Single(found, d => d.Message.StartsWith("D1 es TXD", StringComparison.Ordinal));
        Assert.Equal(2, found.Count);
        Assert.Equal(13, card.ArduinoNames()["LED_BUILTIN"]);
        Assert.Equal(18, card.ArduinoNames()["SDA"]);
    }
}
