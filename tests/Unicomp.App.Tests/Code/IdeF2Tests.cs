// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Text;
using Unicomp.App.Services.Micros;
using Unicomp.App.Views.Code.Logic;
using Unicomp.App.Views.Inspector.Logic;
using Unicomp.Core.Catalog;
using Unicomp.Core.Code;
using Unicomp.Core.Cosim;

namespace Unicomp.App.Tests.Code;

/// <summary>Segunda mitad de F2 sin procesos de Arduino: la cadena detectada, el monitor, el puente TCP, la inteligencia y la tarjeta.</summary>
[SupportedOSPlatform("windows")]
public sealed class IdeF2Tests : IDisposable
{
    private static readonly ComponentCatalog Catalog = CatalogJson.ReadFile(Path.Combine(AppContext.BaseDirectory, "Datos", "catalogo.json"));
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "unicomp-f2-" + Guid.NewGuid().ToString("N"));

    public IdeF2Tests() => Directory.CreateDirectory(_folder);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string Touch(params string[] parts)
    {
        string path = Path.Combine([_folder, .. parts]);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "");
        return path;
    }

    [Fact]
    public void La_cadena_se_detecta_con_sus_herramientas_y_su_configuracion()
    {
        string pf = Path.Combine(_folder, "pf"), local = Path.Combine(_folder, "local"), home = Path.Combine(_folder, "home"), package = Path.Combine(_folder, "paquete");
        Assert.Null(ArduinoToolchain.Detect(null, pf, local, "", home, []));

        // El paquete sin su arduino-cli.yaml: lo escribe la primera vez (si no, arduino-cli instalaría en el Arduino15 del usuario).
        Touch("paquete", "arduino-cli.exe");
        Touch("paquete", "clangd.exe");
        var first = ArduinoToolchain.Detect(null, pf, local, "", home, [package])!;
        Assert.Equal(Path.Combine(package, "arduino-cli.yaml"), first.ConfigFile);
        Assert.Contains(Path.Combine("arduino", "bloc"), File.ReadAllText(first.ConfigFile!), StringComparison.Ordinal);

        // El paquete de Unicomp, con su arduino-cli.yaml.
        string yaml = ArduinoToolchain.WritePackageConfig(package, Path.Combine(_folder, "datos"));
        var fromPackage = ArduinoToolchain.Detect(null, pf, local, "", home, [package])!;
        Assert.Equal((ToolchainSource.Package, yaml, false), (fromPackage.Source, fromPackage.ConfigFile, fromPackage.HasLanguageServer));
        Assert.Contains("data: '" + Path.Combine(_folder, "datos", "arduino", "datos") + "'", File.ReadAllText(yaml), StringComparison.Ordinal);
        Assert.Equal(["--config-file", yaml], fromPackage.ConfigArguments);

        // El Arduino IDE 2 gana al paquete y trae su configuración de ~/.arduinoIDE.
        string ide = Path.Combine("Arduino IDE", ArduinoToolchain.IdeResources);
        string cli = Touch(["pf", .. ide.Split(Path.DirectorySeparatorChar), "arduino-cli.exe"]);
        Touch(["pf", .. ide.Split(Path.DirectorySeparatorChar), "arduino-language-server.exe"]);
        Touch(["pf", .. ide.Split(Path.DirectorySeparatorChar), "clangd.exe"]);
        string config = Touch("home", ".arduinoIDE", "arduino-cli.yaml");
        var fromIde = ArduinoToolchain.Detect(null, pf, local, "", home, [package])!;
        Assert.Equal((ToolchainSource.ArduinoIde, cli, config, true), (fromIde.Source, fromIde.Cli, fromIde.ConfigFile, fromIde.HasLanguageServer));
        Assert.StartsWith("Arduino IDE 2 (", fromIde.Describe(), StringComparison.Ordinal);

        // Preferencias manda; si apunta dentro del IDE, es el IDE (con su configuración).
        string loose = Touch("suelto", "arduino-cli.exe");
        Assert.Equal((ToolchainSource.Preferences, null), (ArduinoToolchain.Detect(loose, pf, local, "", home, [])!.Source, ArduinoToolchain.Detect(loose, pf, local, "", home, [])!.ConfigFile));
        Assert.Equal(ToolchainSource.ArduinoIde, ArduinoToolchain.Detect(Path.GetDirectoryName(cli), "", "", "", home, [])!.Source);
    }

    [Fact]
    public void La_placa_de_cada_ESP32_sale_de_su_tarjeta()
    {
        Assert.Equal("esp32:esp32:esp32doit-devkit-v1", ArduinoCli.Fqbn(Catalog.Get("ESP32_DevKit_30P")));
        Assert.Equal("esp32:esp32:nodemcu-32s", ArduinoCli.Fqbn(Catalog.Get("NodeMCU_32S")));
        Assert.Equal("esp32:esp32:esp32s3", ArduinoCli.Fqbn(Catalog.Get("NodeMCU_32S"), "esp32:esp32:esp32s3"));
    }

    [Fact]
    public void El_monitor_codifica_lo_que_se_envia_y_avisa_de_la_velocidad()
    {
        Assert.Equal("cal?\r\n"u8.ToArray(), SerialConsole.Encode("cal?", LineEnding.Both, hex: false, out _));
        Assert.Equal("cal?"u8.ToArray(), SerialConsole.Encode("cal?", LineEnding.None, hex: false, out _));
        Assert.Equal(new byte[] { 0x01, 0xA0, 0xFF, 0x10 }, SerialConsole.Encode("01 a0,0xFF 10", LineEnding.Both, hex: true, out _));
        Assert.Null(SerialConsole.Encode("1 2", LineEnding.None, hex: true, out string? error));
        Assert.Contains("dos cifras", error, StringComparison.Ordinal);
        Assert.Null(SerialConsole.BaudWarning(115200, 115200));
        Assert.Null(SerialConsole.BaudWarning(0, 9600));
        Assert.Contains("115.200", SerialConsole.BaudWarning(115200, 9600), StringComparison.Ordinal);
        Assert.Equal(74880, SerialConsole.Nearest(74880));
        Assert.Equal("00:01:02.345", SerialConsole.Stamp(62_345_000_000));
        var text = new SerialText("# hola\n1,2\n3,4\nmedia", [1_000_000_000, 2_000_000_000, 3_000_000_000, 4_000_000_000]);
        Assert.Equal("00:00:02.000 → 1,2\n00:00:03.000 → 3,4", SerialConsole.Format(text, true, ","));
        Assert.Equal(text.Text, SerialConsole.Format(text, false, null));
        Assert.Equal("# hola\n", SerialConsole.Format(text, false, "HOLA") + "\n");
        // «Limpiar» enseña desde la línea que llegue después.
        Assert.Equal("3,4\nmedia", SerialConsole.Format(text, false, null, fromLine: 2));
    }

    [Fact]
    public async Task La_UART_va_y_viene_por_su_puerto_TCP()
    {
        var sent = new List<(string, byte[])>();
        using var bridge = new SerialSocketBridge((r, b) => { lock (sent) sent.Add((r, b)); return true; });
        bridge.Sync(["U1", "U2"]);
        int port = bridge.PortOf("U1")!.Value;
        Assert.NotEqual(port, bridge.PortOf("U2"));
        using var client = new TcpClient();
        await client.ConnectAsync("127.0.0.1", port);
        // Lo que sale antes de que el puente acepte al cliente no le llega: se espera a que lo cuente (con el equipo cargado tarda).
        for (int i = 0; i < 1000 && bridge.ClientsOf("U1") == 0; i++) await Task.Delay(10);
        Assert.Equal(1, bridge.ClientsOf("U1"));
        bridge.Output("U1", 0, "t_ms,T\n1000,21.5\n"u8);
        bridge.Output("U2", 0, "de otro\n"u8);
        bridge.Output("U1", 1, "UART1 no\n"u8);
        var stream = client.GetStream();
        var buffer = new byte[256];
        var got = new StringBuilder();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!got.ToString().EndsWith("21.5\n", StringComparison.Ordinal))
            got.Append(Encoding.UTF8.GetString(buffer, 0, await stream.ReadAsync(buffer, cts.Token)));
        Assert.Equal("t_ms,T\n1000,21.5\n", got.ToString());
        await stream.WriteAsync("cal?\n"u8.ToArray(), cts.Token);
        for (int i = 0; i < 200; i++)
        {
            lock (sent) if (sent.Count > 0) break;
            await Task.Delay(10);
        }

        lock (sent) Assert.Equal(("U1", "cal?\n"), (sent[0].Item1, Encoding.UTF8.GetString(sent[0].Item2)));
        bridge.Sync(["U2"]);
        Assert.Null(bridge.PortOf("U1"));
    }

    [Fact]
    public async Task Sin_LSP_completa_las_palabras_y_los_pines_de_la_placa()
    {
        var hub = new CodeIntelligenceHub { Card = Catalog.Get("NodeMCU_32S").Electrical.Mcu };
        var doc = new CodeDocument("void setup() {\n  analogRead(\n}\n");
        var items = await hub.CompleteAsync(doc, "s.ino", new TextPosition(1, "  analogRead(".Length), CancellationToken.None);
        Assert.Equal("32", items.First(i => i.Kind == CompletionKind.Constant && i.Label.All(char.IsDigit) && i.Label.Length == 2 && i.Label[0] == '3').Label);
        Assert.Contains(items, i => i.Label == "A6" && i.Detail!.StartsWith("G34", StringComparison.Ordinal));
        Assert.Equal(new[] { '.' }, hub.CompletionTriggers.ToArray());
        Assert.Null(await hub.HoverAsync(doc, "s.ino", new TextPosition(0, 2), CancellationToken.None));
    }

    [Fact]
    public void La_ficha_de_la_placa_en_el_inspector()
    {
        var card = Catalog.Get("NodeMCU_32S").Electrical.Mcu!;
        string text = BoardCardText.Describe(card);
        Assert.StartsWith("NodeMCU-32S", text, StringComparison.Ordinal);
        foreach (string part in new[] { "2 núcleos a 240 MHz", "Flash 4 MB · SRAM 520 KB", "esp32:esp32:nodemcu-32s", "ADC2: ", "(no con Wi-Fi)", "16 canales", "Solo entrada, sin pull-up: ", "G34", "LED de la placa: G2" })
            Assert.Contains(part, text, StringComparison.Ordinal);
        Assert.Contains("DAC", BoardCardText.NotEmulated(card), StringComparison.Ordinal);
    }

    [Fact]
    public void La_subida_lee_el_avance_de_esptool_y_explica_los_fallos()
    {
        Assert.Equal(0.37, ArduinoCli.Percent("Writing at 0x00010000... (37 %)"));
        Assert.Equal(1.0, ArduinoCli.Percent("Writing at 0x000e5c42... (100 %)"));
        Assert.Null(ArduinoCli.Percent("Connecting...."));
        Assert.Contains("BOOT", ArduinoCli.UploadError("A fatal error occurred: Failed to connect to ESP32: No serial data received.", "COM3"), StringComparison.Ordinal);
        Assert.Contains("ocupado", ArduinoCli.UploadError("could not open port 'COM3': PermissionError(13, 'Access is denied.', None, 5)", "COM3"), StringComparison.Ordinal);
        Assert.Contains("cable USB", ArduinoCli.UploadError("could not open port 'COM9': FileNotFoundError(2, 'El sistema no puede encontrar el archivo especificado.', None, 2)", "COM9"), StringComparison.Ordinal);
        Assert.Equal("nodemcu-32s", ArduinoCli.ProfileName("esp32:esp32:nodemcu-32s"));
        Assert.Equal("RF24@1.6.2", ArduinoCli.Spec("RF24", "1.6.2"));
    }
}
