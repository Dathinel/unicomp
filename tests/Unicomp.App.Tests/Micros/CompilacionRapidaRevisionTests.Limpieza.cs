// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

namespace Unicomp.App.Tests.Micros;

public sealed partial class CompilacionRapidaRevisionTests
{
    /// <summary>
    /// Regresión de 02437bc (cerrojo entre procesos), vista por la suite completa: una compilación completa con la carpeta de compilación
    /// ya hecha (arduino-cli la limpia al empezar y borra todo lo que hay dentro) tiene que poder con el cerrojo activo, que por eso no
    /// vive en esa carpeta. Con arduino-cli de verdad: la segunda es de otra placa (arduino-cli limpia la carpeta cuando cambian sus opciones, como en ModuloEsp32Tests) y va por <c>dumpProfile</c>, que no pasa por la rápida.
    /// </summary>
    [ArduinoToolchainFact]
    public async Task Una_compilacion_completa_sobre_una_carpeta_de_compilacion_ya_hecha_la_limpia_con_el_cerrojo_activo()
    {
        const string Ino = "void setup() { Serial.begin(115200); }\nvoid loop() { }\n";
        using var p = new Project("limpieza", ("limpieza.ino", Ino));
        var (first, _) = await p.CompileAsync();
        Assert.True(first.Success && !first.Quick, first.Error);
        Assert.True(Directory.Exists(p.Build));
        var (second, log) = await p.Cli.CompileAsync(p.Folder, "esp32:esp32:esp32", dumpProfile: true);
        output.WriteLine(log);
        Assert.True(second.Success && !second.Quick, second.Error);
        Assert.DoesNotContain(Directory.EnumerateFiles(p.Build, "*", SearchOption.AllDirectories), f => f.EndsWith(".cerrojo", StringComparison.Ordinal));
    }
}
