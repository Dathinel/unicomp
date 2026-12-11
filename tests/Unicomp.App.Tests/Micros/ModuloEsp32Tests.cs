// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Runtime.Versioning;
using Unicomp.App.Services.Micros;
using Unicomp.App.Tests.Theme;
using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Devices;
using Unicomp.Core.Editor;
using Xunit.Abstractions;

namespace Unicomp.App.Tests.Micros;

/// <summary>
/// La ronda del emulador (17-nov) con QEMU: <c>guias\firmware\modulo_esp32</c> compilado con arduino-cli. La ESP32 DevKit (flash
/// QIO) arranca; INPUT_PULLUP sube un pad RTC y un reinicio por EN lo devuelve a su valor de reinicio; SPI y UART llegan a los
/// dispositivos del montaje (OnSpi, OnUart) y su respuesta vuelve al programa; un periférico no emulado da el NOTICE 3.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class ModuloEsp32Tests(ITestOutputHelper output)
{
    private const string Micro = "M1";
    private const string SpiId = "PRUEBA_SPI_COMPLEMENTO", UartId = "PRUEBA_UART_MAYUSCULAS";

    /// <summary>Contesta el complemento de cada byte de MOSI mientras su CS está bajo; sin CS, 0xFF.</summary>
    private sealed class SpiComplement : IDeviceModel
    {
        private bool _selected;

        public DeviceInfo Info { get; } = new("spi-complemento", "SPI de prueba", 1, DeviceLevel.CSharp,
            [new("VCC", DevicePinRole.Power), new("GND", DevicePinRole.Ground), new("CS", DevicePinRole.SpiCs), new("SCK", DevicePinRole.SpiSck),
             new("MOSI", DevicePinRole.SpiMosi), new("MISO", DevicePinRole.SpiMiso)]);

        public void Attach(IDeviceHost host) { }

        public void OnPin(PinEvent e)
        {
            if (e.Pin == "CS") _selected = !e.Level;
        }

        public byte OnSpi(byte mosi, double time) => _selected ? (byte)~mosi : (byte)0xFF;
    }

    /// <summary>Lee líneas por su RX y las devuelve en mayúsculas por su TX.</summary>
    private sealed class UartUpper : IDeviceModel
    {
        private readonly List<byte> _line = [];
        private IDeviceHost? _host;

        public DeviceInfo Info { get; } = new("uart-mayusculas", "UART de prueba", 1, DeviceLevel.CSharp,
            [new("VCC", DevicePinRole.Power), new("GND", DevicePinRole.Ground), new("RX", DevicePinRole.UartRx), new("TX", DevicePinRole.UartTx)]);

        public void Attach(IDeviceHost host) => _host = host;

        public void OnUart(ReadOnlySpan<byte> bytes, double time)
        {
            foreach (byte b in bytes)
            {
                _line.Add(b is >= (byte)'a' and <= (byte)'z' ? (byte)(b - 32) : b);
                if (b != '\n') continue;
                _host!.SendUart("TX", [.. _line]);
                _line.Clear();
            }
        }
    }

    private static readonly Lazy<ComponentCatalog> s_catalog = new(() =>
    {
        DeviceRegistry.Register([new DeviceFactory("spi-complemento", DeviceLevel.CSharp, SpiId, _ => new SpiComplement(), "pruebas-modulo-esp32"),
                                 new DeviceFactory("uart-mayusculas", DeviceLevel.CSharp, UartId, _ => new UartUpper(), "pruebas-modulo-esp32")]);
        // Las piezas de prueba con la geometría de un módulo de la biblioteca (el ULN2003, de 10 pines) y los pines renombrados.
        var extra = CatalogJson.ReadFile(Path.Combine(AppContext.BaseDirectory, "Datos", "catalogo-f4.json"));
        var baseline = extra.Get("ULN2003");
        ComponentDefinition Part(string id, string[] names) => baseline with
        {
            Id = id,
            Name = id,
            ReferencePrefix = "U",
            Pins = [.. baseline.Pins.Take(names.Length).Select((p, i) => p with { Name = names[i], Aliases = null, Role = i == 1 ? PinRole.Ground : i == 0 ? PinRole.PowerIn : PinRole.Bidirectional })],
            Electrical = new ElectricalSpec(ElectricalModel.Module, MaxVoltage: 5.5, MaxCurrent: 0.01),
            Symbol = new SymbolDefinition(SymbolKind.Module),
        };
        return QemuBench.Catalog with { Components = [.. QemuBench.Catalog.Components, Part(SpiId, ["VCC", "GND", "CS", "SCK", "MOSI", "MISO"]), Part(UartId, ["VCC", "GND", "RX", "TX"])] };
    });

    private static string Build(string fqbn)
    {
        var toolchain = ArduinoToolchain.Detect();
        var cli = new ArduinoCli(QemuBench.Cli!, Path.Combine(Path.GetTempPath(), "unicomp-pruebas", "arduino")) { ConfigFile = toolchain?.ConfigFile };
        var build = cli.BuildAsync(Path.Combine(NoLooseColorsTest.RepositoryRoot(), "guias", "firmware", "modulo_esp32"), fqbn).GetAwaiter().GetResult();
        Assert.True(build.Ok, $"No compiló modulo_esp32 para {fqbn}: {build.Message}\n{build.Log}");
        return build.Image!;
    }

    /// <summary><paramref name="loose"/>: los hilos del dispositivo SPI (CS, SCK, MOSI, MISO) que no se conectan.</summary>
    private static Circuit Montaje(string board, params string[] loose)
    {
        var c = new Circuit();
        c.Components.Add(new ComponentInstance(Micro, board));
        c.Components.Add(new ComponentInstance("U1", SpiId));
        c.Components.Add(new ComponentInstance("U2", UartId));
        c.Components.Add(new ComponentInstance("S1", "Pulsador_6x6"));
        void Wire(string a, string b) => c.Connect(Parse(a), Parse(b));
        foreach (string u in new[] { "U1", "U2" })
        {
            Wire($"{u}.VCC", $"{Micro}.3V3");
            Wire($"{u}.GND", $"{Micro}.GND");
        }
        foreach (var (wire, gpio) in new[] { ("CS", "G5"), ("SCK", "G18"), ("MOSI", "G23"), ("MISO", "G19") })
            if (!loose.Contains(wire)) Wire($"U1.{wire}", $"{Micro}.{gpio}");
        Wire("U2.RX", $"{Micro}.G17");
        Wire("U2.TX", $"{Micro}.G16");
        // El botón EN de la placa: los pares 1-3 y 2-4 del pulsador van unidos por dentro, así que conmuta entre 1 y 2.
        Wire("S1.1", $"{Micro}.EN");
        Wire("S1.2", $"{Micro}.GND");
        return c;
    }

    private static PinRef Parse(string text)
    {
        int dot = text.IndexOf('.', StringComparison.Ordinal);
        return new PinRef(text[..dot], text[(dot + 1)..]);
    }

    private static (LiveSimulation Live, ModuleMcuHost Host) Start(string board, string image, params string[] loose)
    {
        var host = new ModuleMcuHost(() => QemuBench.Module);
        host.Load(Micro, image, Path.Combine(Path.GetTempPath(), "unicomp-pruebas", "flash-modulo-" + board), null);
        var live = new LiveSimulation(s_catalog.Value) { Micros = host };
        live.Set(Montaje(board, loose));
        return (live, host);
    }

    private static void Until(LiveSimulation live, Func<bool> done, double maxSeconds, string what)
    {
        double start = live.Snapshot?.Time ?? 0;
        while (!done())
        {
            var snap = live.Advance(0.05);
            Assert.True(snap.Time - start < maxSeconds,
                $"En {maxSeconds} s simulados no {what}. Avisos: {string.Join(" | ", snap.Warnings.Select(w => w.Message))}\nSerie:\n{live.Serial(Micro)}");
        }
    }

    private static string Line(LiveSimulation live, string key) =>
        live.Serial(Micro).Split('\n').Select(l => l.TrimEnd('\r')).Single(l => l.StartsWith(key + "=", StringComparison.Ordinal))[(key.Length + 1)..];

    [QemuFact]
    public void El_programa_llega_a_SPI_UART_y_al_pad_RTC_y_un_periferico_no_emulado_avisa()
    {
        var (live, host) = Start("NodeMCU_32S", Build("esp32:esp32:nodemcu-32s"));
        using (host)
        using (live)
        {
            Until(live, () => live.Serial(Micro).Contains("# listo", StringComparison.Ordinal), 10, "llegó «# listo»");
            output.WriteLine(live.Serial(Micro));
            Assert.Null(host.Micro(Micro)!.Fault);
            // INPUT_PULLUP en G27 (pad RTC, sin nada conectado): RTC_IO sube el pin.
            Assert.Equal("1", Line(live, "G27"));
            Assert.True(live.Snapshot!.Voltage(new PinRef(Micro, "G27")) > 3.0, $"G27 a {live.Snapshot!.Voltage(new PinRef(Micro, "G27")):0.000} V");
            // SPI: sin CS, 0xFF; con CS, el complemento de 0x41 y de 0x20.
            Assert.Equal("FF BE DF", Line(live, "SPI"));
            // UART2 hasta el dispositivo y su respuesta de vuelta.
            Assert.Equal("HOLA", Line(live, "UART"));
            // El contador de pulsos no está emulado: lee 0 y lo dice una vez.
            Assert.Equal("0", Line(live, "PCNT"));
            Assert.Single(live.Snapshot!.Warnings.Select(w => w.Message).Distinct(), m => m.Contains("contador de pulsos (PCNT)", StringComparison.Ordinal));

            // Un reinicio por EN (el dominio RTC entero) devuelve RTC_IO a su valor de reinicio: G27 sin pull-up hasta que setup()
            // lo pida otra vez. Antes del parche 0009 el pull-up seguía puesto tras el reinicio.
            live.SetClosed("S1", true);
            live.Advance(0.005);
            live.SetClosed("S1", false);
            live.Advance(0.02);
            double v = live.Snapshot!.Voltage(new PinRef(Micro, "G27"))!.Value;
            output.WriteLine($"G27 tras EN: {v:0.000} V");
            Assert.True(v < 0.5, $"G27 sigue a {v:0.000} V tras el reinicio por EN: RTC_IO no volvió a su valor de reinicio");
        }
    }

    /// <summary>Hallazgo 6 de la revisión ucrev1: con un hilo del bus sin conectar, el firmware no recibe lo que contesta el dispositivo.</summary>
    [QemuFact]
    public void Un_SPI_con_un_hilo_sin_conectar_no_devuelve_la_respuesta_del_dispositivo()
    {
        string image = Build("esp32:esp32:nodemcu-32s");
        foreach (string loose in new[] { "MISO", "SCK", "MOSI" })
        {
            var (live, host) = Start("NodeMCU_32S", image, loose);
            using (host)
            using (live)
            {
                Until(live, () => live.Serial(Micro).Contains("# listo", StringComparison.Ordinal), 10, $"llegó «# listo» sin {loose}");
                Assert.Equal("FF FF FF", Line(live, "SPI"));
            }
        }
    }

    [QemuFact]
    public void La_ESP32_DevKit_con_flash_QIO_arranca()
    {
        var (live, host) = Start("ESP32_DevKit_38P", Build("esp32:esp32:esp32"));
        using (host)
        using (live)
        {
            Until(live, () => live.Serial(Micro).Contains("# listo", StringComparison.Ordinal), 10, "arrancó con la flash en QIO");
            output.WriteLine(live.Serial(Micro));
            Assert.DoesNotContain("Failed to set QIE bit", live.Serial(Micro), StringComparison.Ordinal);
            Assert.Null(host.Micro(Micro)!.Fault);
        }
    }
}
