// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Runtime.Versioning;

namespace Unicomp.App.Services.Micros;

/// <summary>
/// El gdb del RP2040 (F10): <c>arm-none-eabi-gdb</c> de la cadena pqt-gcc que trae el núcleo rp2040:rp2040 de Arduino-Pico
/// (<c>packages\rp2040\tools\pqt-gcc\&lt;versión&gt;\bin</c>; GPL-3, herramienta externa que Unicomp no redistribuye: ver legal.md). Se
/// busca en <c>UNICOMP_ARM_GDB</c> y en las carpetas de datos de arduino-cli (la de su configuración y Arduino15).
/// </summary>
[SupportedOSPlatform("windows")]
public static class ArmGdb
{
    public const string Exe = "arm-none-eabi-gdb.exe";

    /// <summary>La ruta del exe, o null si no está.</summary>
    public static string? Find(string? arduinoConfig = null, string? localAppData = null)
    {
        if (Environment.GetEnvironmentVariable("UNICOMP_ARM_GDB") is { Length: > 0 } set && File.Exists(set)) return set;
        foreach (string data in XtensaGdb.DataFolders(arduinoConfig, localAppData))
        {
            foreach (string tools in new[] { Path.Combine(data, "packages", "rp2040", "tools", "pqt-gcc"), Path.Combine(data, "packages", "STMicroelectronics", "tools", "xpack-arm-none-eabi-gcc") })
            {
                if (!Directory.Exists(tools)) continue;
                string? best = Directory.EnumerateDirectories(tools).Select(d => Path.Combine(d, "bin", Exe)).Where(File.Exists)
                    .OrderByDescending(p => Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(p))), Comparer<string?>.Create(XtensaGdb.CompareVersions)).FirstOrDefault();
                if (best is not null) return best;
            }
        }
        return null;
    }
}
