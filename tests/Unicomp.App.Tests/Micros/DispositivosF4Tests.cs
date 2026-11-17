using System.Runtime.Versioning;
using Unicomp.App.Services.Micros;
using Unicomp.App.Tests.Theme;
using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Devices.BuiltIn;
using Unicomp.Core.Editor;
using Xunit.Abstractions;

namespace Unicomp.App.Tests.Micros;

/// <summary>
/// Las pruebas de fuego de F4 (diseno-micros-fisica.md, ficha F4): sketches de <c>guias\firmware</c> compilados con el
/// arduino-cli del Arduino IDE (con las bibliotecas del bloc del usuario) y corriendo en QEMU contra los modelos de
/// dispositivo: seis servos por un PCA9685, «Hola» en el LCD por LiquidCrystal_I2C y la temperatura del DS18B20 por 1-Wire.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class DispositivosF4Tests(ITestOutputHelper output)
{
    private const string Micro = "M1";

    /// <summary>El catálogo de las pruebas con las piezas de F4 (Datos\catalogo-f4.json) y un DS18B20 en TO-92.</summary>
    private static readonly Lazy<ComponentCatalog> s_catalog = new(() =>
    {
        var extra = CatalogJson.ReadFile(Path.Combine(AppContext.BaseDirectory, "Datos", "catalogo-f4.json"));
        var to92 = extra.Get("Transistor_BC547");
        string[] names = ["GND", "DQ", "VDD"];
        var ds18b20 = to92 with
        {
            Id = "DS18B20",
            Name = "DS18B20",
            ReferencePrefix = "U",
            Pins = [.. to92.Pins.Select((p, i) => p with { Name = names[i], Aliases = null, Role = i == 0 ? PinRole.Ground : i == 2 ? PinRole.PowerIn : PinRole.Bidirectional })],
            Electrical = new ElectricalSpec(ElectricalModel.Module, MaxVoltage: 5.5, MaxCurrent: 0.0015),
            Symbol = new SymbolDefinition(SymbolKind.Module),
        };
        var ids = extra.Components.Select(c => c.Id).ToHashSet();
        return QemuBench.Catalog with { Components = [.. QemuBench.Catalog.Components.Where(c => !ids.Contains(c.Id)), .. extra.Components, ds18b20] };
    });

    private static string Sketch(string name) => Path.Combine(NoLooseColorsTest.RepositoryRoot(), "guias", "firmware", name);

    private static string Build(string name)
    {
        var toolchain = ArduinoToolchain.Detect();
        var cli = new ArduinoCli(QemuBench.Cli!, Path.Combine(Path.GetTempPath(), "unicomp-pruebas", "arduino")) { ConfigFile = toolchain?.ConfigFile };
        var build = cli.BuildAsync(Sketch(name), "esp32:esp32:nodemcu-32s").GetAwaiter().GetResult();
        Assert.True(build.Ok, $"No compiló {name}: {build.Message}\n{build.Log}");
        return build.Image!;
    }

    private static (LiveSimulation Live, ModuleMcuHost Host) Start(Circuit circuit, string image)
    {
        var host = new ModuleMcuHost(() => QemuBench.Module);
        host.Load(Micro, image, Path.Combine(Path.GetTempPath(), "unicomp-pruebas", "flash-f4"), null);
        var live = new LiveSimulation(s_catalog.Value) { Micros = host };
        live.Set(circuit);
        return (live, host);
    }

    private static Circuit WithMicro(out Action<string, string> wire, out Action<string, string, double?> add)
    {
        var c = new Circuit();
        c.Components.Add(new ComponentInstance(Micro, "NodeMCU_32S"));
        wire = (a, b) => c.Connect(Parse(a), Parse(b));
        add = (r, id, v) => c.Components.Add(new ComponentInstance(r, id, v));
        return c;
    }

    private static PinRef Parse(string text)
    {
        int dot = text.IndexOf('.', StringComparison.Ordinal);
        return new PinRef(text[..dot], text[(dot + 1)..]);
    }

    /// <summary>Pull-ups de 4,7 kΩ de SDA y SCL a 3V3 (el ESP32 los pide; los módulos de la biblioteca no los traen dibujados).</summary>
    private static void I2cPullUps(Action<string, string> wire, Action<string, string, double?> add)
    {
        add("R1", "Resistencia_4k7", 4700);
        add("R2", "Resistencia_4k7", 4700);
        wire("R1.1", $"{Micro}.G21");
        wire("R1.2", $"{Micro}.3V3");
        wire("R2.1", $"{Micro}.G22");
        wire("R2.2", $"{Micro}.3V3");
    }

    private static SimulationSnapshot Until(LiveSimulation live, Func<bool> done, double maxSeconds, string what)
    {
        double start = live.Snapshot?.Time ?? 0;
        while (true)
        {
            var snap = live.Advance(0.1);
            if (done()) return snap;
            Assert.True(snap.Time - start < maxSeconds,
                $"En {maxSeconds} s simulados no {what}. Avisos: {string.Join(" | ", snap.Warnings.Select(w => w.Message))}\nSerie:\n{live.Serial(Micro)}");
        }
    }

    private void Diagnose(LiveSimulation live, string component)
    {
        foreach (var w in live.Snapshot!.Warnings) output.WriteLine($"aviso {w.Code}: {w.Message}");
        foreach (var d in live.Inspect(component))
        {
            output.WriteLine($"{d.Info.Id}: {d.TransactionCount} transacciones, fallo {d.Fault}");
            foreach (var t in d.Transactions.Take(300)) output.WriteLine($"  {t.Time * 1e3:0.000} ms {t.Bus} {t.Text}");
        }
        if (live.Bus(Micro) is { } bus) foreach (string line in bus.Log.Take(20)) output.WriteLine("bus: " + line);
    }

    [QemuFact]
    public void Seis_servos_se_mueven_con_el_PCA9685_por_Adafruit_PWMServoDriver()
    {
        var c = WithMicro(out var wire, out var add);
        add("U1", "PCA9685", null);
        I2cPullUps(wire, add);
        wire("U1.IN.VCC", $"{Micro}.3V3");
        wire("U1.IN.GND", $"{Micro}.GND");
        wire("U1.IN.SDA", $"{Micro}.G21");
        wire("U1.IN.SCL", $"{Micro}.G22");
        for (int n = 0; n < 6; n++)
        {
            add($"S{n}", "Servo_SG90", null);
            wire($"S{n}.CABLE", $"U1.PWM{n}");
        }
        var (live, host) = Start(c, Build("f4_servos_pca9685"));
        using (host)
        using (live)
        {
            Until(live, () => live.Serial(Micro).Contains("# servos listos", StringComparison.Ordinal), 15, "llegó «servos listos»");
            // 0,5 s más para que el más lejano (de 90° a 0° o a 150°) llegue a 0,1 s/60°.
            live.Advance(0.5);
            output.WriteLine(live.Serial(Micro));
            Diagnose(live, "U1");
            var visuals = live.DeviceVisuals();
            for (int n = 0; n < 6; n++)
            {
                double angle = visuals.Single(v => v.Component == $"S{n}").Visual.Values["angle"];
                output.WriteLine($"S{n}: {angle:0.00}°");
                // 102 + 390·n/6 cuentas de 4096 a 19,988 ms; el SG90 va de 500 a 2400 µs: ±1° del redondeo de las cuentas.
                Assert.InRange(angle, 30 * n - 1.5, 30 * n + 1.5);
            }
            var pca = live.Inspect("U1").Single();
            Assert.Contains(pca.Transactions, t => t.Text.StartsWith("W 0x40 FE 79", StringComparison.Ordinal));
            Assert.DoesNotContain(live.Snapshot!.Warnings, w => w.Code == "MICRO_BUS");
        }
    }

    [QemuFact]
    public void LiquidCrystal_I2C_escribe_Hola_en_el_LCD()
    {
        var c = WithMicro(out var wire, out var add);
        add("U1", "LCD_1602_I2C", null);
        I2cPullUps(wire, add);
        wire("U1.VCC", $"{Micro}.5V");
        wire("U1.GND", $"{Micro}.GND");
        wire("U1.SDA", $"{Micro}.G21");
        wire("U1.SCL", $"{Micro}.G22");
        var (live, host) = Start(c, Build("f4_lcd_hola"));
        using (host)
        using (live)
        {
            Until(live, () => live.Serial(Micro).Contains("# lcd listo", StringComparison.Ordinal), 15, "llegó «lcd listo»");
            var lcd = live.DeviceVisuals().Single(v => v.Component == "U1").Visual;
            output.WriteLine(lcd.Text);
            Diagnose(live, "U1");
            Assert.Equal("Hola\nUnicomp F4", lcd.Text);
            Assert.Equal(1, lcd.Values["backlight"]);
            Assert.NotNull(lcd.Framebuffer);
            Assert.DoesNotContain(live.Snapshot!.Warnings, w => w.Code == "MICRO_BUS");
        }
    }

    [QemuFact]
    public void El_DS18B20_se_lee_por_1_Wire_desde_el_ESP32()
    {
        var c = WithMicro(out var wire, out var add);
        add("U1", "DS18B20", null);
        add("R1", "Resistencia_4k7", 4700);
        wire("U1.VDD", $"{Micro}.3V3");
        wire("U1.GND", $"{Micro}.GND");
        wire("U1.DQ", $"{Micro}.G4");
        wire("R1.1", $"{Micro}.G4");
        wire("R1.2", $"{Micro}.3V3");
        var (live, host) = Start(c, Build("f4_ds18b20"));
        using (host)
        using (live)
        {
            double Read()
            {
                string line = live.Serial(Micro).Split('\n').Select(l => l.TrimEnd('\r')).Last(l => l.StartsWith("T_C=", StringComparison.Ordinal));
                return double.Parse(line[4..], System.Globalization.CultureInfo.InvariantCulture);
            }
            int Count() => live.Serial(Micro).Split('\n').Count(l => l.StartsWith("T_C=", StringComparison.Ordinal));
            try
            {
                Until(live, () => Count() >= 1, 20, "llegó una lectura «T_C=»");
            }
            finally
            {
                Diagnose(live, "U1");
                output.WriteLine($"llamadas del micro: {host.Micro(Micro)!.Counters.Calls}");
            }
            live.SetQuantity("U1", "T", 23.5);
            int seen = Count();
            Until(live, () => Count() >= seen + 2, 20, "llegaron dos lecturas más");
            output.WriteLine(live.Serial(Micro));
            Assert.Equal(23.5, Read(), 6);
            live.SetQuantity("U1", "T", -10.125);
            seen = Count();
            Until(live, () => Count() >= seen + 2, 20, "llegaron dos lecturas más");
            Assert.Equal(-10.125, Read(), 6);
            var ds = live.Inspect("U1").Single();
            Assert.Null(ds.Fault);
            // Cada conversación empieza con el bus quieto un segundo: la primera lectura de cada una ya vale (ni −127, sin
            // presencia o con el CRC mal, ni 85, el bloc de antes de convertir).
            string serial = live.Serial(Micro);
            Assert.Contains("# con DallasTemperature", serial, StringComparison.Ordinal);
            var all = serial.Split('\n').Where(l => l.StartsWith("T_C=", StringComparison.Ordinal))
                .Select(l => double.Parse(l.TrimEnd('\r')[4..], System.Globalization.CultureInfo.InvariantCulture)).ToList();
            Assert.Equal(25, all[0], 6);
            Assert.All(all, t => Assert.Contains(t, new[] { 25, 23.5, -10.125 }));
        }
    }

    /// <summary>La biblioteca VL53L0X de Pololu sin cambios (init con la calibración de SPAD y readRangeSingleMillimeters) lee la distancia del modelo.</summary>
    [QemuFact]
    public void El_VL53L0X_se_lee_con_la_biblioteca_de_Pololu()
    {
        var c = WithMicro(out var wire, out var add);
        add("U1", "VL53L0X_GY-VL53L0XV2", null);
        I2cPullUps(wire, add);
        wire("U1.VIN", $"{Micro}.3V3");
        wire("U1.GND", $"{Micro}.GND");
        wire("U1.SDA", $"{Micro}.G21");
        wire("U1.SCL", $"{Micro}.G22");
        var (live, host) = Start(c, Build("vl53l0x_pololu"));
        using (host)
        using (live)
        {
            int Count() => live.Serial(Micro).Split('\n').Count(l => l.StartsWith("D_mm=", StringComparison.Ordinal));
            double Read() => double.Parse(live.Serial(Micro).Split('\n').Select(l => l.TrimEnd('\r')).Last(l => l.StartsWith("D_mm=", StringComparison.Ordinal))[5..],
                System.Globalization.CultureInfo.InvariantCulture);
            try
            {
                Until(live, () => Count() >= 1, 10, "llegó una distancia «D_mm=»");
            }
            finally
            {
                Diagnose(live, "U1");
            }
            Assert.Contains("# con VL53L0X de Pololu", live.Serial(Micro), StringComparison.Ordinal);
            Assert.Equal(500, Read());
            live.SetQuantity("U1", "distancia", 1234);
            int seen = Count();
            Until(live, () => Count() >= seen + 2, 5, "llegaron dos distancias más");
            Assert.Equal(1234, Read());
            Assert.DoesNotContain("tiempo agotado", live.Serial(Micro), StringComparison.Ordinal);
        }
    }
}
