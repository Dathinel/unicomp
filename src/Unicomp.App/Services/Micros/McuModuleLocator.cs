// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

namespace Unicomp.App.Services.Micros;

/// <summary>
/// Dónde está el módulo del ESP32 (diseno-micros-fisica.md §2.4.6, «Dónde está el módulo»): la carpeta de Preferencias ›
/// Micros y física si contiene el exe; si no, <c>%UNICOMP_ENTORNO%\qemu-esp32\modulo\</c>; si no, <c>.entorno\qemu-esp32\modulo\</c>
/// del árbol de desarrollo buscado hacia arriba desde el exe. El <c>.paquete</c> de módulo irá primero cuando exista (sesión de Rodaje).
/// </summary>
public static class McuModuleLocator
{
    public const string Esp32Exe = "unicomp-mcu-esp32.exe";

    /// <summary>La carpeta del módulo dentro de un <c>.entorno</c>.</summary>
    public static readonly string EntornoSubfolder = Path.Combine("qemu-esp32", "modulo");

    /// <summary>La ruta del exe, o null si no está en ningún sitio.</summary>
    public static string? FindEsp32(string? preferencesFolder, string? entorno = null, string? startFolder = null)
    {
        // Una rama que prueba parches nuevos del módulo lo deja en otra carpeta (compilar-qemu-esp32.ps1 -Modulo) y la nombra en
        // UNICOMP_MODULO_ESP32: manda tras Preferencias, salvo que quien llama dé su propio .entorno.
        string? branch = entorno is null ? Environment.GetEnvironmentVariable("UNICOMP_MODULO_ESP32") : null;
        if (string.IsNullOrWhiteSpace(preferencesFolder) && branch is { Length: > 0 } && File.Exists(Path.Combine(branch.Trim(), Esp32Exe))) return Path.Combine(branch.Trim(), Esp32Exe);
        foreach (string folder in Candidates(preferencesFolder, entorno ?? Environment.GetEnvironmentVariable("UNICOMP_ENTORNO"), startFolder ?? AppContext.BaseDirectory))
        {
            string exe = Path.Combine(folder, Esp32Exe);
            if (File.Exists(exe)) return exe;
        }
        return null;
    }

    /// <summary>
    /// El sketch de la estación (estacion_meteo.ino) para la autoprueba y las pruebas con QEMU: <c>UNICOMP_ESTACION_FIRMWARE</c> o,
    /// si no está, <c>estacion\estacion_meteo</c> del <c>.entorno</c> (un enlace o una copia de la carpeta del firmware, fuera de git).
    /// Null si no hay ninguno: la autoprueba y las pruebas lo dicen y se omiten.
    /// </summary>
    public static string? StationSketch(string? entorno = null, string? startFolder = null)
    {
        if (Environment.GetEnvironmentVariable("UNICOMP_ESTACION_FIRMWARE") is { Length: > 0 } set) return set;
        entorno ??= Environment.GetEnvironmentVariable("UNICOMP_ENTORNO");
        var roots = new List<string>();
        if (!string.IsNullOrWhiteSpace(entorno)) roots.Add(entorno.Trim());
        for (var dir = new DirectoryInfo(startFolder ?? AppContext.BaseDirectory); dir is not null; dir = dir.Parent) roots.Add(Path.Combine(dir.FullName, ".entorno"));
        return roots.Select(r => Path.Combine(r, "estacion", "estacion_meteo")).FirstOrDefault(Directory.Exists);
    }

    /// <summary>Las carpetas en el orden en que se miran.</summary>
    public static IEnumerable<string> Candidates(string? preferencesFolder, string? entorno, string startFolder)
    {
        if (!string.IsNullOrWhiteSpace(preferencesFolder)) yield return preferencesFolder.Trim();
        if (!string.IsNullOrWhiteSpace(entorno)) yield return Path.Combine(entorno.Trim(), EntornoSubfolder);
        for (var dir = new DirectoryInfo(startFolder); dir is not null; dir = dir.Parent)
        {
            string candidate = Path.Combine(dir.FullName, ".entorno", EntornoSubfolder);
            if (Directory.Exists(candidate)) yield return candidate;
        }
    }
}
