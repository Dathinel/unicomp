// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

namespace Unicomp.Core.Code.MicroPython;

/// <summary>Los programas de MicroPython de un micro: una carpeta con <c>main.py</c> (y lo que importe) en vez de un sketch de Arduino.</summary>
public static class MicroPythonProject
{
    public const string MainFile = "main.py";

    /// <summary>Una carpeta con al menos un <c>.py</c> y ningún <c>.ino</c> es un programa de MicroPython.</summary>
    public static bool IsProject(string? folder) =>
        folder is { Length: > 0 } && Directory.Exists(folder)
        && Directory.EnumerateFiles(folder, "*.py", SearchOption.TopDirectoryOnly).Any()
        && !Directory.EnumerateFiles(folder, "*.ino", SearchOption.TopDirectoryOnly).Any();

    /// <summary>Un <c>main.py</c> de partida: parpadea el LED de la placa (G2) y dice por el REPL que corre.</summary>
    public static string Template => TemplateFor(2);

    /// <summary>El <c>main.py</c> de partida con el LED de otra placa (GP25 en la Pico).</summary>
    public static string TemplateFor(int led) =>
        $"from machine import Pin\nimport time\n\nled = Pin({led}, Pin.OUT)\nprint('Hola desde MicroPython')\nwhile True:\n    led.value(not led.value())\n    time.sleep_ms(500)\n";

    /// <summary>Crea la carpeta con su <c>main.py</c> si no existe; devuelve la carpeta.</summary>
    public static string Create(string folder, int led = 2)
    {
        Directory.CreateDirectory(folder);
        string main = Path.Combine(folder, MainFile);
        if (!File.Exists(main)) File.WriteAllText(main, TemplateFor(led), new System.Text.UTF8Encoding(false));
        return folder;
    }
}
