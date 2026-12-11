// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.App.Services.Micros;

namespace Unicomp.App.Tests.Micros;

public sealed partial class CompilacionRapidaRevisionTests
{
    /// <summary>
    /// La revisión ucrev4 (20-nov), hallazgo 2: la exclusión por carpeta de compilación vale también entre procesos (dos Unicomp, o el
    /// de la autoprueba y el de siempre). Aquí «el otro proceso» es un archivo de cerrojo abierto en exclusiva: la compilación no lanza
    /// arduino-cli hasta que se suelta.
    /// </summary>
    [Fact]
    public async Task Una_compilacion_espera_si_otro_proceso_tiene_la_carpeta_de_compilacion()
    {
        using var f = new FakeCli("cerrojo_disco", seconds: 1);
        Directory.CreateDirectory(Path.GetDirectoryName(ArduinoCli.CompileLockFile(f.Build))!);
        var other = new FileStream(ArduinoCli.CompileLockFile(f.Build), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        try
        {
            var run = f.Cli.CompileAsync(f.Folder, Fqbn);
            await Task.Delay(1500);
            Assert.False(File.Exists(f.Log), "la compilación lanzó arduino-cli con la carpeta de compilación en manos de otro proceso");
            await other.DisposeAsync();
            await run.WaitAsync(TimeSpan.FromSeconds(30));
            Assert.True(File.Exists(f.Log));
        }
        finally
        {
            await other.DisposeAsync();
        }
    }
}
