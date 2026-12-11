// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.App.Services.Micros;
using Unicomp.App.Services.Settings;

namespace Unicomp.App.Views.Preferences.Logic;

/// <summary>
/// Lo que edita el diálogo de Preferencias (diseno.md §3.9): trabaja sobre un <see cref="AppSettings.Clone"/> y Guardar
/// copia solo estos campos a los ajustes vivos (la ventana, los paneles, los recientes y lo del primer arranque no se tocan).
/// </summary>
public static class PreferencesDraft
{
    public static IReadOnlyList<(string Setting, string Label)> ThemeChoices { get; } =
    [
        (AppSettings.GraphiteTheme, "Grafito"), (AppSettings.LightTheme, "Claro"),
        (AppSettings.FollowWindowsTheme, "Seguir a Windows"), (AppSettings.HighContrastTheme, "Alto contraste"),
        (AppSettings.CreamTheme, "Crema"), (AppSettings.MidnightTheme, "Medianoche"),
    ];

    public static IReadOnlyList<(string Label, double Speed)> Speeds { get; } =
        [("Tiempo real", 1), ("Lento (×0,1)", 0.1), ("Lo más rápido posible", 0)];

    public static IReadOnlyList<(string Label, CanvasView View)> Views { get; } =
        [("Montaje", CanvasView.Assembly), ("Esquema", CanvasView.Schematic), ("Dividido", CanvasView.Split)];

    /// <summary>La velocidad más cercana de <see cref="Speeds"/>, por si el archivo trae otra.</summary>
    public static int SpeedIndex(double speed)
    {
        int best = 0;
        for (int i = 1; i < Speeds.Count; i++)
        {
            if (Math.Abs(Speeds[i].Speed - speed) < Math.Abs(Speeds[best].Speed - speed))
            {
                best = i;
            }
        }

        return best;
    }

    /// <summary>Lo que dice Preferencias › Micros y física bajo la carpeta del módulo: dónde lo encontró, o que falta.</summary>
    public static string ModuleStatus(string? folder, string? found)
    {
        bool chosen = !string.IsNullOrWhiteSpace(folder);
        if (chosen && found is not null && string.Equals(Path.GetDirectoryName(found), folder!.Trim().TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
            return "Módulo encontrado en esta carpeta.";
        string? missing = chosen ? "En esa carpeta no está unicomp-mcu-esp32.exe" : null;
        return found is null
            ? $"{missing ?? "No se encuentra el módulo del ESP32"}: sin él, los micros con firmware no se emulan. Es una descarga aparte, fuera del instalador."
            : missing is null ? $"Se usa el módulo de {found}." : $"{missing}; se usa el de {found}.";
    }

    /// <summary>Lo que dice Preferencias › Herramientas externas bajo OpenSCAD: cuál se usa, o que falta.</summary>
    public static string OpenScadStatus(string? chosen, string? found) =>
        found is null
            ? $"{(string.IsNullOrWhiteSpace(chosen) ? "No se encuentra OpenSCAD" : "Ahí no está openscad.exe")}: descárguelo de openscad.org (libre) o indique dónde está. Sin él, las piezas de .scad se ven con su última malla y no cambian de medida."
            : $"Las piezas de .scad se generan con {found}.";

    /// <summary>Lo que dice Preferencias › Micros y física bajo arduino-cli: cuál se usa, o que falta.</summary>
    /// <summary>
    /// Qué cadena de Arduino se usa (F2.6): de dónde salió, con qué configuración y si hay autocompletado (servidor de lenguaje y
    /// clangd) y formato (clang-format) a su lado.
    /// </summary>
    public static string CliStatus(string? chosen, ArduinoToolchain? found)
    {
        if (found is null)
            return $"{(string.IsNullOrWhiteSpace(chosen) ? "No se encuentra arduino-cli" : "Ahí no está arduino-cli.exe")}: instala el Arduino IDE 2 (lo trae dentro y se reutilizan sus placas y bibliotecas) o indica dónde está. Sin él no se compila el firmware.";
        var extras = new List<string>();
        extras.Add(found.HasLanguageServer ? "autocompletado con clangd" : "sin autocompletado de clangd (falta arduino-language-server o clangd a su lado)");
        if (found.ClangFormat is null) extras.Add("sin clang-format");
        string config = found.ConfigFile is { } c ? $", configuración «{c}»" : "";
        return $"Se compila con {found.Describe()}{config}; {string.Join(", ", extras)}.";
    }

    public static void Commit(AppSettings draft, AppSettings target)
    {
        ArgumentNullException.ThrowIfNull(draft);
        ArgumentNullException.ThrowIfNull(target);
        target.Theme = draft.Theme;
        target.AccentColor = draft.AccentColor;
        target.UiScale = draft.UiScale;
        target.StudentName = draft.StudentName;
        target.Subject = draft.Subject;
        target.ShowStartPage = draft.ShowStartPage;
        target.DefaultView = draft.DefaultView;
        target.ShowGrid = draft.ShowGrid;
        target.ShowPinLabels = draft.ShowPinLabels;
        target.AnimateFlow = draft.AnimateFlow;
        target.Presentation = draft.Presentation;
        target.OpenBenchOnMeasure = draft.OpenBenchOnMeasure;
        target.SimulationStepMicros = draft.SimulationStepMicros;
        target.SimulationSpeed = draft.SimulationSpeed;
        target.Sound = draft.Sound;
        target.Esp32ModuleFolder = draft.Esp32ModuleFolder;
        target.ArduinoCli = draft.ArduinoCli;
        target.OpenScad = draft.OpenScad;
        target.Blender = draft.Blender;
        target.AutosaveMinutes = draft.AutosaveMinutes;
        target.CheckForUpdates = draft.CheckForUpdates;
        target.DefaultBoard = draft.DefaultBoard;
        target.TeamAlias = draft.TeamAlias;
        target.TeamColor = draft.TeamColor;
        target.TeamInitials = draft.TeamInitials;
        target.AgentGate = draft.AgentGate && draft.AgentTokenHash is not null;
        target.AgentTokenHash = draft.AgentTokenHash;
        target.AgentFolders = [.. draft.AgentFolders];
        target.Normalize();
    }
}
