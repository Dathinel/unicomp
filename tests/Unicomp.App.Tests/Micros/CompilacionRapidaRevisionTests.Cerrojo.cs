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
    /// La revisión ucrev3 (20-nov), hallazgo 2: dos llamadas al mismo sketch (misma carpeta de compilación) no se pisan. Con el
    /// arduino-cli falso, que apunta «S» al empezar y «E» al acabar, las dos compilaciones (por <c>CompileAsync</c> y por
    /// <c>BuildAsync</c>, que además copia a la caché) salen en fila: S E S E, no S S E E.
    /// </summary>
    [Fact]
    public async Task Dos_llamadas_al_mismo_sketch_compilan_una_detras_de_otra()
    {
        using var f = new FakeCli("cerrojo", seconds: 3);
        var first = f.Cli.CompileAsync(f.Folder, Fqbn);
        await Task.Delay(1000);
        var second = f.Cli.BuildAsync(f.Folder, Fqbn);
        await Task.WhenAll(first, second);
        Assert.Equal(["S", "E", "S", "E"], File.ReadAllLines(f.Log).Select(l => l.Trim()));
    }
}
