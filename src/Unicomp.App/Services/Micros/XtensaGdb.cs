// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Diagnostics;
using System.Globalization;
using System.Runtime.Versioning;
using System.Text;
using Unicomp.Core.Debug;

namespace Unicomp.App.Services.Micros;

/// <summary>
/// El gdb de Espressif para el ESP32 (diseno-micros-fisica.md §3.6): <c>xtensa-esp-elf-gdb</c>, que viene con el núcleo esp32 de
/// Arduino (<c>packages\esp32\tools\xtensa-esp-elf-gdb\&lt;versión&gt;</c>). Se usa la variante sin Python (no depende de qué Python
/// haya en el equipo) con la configuración del núcleo del ESP32 (<c>XTENSA_GNU_CONFIG</c> = <c>lib\xtensa_esp32.so</c>): sin ella gdb
/// espera los registros de otro Xtensa y no entiende al gdbstub de QEMU («Remote 'g' packet reply is too long»).
/// </summary>
[SupportedOSPlatform("windows")]
public static class XtensaGdb
{
    public const string Exe = "xtensa-esp-elf-gdb-no-python.exe";

    /// <summary>La carpeta del gdb más nuevo (la que tiene <c>bin\</c> y <c>lib\</c>) o null si no está.</summary>
    public static string? Find(string? arduinoConfig = null, string? localAppData = null)
    {
        foreach (string data in DataFolders(arduinoConfig, localAppData))
        {
            string tools = Path.Combine(data, "packages", "esp32", "tools", "xtensa-esp-elf-gdb");
            if (!Directory.Exists(tools)) continue;
            string? best = Directory.EnumerateDirectories(tools)
                .Where(d => File.Exists(Path.Combine(d, "bin", Exe)) && File.Exists(Path.Combine(d, "lib", "xtensa_esp32.so")))
                .OrderByDescending(d => Path.GetFileName(d), Comparer<string>.Create(CompareVersions)).FirstOrDefault();
            if (best is not null) return best;
        }
        return null;
    }

    /// <summary>Las carpetas de datos de arduino-cli: la de su configuración (<c>directories.data</c>) y la de siempre (Arduino15).</summary>
    public static IEnumerable<string> DataFolders(string? arduinoConfig, string? localAppData = null)
    {
        if (arduinoConfig is not null && File.Exists(arduinoConfig))
        {
            bool inDirectories = false;
            foreach (string raw in File.ReadLines(arduinoConfig))
            {
                string line = raw.TrimEnd();
                if (line.Length > 0 && !char.IsWhiteSpace(line[0])) inDirectories = line.StartsWith("directories:", StringComparison.Ordinal);
                else if (inDirectories && line.TrimStart().StartsWith("data:", StringComparison.Ordinal))
                {
                    string value = line.TrimStart()[5..].Trim().Trim('"', '\'');
                    if (value.Length > 0) yield return value;
                }
            }
        }
        yield return Path.Combine(localAppData ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Arduino15");
    }

    /// <summary>«17.1_20260402» frente a «16.2_20250324»: por números.</summary>
    internal static int CompareVersions(string? a, string? b)
    {
        static long[] Parts(string? s) => [.. (s ?? "").Split('.', '_', '-').Select(p => long.TryParse(p, NumberStyles.None, CultureInfo.InvariantCulture, out long v) ? v : 0)];
        long[] x = Parts(a), y = Parts(b);
        for (int i = 0; i < Math.Max(x.Length, y.Length); i++)
        {
            long u = i < x.Length ? x[i] : 0, v = i < y.Length ? y[i] : 0;
            if (u != v) return u.CompareTo(v);
        }
        return 0;
    }

    /// <summary>
    /// Arranca gdb con MI (dentro del Job Object de los micros: muere con Unicomp) y devuelve la sesión y el proceso. Su salida de
    /// errores se descarta (lo útil sale por MI).
    /// </summary>
    public static (GdbMiSession Session, Process Process) Start(string gdbFolder, McuJobObject? job = null)
    {
        var start = new ProcessStartInfo(Path.Combine(gdbFolder, "bin", Exe))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = gdbFolder,
        };
        foreach (string a in (string[])["--interpreter=mi3", "-nx", "-q"]) start.ArgumentList.Add(a);
        start.Environment["XTENSA_GNU_CONFIG"] = Path.Combine(gdbFolder, "lib", "xtensa_esp32.so");
        var process = Process.Start(start) ?? throw new InvalidOperationException("No se pudo lanzar gdb.");
        job?.TryAssign(process);
        process.ErrorDataReceived += (_, _) => { };
        process.BeginErrorReadLine();
        return (new GdbMiSession(process.StandardOutput, process.StandardInput), process);
    }
}
