// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text;
using Unicomp.App.Services.Micros;
using Unicomp.Core.Code;
using Xunit.Abstractions;

namespace Unicomp.App.Tests.Micros;

/// <summary>Se omite sin arduino-cli (no se instala nada en las pruebas).</summary>
public sealed class ArduinoToolchainFactAttribute : FactAttribute
{
    public ArduinoToolchainFactAttribute() => Skip = ArduinoToolchain.Detect() is null ? "sin arduino-cli" : null;
}

/// <summary>
/// La revisión ucrev1 (19-nov) de la compilación rápida: cada secuencia que describió la revisión, con arduino-cli de verdad y un
/// sketch pequeño (una compilación completa son ~15-25 s con el ESP32 ya en la caché de arduino-cli).
/// </summary>
[SupportedOSPlatform("windows")]
public sealed partial class CompilacionRapidaRevisionTests(ITestOutputHelper output)
{
    private const string Fqbn = "esp32:esp32:nodemcu-32s";

    private sealed class Project : IDisposable
    {
        private readonly string _root;

        public string Folder { get; }

        public string Build { get; }

        /// <summary>La carpeta de usuario de arduino-cli de esta prueba (con <c>libraries</c>): no se toca la del equipo.</summary>
        public string User => Path.Combine(_root, "usuario");

        public ArduinoCli Cli { get; }

        public Project(string name, params (string File, string Text)[] files)
        {
            var toolchain = ArduinoToolchain.Detect()!;
            _root = Path.Combine(Path.GetTempPath(), "unicomp-pruebas", "ucrev1", name);
            Folder = Path.Combine(_root, name);
            Build = ArduinoCli.IdeBuildFolder(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "arduino"), Folder);
            Clean();
            Directory.CreateDirectory(Folder);
            Directory.CreateDirectory(Path.Combine(User, "libraries"));
            foreach (var (file, text) in files) Write(file, text);
            // La configuración del equipo con otra carpeta de usuario: así la biblioteca de la prueba solo la ve esta compilación.
            string config = Path.Combine(_root, "arduino-cli.yaml");
            var lines = toolchain.ConfigFile is { } c ? File.ReadAllLines(c).ToList() : [];
            if (lines.FindIndex(l => l.TrimStart().StartsWith("user:", StringComparison.Ordinal)) is var at and >= 0) lines[at] = $"    user: {User}";
            else lines.AddRange(["directories:", $"    user: {User}"]);
            File.WriteAllLines(config, lines);
            Cli = new ArduinoCli(toolchain.Cli, Path.Combine(_root, "cache")) { ConfigFile = config };
        }

        public string PathOf(string file) => Path.Combine(Folder, file);

        public void Write(string file, string text) => File.WriteAllText(PathOf(file), text);

        public async Task<(CompileReport Report, string Log)> CompileAsync() => await Cli.CompileAsync(Folder, Fqbn);

        private void Clean()
        {
            foreach (string dir in new[] { _root, Build })
                for (int attempt = 0; Directory.Exists(dir); attempt++)
                    try { Directory.Delete(dir, recursive: true); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException && attempt < 10) { Thread.Sleep(1000); }
        }

        public void Dispose() => Clean();
    }

    private static bool Contains(string file, string text) =>
        File.ReadAllBytes(file).AsSpan().IndexOf(Encoding.ASCII.GetBytes(text)) >= 0;
}
