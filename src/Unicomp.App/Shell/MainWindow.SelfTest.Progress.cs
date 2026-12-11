// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Microsoft.UI.Xaml;
using Unicomp.App.Services.Micros;
using Unicomp.Core.Progress;

namespace Unicomp.App.Shell;

/// <summary>
/// Autoprueba de la barra de progreso (diseno-progreso.md): compila un sketch pequeño por la misma barra que Verificar y mira el
/// InfoBar mientras corre: la barra tiene que ser determinada (no una rueda ni una barra indeterminada), tomar al menos 4 valores
/// distintos y crecientes, ofrecer Cancelar, y la operación tiene que terminar en 100 %. Sin arduino-cli, la línea dice que se omitió.
/// </summary>
internal sealed partial class MainWindow
{
    private async Task<string> SelfTestProgressAsync(string dist)
    {
        var toolchain = ArduinoToolchain.Detect();
        if (toolchain is null || _services is not { } services) return "progreso: omitida, falta arduino-cli\n";
        string name = "progreso_prueba", folder = Path.Combine(dist, "autoprueba-progreso", name);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, name + ".ino"), "void setup() { Serial.begin(115200); }\nvoid loop() { delay(10); }\n");
        var cli = new ArduinoCli(toolchain.Cli, Path.Combine(dist, "autoprueba-progreso", "cache")) { ConfigFile = toolchain.ConfigFile };
        for (int i = 0; i < 10 && Notification.IsOpen; i++) CloseNotification();

        var seen = new List<double>();
        bool cancelShown = false, indeterminate = false;
        string lastLine = "";
        var work = services.Progress.RunAsync("Compilando la prueba", CompilePlans.Verify, p => cli.CompileAsync(folder, "esp32:esp32:nodemcu-32s", false, p, p.Cancellation));
        while (!work.IsCompleted)
        {
            if (NotificationProgress.Visibility == Visibility.Visible)
            {
                if (NotificationProgressBar.IsIndeterminate) indeterminate = true;
                else if (seen.Count == 0 || NotificationProgressBar.Value > seen[^1]) seen.Add(NotificationProgressBar.Value);
                cancelShown |= NotificationSecondaryButton.Visibility == Visibility.Visible;
                lastLine = NotificationProgressText.Text;
            }

            await Task.Delay(100);
        }

        var (report, _) = await work;
        var last = services.Progress.Last;
        bool ok = report.Success && seen.Count >= 4 && !indeterminate && cancelShown && last is { Succeeded: true, Fraction: 1.0 };
        if (!ok)
            throw new InvalidDataException($"Autoprueba: progreso: compiló {report.Success} ({report.Error}), la barra tomó {seen.Count} valores ({string.Join(" ", seen.Select(v => v.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)))}), indeterminada {indeterminate}, Cancelar {cancelShown}, final {last?.Fraction:P0}, última línea «{lastLine}».");
        // Revisión ucrev4: una tarea que devuelve false (Verificar con errores) no acaba en 100 % ni como buena.
        await services.Progress.RunAsync("Una tarea que falla", CompilePlans.Verify, _ => Task.FromResult(false));
        if (services.Progress.Last is not { Succeeded: false } failed || failed.Fraction >= 1)
            throw new InvalidDataException($"Autoprueba: progreso: una tarea que devolvió false acabó como buena ({services.Progress.Last?.Fraction:P0}).");
        Directory.Delete(Path.Combine(dist, "autoprueba-progreso"), recursive: true);
        return $"progreso: la compilación enseñó una barra determinada con {seen.Count} valores crecientes ({seen[0]:P0} a {seen[^1]:P0}), con Cancelar, y acabó en {last!.Fraction:P0} («{lastLine}»); una tarea que devuelve false no acaba como buena\n";
    }
}
