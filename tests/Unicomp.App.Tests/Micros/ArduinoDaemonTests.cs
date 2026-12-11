// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Diagnostics;
using System.Runtime.Versioning;
using Unicomp.App.Services.Micros;
using Xunit.Abstractions;

namespace Unicomp.App.Tests.Micros;

/// <summary>
/// §8.3, «compilar la estación (incremental) en &lt; 10 s»: con <c>arduino-cli daemon</c> vivo, una copia de la estación compila igual
/// que por la línea de órdenes (mismo tamaño, mismas bibliotecas) y, tras tocar el .ino, vuelve a compilar sin pagar el arranque de
/// arduino-cli. Los tiempos se escriben (van a experimentos.md) pero no se exigen: con otras rondas compilando a la vez, el reloj de
/// pared de una compilación de un minuto varía más que lo que se ahorra.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class ArduinoDaemonTests(ITestOutputHelper output)
{
    [QemuFact]
    public async Task La_estacion_compila_por_el_daemon_igual_que_por_la_linea_de_ordenes()
    {
        string folder = Path.Combine(Path.GetTempPath(), "unicomp-pruebas", "daemon", "estacion_meteo");
        Directory.CreateDirectory(folder);
        foreach (string f in Directory.EnumerateFiles(QemuBench.Sketch!)) File.Copy(f, Path.Combine(folder, Path.GetFileName(f)), overwrite: true);
        var toolchain = ArduinoToolchain.Detect()!;
        string cache = Path.Combine(Path.GetTempPath(), "unicomp-pruebas", "daemon-cache");
        var plain = new ArduinoCli(toolchain.Cli, cache) { ConfigFile = toolchain.ConfigFile };
        var viaDaemon = new ArduinoCli(toolchain.Cli, cache) { ConfigFile = toolchain.ConfigFile, UseDaemon = true };
        const string fqbn = "esp32:esp32:nodemcu-32s";

        // Caliente: las dos maneras ya compilaron una vez esa carpeta.
        var (warm, _) = await plain.CompileAsync(folder, fqbn);
        Assert.True(warm.Success, warm.Error);
        var (first, _) = await viaDaemon.CompileAsync(folder, fqbn);
        Assert.True(first.Success, first.Error);
        // Sin esto la prueba pasaría igual si el daemon no arrancara (se vuelve en silencio a la línea de órdenes).
        Assert.NotNull(await ArduinoDaemon.GetAsync(toolchain.Cli, toolchain.ConfigFile));

        string ino = Path.Combine(folder, "estacion_meteo.ino");
        File.AppendAllText(ino, "\n// cambio 1\n");
        var clock = Stopwatch.StartNew();
        var (cli, _) = await plain.CompileAsync(folder, fqbn);
        var cliTime = clock.Elapsed;
        File.AppendAllText(ino, "// cambio 2\n");
        clock.Restart();
        var (daemon, _) = await viaDaemon.CompileAsync(folder, fqbn);
        var daemonTime = clock.Elapsed;
        output.WriteLine($"incremental: línea de órdenes {cliTime.TotalSeconds:0.0} s, daemon {daemonTime.TotalSeconds:0.0} s");

        Assert.True(cli.Success && daemon.Success, daemon.Error ?? cli.Error);
        Assert.Equal(cli.Size, daemon.Size);
        Assert.Equal(cli.BuildPath, daemon.BuildPath);
        Assert.Equal(cli.Libraries.Select(l => (l.Name, l.Version, l.Location)), daemon.Libraries.Select(l => (l.Name, l.Version, l.Location)));

        // Un error de sintaxis sale con su línea, como en el JSON.
        File.AppendAllText(ino, "int roto = ;\n");
        var (broken, _) = await viaDaemon.CompileAsync(folder, fqbn);
        Assert.False(broken.Success);
        Assert.Contains(broken.Diagnostics, d => d.Severity == Unicomp.Core.Code.DiagnosticSeverity.Error && Path.GetFileName(d.File) == "estacion_meteo.ino");
        ArduinoDaemon.CloseAll();
    }
}
