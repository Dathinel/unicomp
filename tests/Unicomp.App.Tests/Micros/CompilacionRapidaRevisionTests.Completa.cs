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
    /// La revisión ucrev3 (20-nov), hallazgo 5: una compilación completa (arduino-cli por la línea de órdenes, aquí con <c>dumpProfile</c>,
    /// que no pasa por la rápida) espera un sitio del límite global de dos compiladores: con los dos ocupados (aquí por dos procesos
    /// largos por <c>RunCompilerAsync</c>, como dos cabeceras de fondo) no lanza arduino-cli.
    /// </summary>
    [Fact]
    public async Task Una_compilacion_completa_espera_un_sitio_del_limite_de_dos_compiladores()
    {
        using var f = new FakeCli("completa", seconds: 1);
        string[] ping = ["/c", "ping -n 7 127.0.0.1 >nul"];
        var held = Task.WhenAll(ArduinoCli.RunCompilerAsync("cmd.exe", ping, null, default), ArduinoCli.RunCompilerAsync("cmd.exe", ping, null, default));
        await Task.Delay(500);
        var compile = f.Cli.CompileAsync(f.Folder, Fqbn, dumpProfile: true);
        await Task.Delay(2500);
        Assert.False(File.Exists(f.Log), "la compilación completa lanzó arduino-cli con los dos sitios ocupados");
        await Task.WhenAll(held, compile);
        Assert.True(File.Exists(f.Log), "la compilación completa no llegó a lanzar arduino-cli al liberarse un sitio");
    }
}
