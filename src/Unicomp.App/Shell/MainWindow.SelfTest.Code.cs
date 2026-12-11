// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Diagnostics;
using System.Text;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Automation.Text;
using Unicomp.App.Services.Micros;
using Unicomp.App.Views.Canvas;
using Unicomp.App.Views.Code.Logic;
using Unicomp.Core.Code;

namespace Unicomp.App.Shell;

/// <summary>
/// Autoprueba F2 (diseno-micros-fisica.md §8.3 y ronda F2): la pestaña Código con el programa de la estación (una copia en
/// los datos de la autoprueba, nunca el original): Narrador lee la línea por UI Automation, el IME tiene su contexto de TSF, los
/// presupuestos del editor con 10 000 líneas (cuadros al desplazar y milisegundos por tecla) y un error de sintaxis escrito en
/// el editor sale subrayado en su línea del .ino tras compilar con arduino-cli. Sin arduino-cli o sin el sketch, la parte de
/// compilar se omite y lo dice.
/// </summary>
internal sealed partial class MainWindow
{
    private async Task<string> SelfTestCodeAsync(string dist)
    {
        var session = Session!;
        var es = Unicomp.Core.Mechanics.SpanishNumbers.Culture;
        string? station = McuModuleLocator.StationSketch();
        string work = Path.Combine(dist, "autoprueba-datos", "codigo", "estacion_meteo");
        bool canCompile = ArduinoCli.Find(_settings.Current.ArduinoCli) is not null && station is not null && File.Exists(Path.Combine(station, "estacion_meteo.ino"));
        if (station is not null && File.Exists(Path.Combine(station, "estacion_meteo.ino")))
        {
            // Siempre la misma carpeta: arduino-cli guarda su compilación por la ruta del sketch y la siguiente vez es incremental.
            Directory.CreateDirectory(work);
            File.Copy(Path.Combine(station, "estacion_meteo.ino"), Path.Combine(work, "estacion_meteo.ino"), overwrite: true);
        }
        else
        {
            Directory.CreateDirectory(work);
            File.WriteAllText(Path.Combine(work, "estacion_meteo.ino"), SketchFiles.Template);
        }

        string micro = MicroBench.Target(session.Views.Circuit, session.Views.Catalog, null, null) ?? throw new InvalidDataException("Autoprueba: no hay ESP32 para la pestaña Código.");
        session.SetFirmware(micro, work);
        EnsureMicros(session);
        Invoke("view.code");
        await Task.Delay(600);
        var code = Canvas.Code;
        var editor = code.Editor;
        if (editor.File is not { } file || file.Name != "estacion_meteo.ino")
            throw new InvalidDataException($"Autoprueba: la pestaña Código no abrió estacion_meteo.ino de {micro} (abrió {editor.File?.Name ?? "nada"}).");

        // Narrador: el patrón de texto del editor da la línea del cursor (lo que lee al bajar con la flecha).
        editor.Reveal(new TextPosition(9, 0));
        var peer = FrameworkElementAutomationPeer.CreatePeerForElement(editor);
        if (peer.GetPattern(PatternInterface.Text) is not ITextProvider text)
            throw new InvalidDataException("Autoprueba: el editor no ofrece el patrón de texto de UI Automation.");
        var range = text.GetSelection()[0];
        range.ExpandToEnclosingUnit(TextUnit.Line);
        string spoken = range.GetText(-1).TrimEnd('\n');
        if (spoken != file.Document.GetLine(9))
            throw new InvalidDataException($"Autoprueba: Narrador leería «{spoken}» en la línea 10 y la línea es «{file.Document.GetLine(9)}».");
        range.Move(TextUnit.Line, 1);
        string next = range.GetText(-1).TrimEnd('\n');
        if (next != file.Document.GetLine(10)) throw new InvalidDataException("Autoprueba: mover el rango de UI Automation una línea no da la línea 11.");
        if (peer.GetAutomationControlType() != AutomationControlType.Edit) throw new InvalidDataException("Autoprueba: el editor no se anuncia como control de edición.");
        if (!editor.ImeAvailable) throw new InvalidDataException("Autoprueba: el editor no pudo crear su contexto de TSF (CoreTextEditContext) para el IME.");

        // §8.3: 10 000 líneas a ≥ 60 cuadros por segundo al desplazar y < 16 ms por tecla (de la orden al cuadro presentado).
        var big = new StringBuilder();
        string source = file.Document.Text;
        while (big.Length == 0 || big.ToString().Count(c => c == '\n') < 10_000) big.Append(source);
        string bigPath = Path.Combine(work, "..", "diez_mil.ino");
        var bigFile = new CodeFile(bigPath, new CodeDocument(big.ToString()));
        editor.Show(bigFile);
        editor.Focus(Microsoft.UI.Xaml.FocusState.Programmatic);
        await Task.Delay(200);
        editor.Render(0);
        int painted = editor.FramesRendered;
        var frames = new List<double>();
        for (int i = 0; i < 300; i++)
        {
            editor.ScrollRows(3);
            editor.Render(0);
            frames.Add(editor.LastFrameMs);
        }

        bigFile.Editing.SetCaret(bigFile.Document.LineStart(bigFile.Document.LineCount / 2) + 4);
        editor.Reveal(bigFile.Document.PositionOf(bigFile.Editing.Primary.Active));
        editor.Render(0);
        var keys = new List<double>();
        for (int i = 0; i < 200; i++)
        {
            var clock = Stopwatch.StartNew();
            bigFile.Editing.Type(i % 25 == 24 ? "\n" : "x");
            editor.Render(0);
            keys.Add(clock.Elapsed.TotalMilliseconds);
        }

        if (editor.FramesRendered - painted < 300) throw new InvalidDataException($"Autoprueba: el editor pintó {editor.FramesRendered - painted} de 300 cuadros (¿sin Direct2D?).");
        frames.Sort();
        keys.Sort();
        double frameAvg = frames.Average(), frameP95 = frames[(int)(frames.Count * 0.95)], keyAvg = keys.Average(), keyP95 = keys[(int)(keys.Count * 0.95)], keyMax = keys[^1];
        if (frameP95 > 16.7) throw new InvalidDataException(string.Create(es, $"Autoprueba: desplazar 10 000 líneas da {frameP95:0.0} ms por cuadro (p95); §8.3 pide ≥ 60 cuadros por segundo."));
        if (keyP95 >= 16) throw new InvalidDataException(string.Create(es, $"Autoprueba: escribir con 10 000 líneas da {keyP95:0.0} ms por tecla (p95); §8.3 pide menos de 16."));
        editor.Show(file);
        await Task.Delay(100);

        if (!canCompile)
        {
            byte[] shot0 = CaptureWindow(out int w0, out int h0);
            File.WriteAllBytes(Path.Combine(dist, "autoprueba-codigo.png"), await PngImage.EncodeAsync(shot0, w0, h0));
            return string.Create(es, $"codigo: estacion_meteo.ino en {micro}; Narrador lee la línea; IME por TSF; 10 000 líneas: {1000 / frameAvg:0} cuadros/s al desplazar (p95 {frameP95:0.0} ms), {keyAvg:0.00} ms por tecla (p95 {keyP95:0.0}, peor {keyMax:0.0}); compilar omitido (falta arduino-cli o el sketch)\n");
        }

        // Un error de sintaxis escrito en el editor, como el alumno, al final de la línea 481 de setup().
        int target = 480;
        file.Editing.SetCaret(file.Document.LineEnd(target));
        file.Editing.Type(" int x = ;");
        var compile = Stopwatch.StartNew();
        bool ok = await code.CompileAsync(load: false);
        double compileSeconds = compile.Elapsed.TotalSeconds;
        var report = code.LastReport;
        var error = report?.Diagnostics.FirstOrDefault(d => d.Severity == DiagnosticSeverity.Error);
        if (ok || error is null)
            throw new InvalidDataException($"Autoprueba: el error de sintaxis no salió al compilar ({report?.Error ?? "sin informe"}).");
        if (!file.SameFile(error.File) || error.Start.Line != target)
            throw new InvalidDataException($"Autoprueba: el error salió en {Path.GetFileName(error.File)}:{error.Start.Line + 1} y se escribió en estacion_meteo.ino:{target + 1}.");
        if (!file.Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error && d.Start.Line == target) || file.Document.LineOf(file.Editing.Primary.Active) != target)
            throw new InvalidDataException("Autoprueba: el error no quedó subrayado en su línea del editor o el cursor no fue a ella.");
        var (line, from, to) = file.Span(error);
        editor.Render();
        await Task.Delay(300);
        byte[] shot = CaptureWindow(out int w, out int h);
        File.WriteAllBytes(Path.Combine(dist, "autoprueba-codigo.png"), await PngImage.EncodeAsync(shot, w, h));

        // Deshacer y volver a compilar: limpio y con el tamaño contra la placa.
        while (file.Editing.Undo()) { }
        var clean = Stopwatch.StartNew();
        bool fixedOk = await code.CompileAsync(load: false);
        double cleanSeconds = clean.Elapsed.TotalSeconds;
        var size = code.LastReport?.Size;
        if (!fixedOk || size is null || file.Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error))
            throw new InvalidDataException($"Autoprueba: tras deshacer, la estación no compiló limpia ({code.LastReport?.Error}).");
        return string.Create(es, $"codigo: estacion_meteo.ino en {micro}; Narrador lee la línea; IME por TSF; 10 000 líneas: {1000 / frameAvg:0} cuadros/s al desplazar (p95 {frameP95:0.0} ms), {keyAvg:0.00} ms por tecla (p95 {keyP95:0.0}, peor {keyMax:0.0}); error de sintaxis en la línea {line + 1}, columnas {from + 1}–{to}, subrayado («{error.Message}») tras {compileSeconds:0.0} s; deshecho, compila en {cleanSeconds:0.0} s, programa {size.ProgramFraction:P0} y globales {size.DataFraction:P0}; captura autoprueba-codigo.png\n");
    }
}
