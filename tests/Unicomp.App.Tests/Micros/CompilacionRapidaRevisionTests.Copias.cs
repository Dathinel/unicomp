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
    /// La revisión ucrev4 (20-nov), hallazgo 5: varias copias del mismo sketch (misma imagen en la caché por contenido) terminan a la vez
    /// y publican en la misma caché sin pisarse el temporal: todas dan por buena la compilación y la caché queda completa (imagen, ELF y
    /// carpeta) y sin restos.
    /// </summary>
    [Fact]
    public async Task Varias_copias_del_mismo_sketch_publican_a_la_vez_en_la_misma_cache()
    {
        string cache = Scratch("copias_cache");
        var copies = new List<FakeCli>();
        try
        {
            for (int i = 0; i < 8; i++)
            {
                var copy = new FakeCli("copia", 1, instance: $"copia{i}", sharedCache: cache, script: me =>
                [
                    "@echo off",
                    "echo {\"success\":true,\"builder_result\":{\"build_path\":\"" + me.Build.Replace(Path.DirectorySeparatorChar, '/') + "\"}}",
                    "exit /b 0",
                ]);
                copies.Add(copy);
                copy.LeaveImage();
                File.WriteAllText(Path.Combine(copy.Build, "copia.ino.elf"), "elf");
            }

            var results = await Task.WhenAll(copies.Select(c => Task.Run(() => c.Cli.BuildAsync(c.Folder, Fqbn)))).WaitAsync(TimeSpan.FromSeconds(60));
            Assert.All(results, r => Assert.True(r.Ok, r.Message));
            string image = Assert.Single(Directory.EnumerateFiles(cache, "copia-*.bin"));
            Assert.True(File.Exists(Path.ChangeExtension(image, ".elf")) && File.Exists(Path.ChangeExtension(image, ".elf") + ".carpeta"));
            Assert.DoesNotContain(Directory.EnumerateFileSystemEntries(cache), e => e.EndsWith(".tmp", StringComparison.Ordinal) || Path.GetFileName(e).StartsWith(".tmp", StringComparison.Ordinal));
        }
        finally
        {
            foreach (var c in copies) c.Dispose();
            if (Directory.Exists(cache)) Directory.Delete(cache, recursive: true);
        }
    }
}
