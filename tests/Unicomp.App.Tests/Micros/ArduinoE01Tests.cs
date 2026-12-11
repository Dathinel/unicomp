// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Runtime.Versioning;
using Unicomp.App.Services.Micros;
using Unicomp.Core.Code;

namespace Unicomp.App.Tests.Micros;

/// <summary>Se omite sin arduino-cli, sin el sketch de la estación o sin RF24 instalada (no se instala nada en las pruebas).</summary>
public sealed class ArduinoE01FactAttribute : FactAttribute
{
    public static readonly ArduinoToolchain? Toolchain = ArduinoToolchain.Detect();

    public ArduinoE01FactAttribute() =>
        Skip = Toolchain is null ? "sin arduino-cli"
            : McuModuleLocator.StationSketch() is null ? "sin el sketch de la estación"
            : null;
}

/// <summary>
/// F2.5 contra arduino-cli de verdad: el gestor de bibliotecas ve la RF24 instalada, la estación compila con <c>USAR_E01 = 1</c>
/// con ella y «Fijar las versiones» escribe su <c>sketch.yaml</c> (plataforma e índice, RF24 1.6.2) sin diferencias con lo usado.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class ArduinoE01Tests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "unicomp-e01-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    [ArduinoE01Fact]
    public async Task La_estacion_compila_con_el_E01_y_fija_RF24_en_sketch_yaml()
    {
        var t = ArduinoE01FactAttribute.Toolchain!;
        var cli = new ArduinoCli(t.Cli, Path.Combine(_root, "cache")) { ConfigFile = t.ConfigFile };
        var installed = await cli.InstalledLibrariesAsync();
        var rf24 = installed.FirstOrDefault(l => l.Name == "RF24");
        // shortcut: si RF24 no está, la prueba lo dice y no la instala (las pruebas no bajan nada); el gestor la instala con «Instalar».
        Assert.True(rf24 is not null, "RF24 no está instalada en esta máquina: instálala con el gestor de bibliotecas (RF24 1.6.2) para esta prueba.");
        Assert.True(rf24!.Installed is { Length: > 0 } && rf24.Location == "user", $"RF24 {rf24.Installed} en {rf24.Location}");
        var platforms = await cli.InstalledPlatformsAsync();
        Assert.Contains(platforms, p => p.Id == "esp32:esp32" && p.Installed is not null);

        string folder = Path.Combine(_root, "estacion_meteo");
        Directory.CreateDirectory(folder);
        string ino = File.ReadAllText(Path.Combine(McuModuleLocator.StationSketch()!, "estacion_meteo.ino"));
        Assert.Contains("#define USAR_E01 0", ino, StringComparison.Ordinal);
        File.WriteAllText(Path.Combine(folder, "estacion_meteo.ino"), ino.Replace("#define USAR_E01 0", "#define USAR_E01 1", StringComparison.Ordinal));

        var (profile, report) = await cli.PinVersionsAsync(folder, "esp32:esp32:nodemcu-32s");
        Assert.True(report.Success, report.Error);
        Assert.Contains(report.Libraries, l => l.Name == "RF24" && l.Version == rf24.Installed);
        Assert.NotNull(profile);
        Assert.Equal("nodemcu-32s", profile.Name);
        Assert.Contains(profile.Libraries, l => l.Pinned == $"RF24 ({rf24.Installed})");
        Assert.DoesNotContain(profile.Libraries, l => l.Name is "Wire" or "SPI" or "WiFi");
        Assert.Equal("esp32:esp32", Assert.Single(profile.Platforms).Name);

        var yaml = SketchYaml.Load(folder);
        Assert.Equal("esp32:esp32:nodemcu-32s", yaml.DefaultFqbn);
        Assert.Contains($"      - RF24 ({rf24.Installed})", File.ReadAllText(Path.Combine(folder, SketchYaml.FileName)), StringComparison.Ordinal);
        Assert.Empty(SketchYaml.Mismatches(yaml.Profile("nodemcu-32s"), report));
        // Si el proyecto fijara otra versión, lo diría.
        var older = yaml.Profile("nodemcu-32s")! with { Libraries = [new PackageVersion("RF24", "1.4.0")] };
        Assert.Equal([$"RF24: el proyecto fija 1.4.0 y está instalada la {rf24.Installed}"], SketchYaml.Mismatches(older, report));
    }
}
