// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Diagnostics;
using System.Runtime.Versioning;
using Unicomp.App.Services.Micros;
using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Cosim;
using Unicomp.Core.Editor;

namespace Unicomp.App.Tests.Micros;

[SupportedOSPlatform("windows")]
public sealed class QemuSclTests
{
    private const string SlaveSketch = """
        #include <Wire.h>
        volatile bool recibido;
        void receiveEvent(int n) { recibido = Wire.available() && Wire.read() == 0x42; while(Wire.available()) Wire.read(); }
        void requestEvent() { delayMicroseconds(200); Wire.write(recibido ? "hello " : "ERROR "); }
        void setup() { Wire.begin(8); Wire.onReceive(receiveEvent); Wire.onRequest(requestEvent); }
        void loop() { delay(1); }
        """;
    private static readonly Lazy<string> s_pico = new(() => Build("SclEsclavoPico", "rp2040:rp2040:rpipico", SlaveSketch));
    private static readonly Lazy<(string Esp, string Avr)> s_images = new(() =>
    {
        string esp = Build("SclMaestro", "esp32:esp32:nodemcu-32s", """
            #include <Wire.h>
            void setup() { Serial.begin(115200); Wire.begin(21,22); Wire.setTimeOut(100); delay(100); }
            void loop() {
              Wire.beginTransmission(8); Wire.write(0x42); int w = Wire.endTransmission(false);
              int n = Wire.requestFrom(8,6); Serial.print("SCL="); Serial.print(w); Serial.print(","); Serial.print(n); Serial.print(":");
              while (Wire.available()) Serial.write(Wire.read()); Serial.println(); delay(50);
            }
            """);
        string avr = Build("SclEsclavo", "arduino:avr:uno", SlaveSketch);
        return (esp, avr);
    });

    private static string Build(string name, string fqbn, string text)
    {
        string root = Path.Combine(Path.GetTempPath(), "unicomp-pruebas", "scl-f9");
        string sketch = Path.Combine(root, name), output = Path.Combine(sketch, "out");
        Directory.CreateDirectory(sketch);
        File.WriteAllText(Path.Combine(sketch, name + ".ino"), text);
        string config = Path.Combine(root, "arduino-cli.yaml");
        string data = Environment.GetEnvironmentVariable("UNICOMP_ARDUINO_DATA") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Arduino15");
        File.WriteAllText(config, $"directories:\n  data: '{data.Replace('\\', '/')}'\n  downloads: '{root.Replace('\\', '/')}/downloads'\n  user: '{root.Replace('\\', '/')}/user'\nbuild_cache:\n  path: '{root.Replace('\\', '/')}/cache'\n");
        var info = new ProcessStartInfo(QemuBench.Cli!) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string arg in new[] { "--config-file", config, "compile", "--jobs", "2", "--fqbn", fqbn, "--build-path", Path.Combine(sketch, "build"), "--output-dir", output, sketch }) info.ArgumentList.Add(arg);
        using var process = Process.Start(info)!;
        var stdout = process.StandardOutput.ReadToEndAsync(); var stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(180_000)) { process.Kill(entireProcessTree: true); process.WaitForExit(); Assert.Fail("La compilación del firmware SCL excedió 180 s."); }
        Assert.True(process.ExitCode == 0, stdout.GetAwaiter().GetResult() + stderr.GetAwaiter().GetResult());
        return Path.Combine(output, name + ArduinoCli.ImageSuffix(fqbn));
    }

    [QemuSclTheory]
    [InlineData(false, 100_000ul, false)] [InlineData(true, 100_000ul, false)]
    [InlineData(false, 1_000_000ul, false)] [InlineData(true, 1_000_000ul, false)]
    [InlineData(false, 100_000ul, true)] [InlineData(true, 100_000ul, true)]
    [InlineData(false, 1_000_000ul, true)] [InlineData(true, 1_000_000ul, true)]
    public void ESP32_espera_onRequest_y_lee_hello_completo(bool reverse, ulong quantum, bool pico)
    {
        Assert.NotNull(QemuBench.Cli);
        Assert.NotNull(QemuBench.Module);
        var extra = CatalogJson.ReadFile(Path.Combine(AppContext.BaseDirectory, "Datos", pico ? "catalogo-f10.json" : "catalogo-f9.json"));
        var ids = extra.Components.Select(c => c.Id).ToHashSet();
        var catalog = QemuBench.Catalog with { Components = [.. QemuBench.Catalog.Components.Where(c => !ids.Contains(c.Id)), .. extra.Components] };
        var circuit = new Circuit();
        var boards = new[] { new ComponentInstance("M1", "NodeMCU_32S"), new ComponentInstance("U1", pico ? "Placa_Pico" : "Placa_Uno_R3") };
        circuit.Components.AddRange(reverse ? boards.Reverse() : boards);
        void Wire(string a, string ap, string b, string bp) => circuit.Connect(new PinRef(a, ap), new PinRef(b, bp));
        Wire("M1", "GND", "U1", "GND");
        if (pico)
        {
            foreach (var (pin, slave, r) in new[] { ("G21", "GP4", "R1"), ("G22", "GP5", "R2") })
            {
                circuit.Components.Add(new ComponentInstance(r, "Resistencia_10k", 4_700));
                Wire("M1", pin, "U1", slave); Wire(r, "1", "M1", "3V3"); Wire(r, "2", "M1", pin);
            }
        }
        else
        {
            circuit.Components.Add(new ComponentInstance("L1", "Conversor_Nivel_BSS138_4ch"));
            Wire("L1", "LV", "M1", "3V3"); Wire("L1", "HV", "U1", "5V"); Wire("L1", "GND", "M1", "GND");
            foreach (var (pin, avr, channel) in new[] { ("G21", "A4", "1"), ("G22", "A5", "2") })
            {
                Wire("M1", pin, "L1", "LV" + channel); Wire("L1", "HV" + channel, "U1", avr);
            }
        }
        var images = s_images.Value;
        using var host = new ModuleMcuHost(() => QemuBench.Module);
        string flash = Path.Combine(Path.GetTempPath(), "unicomp-pruebas", "scl-f9", "flash");
        host.Load("M1", images.Esp, flash); host.Load("U1", pico ? s_pico.Value : images.Avr, flash);
        host.SetFirmware("M1", host.Options("M1")! with { ForwardGuestPorts = [] });
        using var live = new LiveSimulation(catalog) { Micros = host, FixedMicroQuantum = new CosimQuantum(quantum, false) };
        live.Set(circuit);
        for (int i = 0; i < 40 && !live.Serial("M1").Contains("SCL=0,6:hello ", StringComparison.Ordinal); i++) live.Advance(0.05);
        Assert.Null(host.Micro("M1")!.Fault);
        Assert.True(host.Micro("M1")!.SupportsI2cStretch);
        string serial = live.Serial("M1");
        Assert.Contains("SCL=0,6:hello ", serial, StringComparison.Ordinal);
        Assert.DoesNotContain("ERROR", serial, StringComparison.Ordinal);
    }
}

[SupportedOSPlatform("windows")]
public sealed class QemuSclTheoryAttribute : TheoryAttribute
{
    public QemuSclTheoryAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("UNICOMP_MODULO_ESP32")) || QemuBench.Module is null || QemuBench.Cli is null)
            Skip = "Requiere arduino-cli y UNICOMP_MODULO_ESP32 apuntando al módulo con 0014 (modulo-scl).";
    }
}
