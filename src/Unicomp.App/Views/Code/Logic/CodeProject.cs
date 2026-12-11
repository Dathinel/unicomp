// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Code;

namespace Unicomp.App.Views.Code.Logic;

/// <summary>
/// El proyecto de un micro en la pestaña Código (diseno-micros-fisica.md §3.1), sin WinUI: dónde está su carpeta de verdad
/// (la del disco si está enlazado, la de trabajo si va dentro del montaje), crearlo, meterlo en el montaje o sacarlo a una
/// carpeta, y las placas que se ofrecen.
/// </summary>
public static class CodeProject
{
    /// <summary>Las placas de serie de la lista (las del catálogo); el resto llega de <c>arduino-cli board listall</c>.</summary>
    public static IReadOnlyList<(string Name, string Fqbn)> DefaultBoards { get; } =
    [
        ("ESP32 Dev Module", "esp32:esp32:esp32"),
        ("NodeMCU-32S", "esp32:esp32:nodemcu-32s"),
        ("Pico (RP2040)", "rp2040:rp2040:rpipico"),
        ("Blue Pill (STM32F103C8)", Services.Micros.ArduinoCli.Stm32BluePill),
        ("Nucleo F401RE", Services.Micros.ArduinoCli.Stm32Nucleo),
    ];

    /// <summary>
    /// La carpeta donde se edita y compila el programa: la enlazada tal cual, o la de dentro del montaje sacada a
    /// <paramref name="workRoot"/> (solo la primera vez: lo que haya allí es lo último que se escribió).
    /// </summary>
    public static string Folder(string firmware, string workRoot, CodeWorkspace workspace)
    {
        ArgumentException.ThrowIfNullOrEmpty(firmware);
        ArgumentNullException.ThrowIfNull(workspace);
        if (!CodeWorkspace.IsEmbedded(firmware)) return Path.GetFullPath(File.Exists(firmware) ? Path.GetDirectoryName(firmware)! : firmware);
        string folder = Path.GetFullPath(Path.Combine(workRoot, firmware.Replace('/', Path.DirectorySeparatorChar)));
        return Directory.Exists(folder) ? folder : workspace.Materialize(workRoot, firmware);
    }

    /// <summary>Un programa nuevo dentro del montaje para el micro, con el sketch vacío de Arduino; devuelve su <c>Firmware</c>.</summary>
    public static string CreateEmbedded(CodeWorkspace workspace, string reference)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        string name = SketchFiles.ValidName("programa_" + reference.ToLowerInvariant());
        string firmware = CodeWorkspace.EmbeddedPath(reference, name);
        if (!workspace.Files(firmware).Any())
            workspace.SetFile(firmware, name + ".ino", System.Text.Encoding.UTF8.GetBytes(SketchFiles.Template.Replace("\n", "\r\n", StringComparison.Ordinal)));
        return firmware;
    }

    /// <summary>Un programa de MicroPython nuevo dentro del montaje (su <c>main.py</c> de plantilla); devuelve su <c>Firmware</c>.</summary>
    public static string CreateEmbeddedPython(CodeWorkspace workspace, string reference, int led = 2)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        string firmware = CodeWorkspace.EmbeddedPath(reference, SketchFiles.ValidName("micropython_" + reference.ToLowerInvariant()));
        if (!workspace.Files(firmware).Any())
            workspace.SetFile(firmware, Unicomp.Core.Code.MicroPython.MicroPythonProject.MainFile, System.Text.Encoding.UTF8.GetBytes(Unicomp.Core.Code.MicroPython.MicroPythonProject.TemplateFor(led)));
        return firmware;
    }

    /// <summary>Copia un sketch enlazado dentro del montaje (con el nombre de su carpeta) y devuelve el <c>Firmware</c> nuevo.</summary>
    public static string Embed(CodeWorkspace workspace, string reference, string folder)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        string firmware = CodeWorkspace.EmbeddedPath(reference, Path.GetFileName(folder.TrimEnd(Path.DirectorySeparatorChar)));
        workspace.Capture(folder, firmware);
        return firmware;
    }

    /// <summary>
    /// Saca un sketch de dentro a <paramref name="parent"/>\&lt;nombre&gt; (Arduino exige que la carpeta se llame como el .ino) y
    /// devuelve esa carpeta; no pisa una carpeta que ya tenga archivos.
    /// </summary>
    public static string Extract(CodeWorkspace workspace, string firmware, string parent, string name)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        name = SketchFiles.ValidName(name);
        string folder = Path.Combine(parent, name);
        if (Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any())
            throw new IOException($"La carpeta «{folder}» ya existe y no está vacía.");
        Directory.CreateDirectory(folder);
        string oldName = firmware.TrimEnd('/')[(firmware.TrimEnd('/').LastIndexOf('/') + 1)..];
        foreach (var (relative, data) in workspace.Files(firmware))
        {
            // El .ino principal toma el nombre nuevo de la carpeta.
            string target = string.Equals(relative, oldName + ".ino", StringComparison.OrdinalIgnoreCase) ? name + ".ino" : relative;
            string path = Path.Combine(folder, target.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, data);
        }

        return folder;
    }

    /// <summary>El nombre que se enseña: «estacion_meteo (dentro del montaje)» o «estacion_meteo — D:\…».</summary>
    public static string Describe(string firmware)
    {
        ArgumentNullException.ThrowIfNull(firmware);
        string trimmed = firmware.TrimEnd('/', Path.DirectorySeparatorChar);
        string name = trimmed[(trimmed.LastIndexOfAny(['/', Path.DirectorySeparatorChar]) + 1)..];
        return CodeWorkspace.IsEmbedded(firmware) ? $"{name} (dentro del montaje)" : $"{name} — {Path.GetDirectoryName(trimmed)}";
    }

    /// <summary>Un archivo nuevo del sketch: solo .h, .hpp, .c y .cpp (o .ino de pestaña), con nombre válido y que no exista.</summary>
    public static string? NewFileError(string folder, string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        string ext = Path.GetExtension(name).ToLowerInvariant();
        if (ext is not (".h" or ".hpp" or ".c" or ".cpp" or ".ino")) return "Tiene que acabar en .h, .hpp, .c, .cpp o .ino";
        string stem = Path.GetFileNameWithoutExtension(name);
        if (stem.Length == 0 || SketchFiles.ValidName(stem) != stem) return "Solo letras, cifras y «_», sin empezar por cifra";
        if (File.Exists(Path.Combine(folder, name))) return $"Ya hay un «{name}»";
        return null;
    }
}
