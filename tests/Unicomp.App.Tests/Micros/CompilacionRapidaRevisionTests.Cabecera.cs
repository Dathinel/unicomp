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
    /// Un encabezado de biblioteca editado a mano se ve en la rápida: el .o del sketch se compila de verdad cada vez (sin cabecera
    /// precompilada que pueda quedarse con la constante vieja). El del propio sketch no llega aquí: arduino-cli lo copia con un
    /// <c>#line</c> delante y la rápida lo rechaza.
    /// </summary>
    [ArduinoToolchainFact]
    public async Task Cambiar_un_encabezado_de_una_biblioteca_se_ve_en_la_rapida()
    {
        const string Ino = "#include <MiLib.h>\nvoid setup() {\n  Serial.begin(115200);\n  Serial.println(MARCA);\n}\nvoid loop() {\n  delay(1);\n}\n";
        using var p = new Project("cabecera", ("cabecera.ino", Ino));
        string library = Path.Combine(p.User, "libraries", "MiLib"), header = Path.Combine(library, "src", "MiLib.h");
        Directory.CreateDirectory(Path.GetDirectoryName(header)!);
        File.WriteAllText(Path.Combine(library, "library.properties"), "name=MiLib\nversion=1.0.0\nauthor=prueba\nmaintainer=prueba\nsentence=prueba\nparagraph=prueba\ncategory=Other\nurl=http://localhost\narchitectures=*\n");
        static string Header(int n) => $"#pragma once\n#define MARCA \"marca-{n:00}\"\n";
        File.WriteAllText(header, Header(1));
        var (first, _) = await p.CompileAsync();
        Assert.True(first.Success && !first.Quick, first.Error);
        string elf = Path.Combine(p.Build, "cabecera.ino.elf");
        Assert.True(Contains(elf, "marca-01"));

        File.WriteAllText(header, Header(2));
        File.SetLastWriteTimeUtc(header, DateTime.UtcNow.AddSeconds(10));
        p.Write("cabecera.ino", Ino.Replace("delay(1)", "delay(2)", StringComparison.Ordinal));
        var (quick, log) = await p.CompileAsync();
        output.WriteLine(log);
        Assert.True(quick.Success && quick.Quick, quick.Error);
        Assert.True(Contains(elf, "marca-02"), "la rápida enlazó el sketch con la constante vieja del encabezado");
        Assert.False(Contains(elf, "marca-01"), "la rápida enlazó el sketch con la constante vieja del encabezado");
    }
}
