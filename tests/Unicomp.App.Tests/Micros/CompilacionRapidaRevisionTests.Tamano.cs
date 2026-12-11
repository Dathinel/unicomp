// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Diagnostics;
using System.Text;
using Unicomp.App.Services.Micros;

namespace Unicomp.App.Tests.Micros;

public sealed partial class CompilacionRapidaRevisionTests
{
    [ArduinoToolchainFact]
    public async Task Un_programa_que_no_cabe_no_se_da_por_compilado()
    {
        static string Ino(int size) => $"const char grande[{size}] = {{ 1 }};\nvoid setup() {{ Serial.begin(115200); }}\nvoid loop() {{ Serial.println(grande[millis() % sizeof(grande)]); }}\n";
        using var p = new Project("grande", ("grande.ino", Ino(1000)));
        var (first, _) = await p.CompileAsync();
        Assert.True(first.Success && !first.Quick, first.Error);
        Assert.True(first.Size is { } small && small.Program < small.ProgramMax);

        // 1,4 MB de datos constantes: más que la partición de aplicación (1.310.720 B) y aún enlaza y genera la imagen.
        p.Write("grande.ino", Ino(1_400_000));
        var verify = await p.Cli.VerifyAsync(p.Folder, Fqbn);
        output.WriteLine($"{verify.Message}\n{verify.Log}");
        Assert.False(verify.Ok, "Verificar dio por bueno un programa mayor que la partición");
        Assert.True(verify.Report?.Size is { } big && big.Program > big.ProgramMax);
        // Y no queda en la caché una imagen que no cabe como si fuera buena.
        Assert.Null(p.Cli.Cached(p.Folder, Fqbn));

        // Ucrev2, hallazgo 3: ni la siguiente llamada sin cambios la da por buena desde la carpeta de compilación (BuildAsync → IdeBuild),
        // ni con el fallo de arduino-cli («Sketch too big»), que deja también su merged.bin.
        var again = await p.Cli.BuildAsync(p.Folder, Fqbn);
        output.WriteLine($"{again.Message}\n{again.Log}");
        Assert.False(again.Ok, "BuildAsync sirvió como buena la imagen que no cabe, la que dejó la rápida en la carpeta de compilación");
        var (viaCli, _) = await p.Cli.CompileAsync(p.Folder, Fqbn, dumpProfile: true);
        Assert.False(viaCli.Success, "arduino-cli dio por bueno un programa mayor que la partición");
        var third = await p.Cli.BuildAsync(p.Folder, Fqbn);
        Assert.False(third.Ok, "BuildAsync sirvió como buena la imagen que no cabe, la que dejó arduino-cli en la carpeta de compilación");
    }
}
