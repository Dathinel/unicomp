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
    public async Task Quitar_un_fuente_no_deja_su_objeto_en_el_enlace()
    {
        const string Ino = "int valor();\nvoid setup() { Serial.begin(115200); Serial.println(valor()); }\nvoid loop() { }\n";
        using var p = new Project("borrado", ("borrado.ino", Ino), ("aux.cpp", "int valor() { return 7; }\n"));
        var (first, _) = await p.CompileAsync();
        Assert.True(first.Success && !first.Quick, first.Error);

        // Sin aux.cpp, valor() no existe: arduino-cli no enlaza. La rápida no puede enlazar el aux.cpp.o que quedó en la carpeta de compilación.
        File.Delete(p.PathOf("aux.cpp"));
        var (second, log) = await p.CompileAsync();
        output.WriteLine(log);
        Assert.False(second.Success, "enlazó con el objeto de un fuente que ya no está");
    }
}
