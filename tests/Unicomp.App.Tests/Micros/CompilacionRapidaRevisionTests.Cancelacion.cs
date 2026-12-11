// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.App.Services.Micros;
using Unicomp.Core.Cosim;

namespace Unicomp.App.Tests.Micros;

public sealed partial class CompilacionRapidaRevisionTests
{
    private static string Scratch(string name)
    {
        string dir = Path.Combine(Path.GetTempPath(), "unicomp-pruebas", "ucrev2", name);
        if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        Directory.CreateDirectory(dir);
        return dir;
    }

    /// <summary>
    /// Un «arduino-cli» falso (un .cmd que espera <paramref name="seconds"/> s y apunta su entrada y su salida en <c>registro.txt</c>) y un
    /// sketch de verdad (solo el .ino), sin toolchain: lo justo para probar el orden de las compilaciones y su limpieza.
    /// </summary>
    private sealed class FakeCli : IDisposable
    {
        public string Root { get; }

        public string Folder { get; }

        public string Log => Path.Combine(Root, "registro.txt");

        public string Cache { get; }

        /// <summary>La carpeta de compilación del sketch (la de arduino-cli, que es donde mira IdeBuild).</summary>
        public string Build { get; }

        public string Merged => Path.Combine(Build, Path.GetFileName(Folder) + ".ino.merged.bin");

        public ArduinoCli Cli { get; }

        /// <summary>
        /// <paramref name="instance"/>: el nombre de la carpeta de pruebas (para varias copias del mismo sketch); <paramref name="sharedCache"/>:
        /// la caché de imágenes, común a varias copias; <paramref name="script"/>: las líneas del .cmd si no es el de esperar y fallar.
        /// </summary>
        public FakeCli(string name, int seconds, string? instance = null, string? sharedCache = null, Func<FakeCli, string[]>? script = null)
        {
            Root = Scratch(instance ?? name);
            Cache = sharedCache ?? Path.Combine(Root, "cache");
            Folder = Path.Combine(Root, name);
            Directory.CreateDirectory(Folder);
            File.WriteAllText(Path.Combine(Folder, name + ".ino"), "void setup() {}\nvoid loop() {}\n");
            Build = ArduinoCli.IdeBuildFolder(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "arduino"), Folder);
            if (Directory.Exists(Build)) Directory.Delete(Build, recursive: true);
            string exe = Path.Combine(Root, "arduino-cli-falso.cmd");
            string[] lines = script?.Invoke(this) ?? ["@echo off", "echo S>>\"%~dp0registro.txt\"", $"ping -n {seconds + 1} 127.0.0.1 >nul", "echo E>>\"%~dp0registro.txt\"", "exit /b 1"];
            File.WriteAllText(exe, string.Join("\r\n", lines) + "\r\n");
            Cli = new ArduinoCli(exe, Cache);
        }

        /// <summary>Un merged.bin de 4 MiB, como el que deja el paso de imagen antes del de tamaño.</summary>
        public void LeaveImage()
        {
            Directory.CreateDirectory(Build);
            using var f = File.Create(Merged);
            f.SetLength(McuOpenOptions.FlashBytes);
        }

        public void Dispose()
        {
            if (Directory.Exists(Build)) Directory.Delete(Build, recursive: true);
            if (Directory.Exists(Root)) Directory.Delete(Root, recursive: true);
        }
    }

    /// <summary>
    /// La revisión ucrev3 (20-nov), hallazgo 1: cancelar una compilación después de generar el merged.bin (y lo mismo el tiempo agotado
    /// o una excepción) no deja esa imagen para que IdeBuild la dé por buena.
    /// </summary>
    [Fact]
    public async Task Cancelar_una_compilacion_no_deja_su_imagen_para_la_siguiente()
    {
        using var f = new FakeCli("cancelar", seconds: 20);
        f.LeaveImage();
        using var cancel = new CancellationTokenSource();
        var running = f.Cli.CompileAsync(f.Folder, Fqbn, cancel.Token);
        await Task.Delay(1500);
        Assert.True(File.Exists(f.Merged));
        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);
        Assert.False(File.Exists(f.Merged), "la compilación cancelada dejó su merged.bin");
    }
}
