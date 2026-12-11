// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.App.Services.Micros;
using Unicomp.Core.Progress;

namespace Unicomp.App.Tests.Micros;

public sealed partial class CompilacionRapidaRevisionTests
{
    /// <summary>Las fases de la compilación completa, leídas de lo que arduino-cli va dejando en la carpeta de compilación.</summary>
    [Fact]
    public void The_phase_of_a_full_compile_is_read_from_the_files_the_build_leaves()
    {
        string dir = Scratch("fases_completa"), build = Path.Combine(dir, "build");
        Directory.CreateDirectory(Path.Combine(build, "sketch"));
        var since = DateTime.UtcNow.AddSeconds(-1);
        void Make(string file) => File.WriteAllText(Path.Combine(build, file), "x");
        Assert.Null(BuildWatcher.PhaseOf(build, "x", since));
        Make(Path.Combine("sketch", "x.ino.cpp"));
        Assert.Equal("completa.compilar", BuildWatcher.PhaseOf(build, "x", since));
        Make("x.ino.map");
        Assert.Equal("completa.enlazar", BuildWatcher.PhaseOf(build, "x", since));
        Make("x.ino.elf");
        Assert.Equal("completa.imagen", BuildWatcher.PhaseOf(build, "x", since));
        // Lo de una compilación de antes no cuenta.
        Assert.Null(BuildWatcher.PhaseOf(build, "x", DateTime.UtcNow.AddMinutes(1)));
        Directory.Delete(dir, recursive: true);
    }

    /// <summary>
    /// Ucrev: toda operación larga enseña su avance. Con un arduino-cli falso que va dejando los archivos de cada fase en su carpeta de
    /// compilación, la barra pasa por todas las fases con porcentajes distintos y crecientes y termina en 100 %.
    /// </summary>
    [Fact]
    public async Task A_full_compile_reports_every_phase_with_growing_percentages_ending_in_one_hundred()
    {
        using var f = new FakeCli("progreso", 1, script: me =>
        {
            string b = me.Build, name = "progreso";
            string[] pause = ["ping -n 3 127.0.0.1 >nul"];
            return
            [
                "@echo off",
                $"md \"{b}\\sketch\" 2>nul",
                $"echo x>\"{b}\\sketch\\{name}.ino.cpp\"",
                .. pause, $"echo x>\"{b}\\sketch\\{name}.ino.cpp.o\"",
                .. pause, $"echo x>\"{b}\\{name}.ino.map\"",
                .. pause, $"echo x>\"{b}\\{name}.ino.elf\"",
                .. pause,
                "echo {\"success\":true,\"builder_result\":{\"build_path\":\"" + b.Replace(Path.DirectorySeparatorChar, '/') + "\"}}",
                "exit /b 0",
            ];
        });
        using var progress = new OperationProgress("Compilando", CompilePlans.Verify);
        var seen = new List<(string Key, double Fraction)>();
        progress.Changed += () =>
        {
            var snapshot = progress.Snapshot();
            lock (seen) seen.Add((snapshot.PhaseKey, snapshot.Fraction!.Value));
        };

        var (report, _) = await f.Cli.CompileAsync(f.Folder, Fqbn, false, progress);
        Assert.True(report.Success, report.Error);
        progress.Finish(true);

        (string Key, double Fraction)[] steps;
        lock (seen) steps = [.. seen];
        output.WriteLine(string.Join("\n", steps.Select(s => $"{s.Fraction:P0} {s.Key}")));
        Assert.Equal(steps.Select(s => s.Fraction).Order(), steps.Select(s => s.Fraction));
        Assert.True(steps.Select(s => s.Fraction).Distinct().Count() >= 4, "la barra tomó menos de 4 valores distintos");
        Assert.Equal(1.0, steps[^1].Fraction);
        var keys = steps.Select(s => s.Key).Where(k => k.Length > 0).Distinct().ToList();
        Assert.Equal(["compilar.preparar", "completa.bibliotecas", "completa.compilar", "completa.enlazar", "completa.imagen"], keys);
    }
}
