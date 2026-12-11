// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Runtime.Versioning;
using Unicomp.App.Services.Micros;
using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Editor;

namespace Unicomp.App.Tests.Micros;

/// <summary>
/// El camino de «Compilar y cargar» con una placa Uno (F9): el FQBN de la tarjeta, arduino-cli compila para arduino:avr:uno y la caché
/// guarda el HEX, el anfitrión de los micros abre el ATmega328P en el proceso y el montaje corre. Omitida sin arduino-cli.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class AvrMicroTests
{
    private static readonly Lazy<ComponentCatalog> s_catalog = new(() =>
    {
        var extra = CatalogJson.ReadFile(Path.Combine(AppContext.BaseDirectory, "Datos", "catalogo-f9.json"));
        var ids = extra.Components.Select(c => c.Id).ToHashSet();
        return QemuBench.Catalog with { Components = [.. QemuBench.Catalog.Components.Where(c => !ids.Contains(c.Id)), .. extra.Components] };
    });

    [Fact]
    public void Las_placas_AVR_se_compilan_para_su_FQBN_y_se_emulan()
    {
        Assert.Equal("arduino:avr:uno", ArduinoCli.Fqbn(s_catalog.Value.Get("Placa_Uno_R3")));
        Assert.Equal("arduino:avr:nano:cpu=atmega328", ArduinoCli.Fqbn(s_catalog.Value.Get("Placa_Nano")));
        Assert.True(ArduinoCli.Emulable("arduino:avr:uno") && ArduinoCli.IsAvr("arduino:avr:nano:cpu=atmega328"));
        Assert.True(ArduinoCli.Emulable("arduino:avr:mega:cpu=atmega2560"));
        Assert.Equal("atmega2560", ArduinoCli.AvrChip("arduino:avr:mega:cpu=atmega2560"));
        Assert.False(ArduinoCli.Emulable("arduino:avr:leonardo"));
        Assert.False(ArduinoCli.IsAvr("arduino:avr:nano:cpu=atmega168"));
        Assert.Equal(".ino.hex", ArduinoCli.ImageSuffix("arduino:avr:uno"));
    }

    [Fact]
    public async Task Blink_compilado_para_el_Uno_se_carga_y_enciende_el_LED()
    {
        if (QemuBench.Cli is not { } cli) return;
        string folder = Path.Combine(Path.GetTempPath(), "unicomp-pruebas", "avr-app", "parpadeo");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "parpadeo.ino"), "void setup(){pinMode(13,OUTPUT);}\nvoid loop(){digitalWrite(13,HIGH);delay(250);digitalWrite(13,LOW);delay(250);}\n");
        var tool = new ArduinoCli(cli, Path.Combine(Path.GetTempPath(), "unicomp-pruebas", "avr-app", "cache"));
        var build = await tool.BuildAsync(folder, "arduino:avr:uno");
        Assert.True(build.Ok, $"{build.Message}\n{build.Log}");
        Assert.StartsWith(":", File.ReadAllText(build.Image!), StringComparison.Ordinal);
        Assert.True(File.Exists(ArduinoCli.Elf(build.Image!)));
        // Sin cambios, la segunda vez sale de la caché.
        Assert.True((await tool.BuildAsync(folder, "arduino:avr:uno")).Cached);

        var c = new Circuit();
        c.Components.Add(new ComponentInstance("U1", "Placa_Uno_R3"));
        c.Components.Add(new ComponentInstance("R1", "Resistencia_10k", 220));
        c.Components.Add(new ComponentInstance("D1", "LED_5mm_Rojo"));
        c.Connect(new PinRef("U1", "D13"), new PinRef("R1", "1"));
        c.Connect(new PinRef("R1", "2"), new PinRef("D1", "A"));
        c.Connect(new PinRef("D1", "K"), new PinRef("U1", "GND"));
        using var host = new ModuleMcuHost(() => null);
        host.Load("U1", build.Image!, Path.Combine(Path.GetTempPath(), "unicomp-pruebas", "avr-app", "micros"));
        using var live = new LiveSimulation(s_catalog.Value) { Micros = host };
        live.Set(c);
        Assert.True(live.Advance(0.1).Current("D1") > 0.005);
        Assert.True(live.Advance(0.25).Current("D1") < 0.001);
        Assert.NotNull(host.Avr("U1"));
        Assert.Null(host.Avr("U1")!.Fault);
        Assert.Null(host.Micro("U1"));
    }
}
