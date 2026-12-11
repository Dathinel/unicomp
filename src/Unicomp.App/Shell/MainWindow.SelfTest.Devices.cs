// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.App.Services.Micros;
using Unicomp.App.Views.Canvas;
using Unicomp.Core.Editor;
using Unicomp.Core.Geometry;
using Unicomp.Core.Guides;

namespace Unicomp.App.Shell;

/// <summary>
/// Autoprueba F4 (ficha F4, «LiquidCrystal_I2C escribe "Hola" en el 3D»): arma el montaje de guias\firmware\f4_lcd_hola, compila
/// su sketch (LiquidCrystal_I2C del bloc, sin cambios) con «Compilar y cargar», simula hasta que el firmware dice «lcd listo» y
/// comprueba que el LCD dice «Hola» y que el 3D pinta su pantalla; la captura queda en dist\autoprueba-lcd.png.
/// </summary>
internal sealed partial class MainWindow
{
    private async Task<string> SelfTestScreensAsync(string dist, Action<string> log)
    {
        string folder = Path.Combine(EditorServices.GuidesDirectory, "firmware", "f4_lcd_hola");
        if (!File.Exists(Path.Combine(folder, "f4_lcd_hola.ino"))) return "pantallas: omitida, falta guias\\firmware\\f4_lcd_hola\n";
        var session = Session!;
        session.Live.Pause();
        session.Clear();
        GuideReplay.Run(session, GuideJson.ReadFile(Path.Combine(folder, "montaje.json")));
        session.Analysis.Wait();
        EnsureMicros(session);
        session.SetFirmware("M1", folder);
        session.Analysis.Wait();
        log("LCD armado; compilar y cargar M1");
        // Lo que cuenta es que compile y cargue: el plazo de 60 s de CompileAndRunAsync incluye la compilación en frío (≈ 50 s con
        // el equipo cargado) y el arranque de QEMU; el bucle de abajo ya espera a «lcd listo» con su propio plazo simulado.
        await CompileAndRunAsync("M1", log);
        var build = _microBench!.LastBuild;
        if (build is not { Ok: true })
        {
            // Sin LiquidCrystal_I2C en el bloc no compila: se dice y no falla (como las pruebas con QEMU).
            if (build?.Log.Contains("LiquidCrystal_I2C.h", StringComparison.Ordinal) == true) return "pantallas: omitida, falta LiquidCrystal_I2C en el bloc de Arduino\n";
            throw new InvalidDataException($"Autoprueba: el LCD no arrancó tras «Compilar y cargar»: {_microBench.Status}\n{build?.Log}");
        }

        session.Live.Pause();
        session.Live.Reset();
        var snap = session.Live.Advance(0.5);
        while (!session.Live.Serial("M1").Contains("# lcd listo", StringComparison.Ordinal))
        {
            if (snap.Time > 15) throw new InvalidDataException($"Autoprueba: en 15 s simulados el sketch del LCD no dijo «lcd listo».\n{session.Live.Serial("M1")}");
            snap = session.Live.Advance(0.25);
        }

        log($"lcd listo a los {snap.Time:0.0} s simulados");
        var lcd = session.Live.DeviceVisuals().FirstOrDefault(v => v.Component == "U1").Visual;
        var problems = new List<string>();
        if (lcd?.Text is not { } text || !text.StartsWith("Hola", StringComparison.Ordinal)) problems.Add($"el LCD dice «{lcd?.Text}»");
        if (snap.Warnings.FirstOrDefault(w => w.Code.StartsWith("MICRO_", StringComparison.Ordinal)) is { } warning) problems.Add($"aviso {warning.Code}: {warning.Message}");

        // El 3D con la cámara sobre el LCD: la pantalla es una textura con la matriz de puntos del HD44780.
        var definition = session.Views.Catalog.Get("LCD_1602_I2C");
        var at = session.Views.Layout.PlacementOf("U1")!.Position;
        var box = definition.Bounds is { } b ? new Aabb(b.Min + at, b.Max + at) : new Aabb(at, at);
        var camera = Services.Capture.CaptureCamera.Perspective(box, 1920f / 1080f, 0, 70);
        byte[] render = Canvas.Assembly.RenderScene(1920, 1080, camera);
        int screens = Canvas.Assembly.ScreensPainted;
        if (screens < 1) problems.Add("el 3D no pintó la pantalla del LCD");
        if (!Canvas.Assembly.ScreenTexts.Any(s => s.Component == "U1" && s.Text.StartsWith("Hola", StringComparison.Ordinal))) problems.Add("el 3D no tiene el texto del LCD");
        if (problems.Count > 0) throw new InvalidDataException($"Autoprueba: LiquidCrystal_I2C en el 3D: {string.Join("; ", problems)}.\n{session.Live.Serial("M1")}");
        File.WriteAllBytes(Path.Combine(dist, "autoprueba-lcd.png"), await PngImage.EncodeAsync(render, 1920, 1080));
        session.Live.Pause();
        var es = Core.Mechanics.SpanishNumbers.Culture;
        return string.Create(es, $"pantallas: LCD 1602 por I²C con f4_lcd_hola (LiquidCrystal_I2C del bloc) en M1; «{lcd!.Text!.Replace('\n', '|')}» a los {snap.Time:0.0} s simulados; {screens} pantalla pintada en el 3D; captura autoprueba-lcd.png\n");
    }
}
