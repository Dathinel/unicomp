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
    /// La revisión ucrev4 (20-nov), hallazgo 1: si se guarda una edición mientras compila, la imagen (del contenido de antes) no entra en la
    /// caché bajo la clave del contenido nuevo. El arduino-cli falso edita el .ino y da por buena la compilación, con la imagen y el ELF ya
    /// en la carpeta de compilación.
    /// </summary>
    [Fact]
    public async Task Una_edicion_durante_la_compilacion_no_guarda_la_imagen_vieja_bajo_la_huella_nueva()
    {
        using var f = new FakeCli("edicion", 1, script: me =>
        [
            "@echo off",
            $"echo // edicion>>\"{Path.Combine(me.Folder, "edicion.ino")}\"",
            "echo {\"success\":true,\"builder_result\":{\"build_path\":\"" + me.Build.Replace(Path.DirectorySeparatorChar, '/') + "\"}}",
            "exit /b 0",
        ]);
        f.LeaveImage();
        File.WriteAllText(Path.Combine(f.Build, "edicion.ino.elf"), "elf");
        var built = await f.Cli.BuildAsync(f.Folder, Fqbn);
        Assert.True(built.Ok, built.Message);
        Assert.Null(f.Cli.Cached(f.Folder, Fqbn));
    }
}
