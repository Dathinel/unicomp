// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Microsoft.UI.Xaml;
using Unicomp.App.Services.Micros;
using Unicomp.App.Services.Settings;
using Unicomp.App.Theme;
using Unicomp.App.Views.Bench.Logic;
using Unicomp.App.Views.Canvas;
using Unicomp.Core.Circuit;
using Unicomp.Core.Editor;
using Unicomp.Core.Geometry;
using Unicomp.Core.Nets;

namespace Unicomp.App.Shell;

/// <summary>
/// Autoprueba de los instrumentos (ronda 2 de la estación): un montaje con el NodeMCU-32S, el KY-024 a 150 km/h (113,7 Hz) con
/// RH1 de 1 MΩ, una sonda NTC en divisor a GPIO32 y una pila de 9 V que hace de generador con <c>hall_20kmh.txt</c>. Mide con el
/// multímetro, el osciloscopio de cuatro canales y el ADC, cambia estímulos desde el inspector y deja una captura de cada
/// instrumento en tema oscuro y claro.
/// </summary>
internal sealed partial class MainWindow
{
    // La señal del Hall medida en Proteus, fuera de git: junto al sketch de la estación (UNICOMP_ESTACION_FIRMWARE o .entorno\estacion). Sin ella se prueba con una senoidal.
    private static readonly string HallFile = McuModuleLocator.StationSketch() is { } sketch ? Path.Combine(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(sketch))!, "hall_20kmh.txt") : "";

    private async Task<string> SelfTestInstrumentsAsync(string dist)
    {
        var session = Session!;
        session.Clear();
        var views = session.Views;
        string micro = views.AddComponent("NodeMCU_32S");
        string ky = views.AddComponent("KY-024");
        string rh = views.AddComponent("Resistencia_1M", anchor3D: new Hole("c", 2));
        string ntc = views.AddComponent("Sonda_NTC_10k_B3950");
        string rt = views.AddComponent("Resistencia_10k", anchor3D: new Hole("c", 10));
        string pila = views.AddComponent("Bateria_9V_clip");
        string rg = views.AddComponent("Resistencia_1k", anchor3D: new Hole("c", 18));
        PinRef P(string reference, string pin) => new(reference, pin);
        void Wire(PinRef a, PinRef b, string color) => views.Connect3D(Terminal.Of(a), Terminal.Of(b), color);
        Wire(P(micro, "3V3"), P(ky, "+"), "rojo");
        Wire(P(micro, "GND"), P(ky, "G"), "negro");
        Wire(P(micro, "G34"), P(ky, "AO"), "amarillo");
        Wire(P(micro, "G27"), P(ky, "DO"), "verde");
        Wire(P(ky, "DO"), P(rh, "1"), "verde");
        Wire(P(rh, "2"), P(ky, "CURSOR"), "azul");
        Wire(P(micro, "3V3"), P(ntc, "1"), "rojo");
        Wire(P(ntc, "2"), P(rt, "1"), "naranja");
        Wire(P(rt, "1"), P(micro, "G32"), "naranja");
        Wire(P(rt, "2"), P(micro, "GND_2"), "negro");
        Wire(P(pila, "VCC"), P(rg, "1"), "morado");
        Wire(P(rg, "2"), P(pila, "GND"), "negro");
        Wire(P(pila, "GND"), P(micro, "GND_3"), "negro");
        // El trimmer como en la estación (umbral 0,3 V bajo el reposo de AO) y 150 km/h = 113,7 imanes por segundo.
        session.ViewsChanged();
        session.TurnTo(ky, 0.5144);
        session.SetStimulus(ky, 113.7);
        session.Analysis.Wait();

        // Estímulo desde el inspector: la NTC a 20 °C y vuelta a 25 °C sube y baja GPIO32 sin rearmar.
        if (!session.SetStimulus(ntc, 20) || session.StimulusOf(ntc) != 20 || !session.Definition(ntc)!.IsInteractive)
        {
            throw new InvalidDataException($"Autoprueba: la NTC no aceptó el estímulo (queda en {session.StimulusOf(ntc)}).");
        }

        // Generador: la pila sigue el archivo del 49E a 20 km/h (o un seno si el archivo no está en este equipo).
        if (_settings.Current.BenchCollapsed) Invoke("view.bench");
        _settings.Current.BenchShare = 0.42;
        ApplyBenchShare();
        Bench.ShowTab("generador");
        Bench.Generator.Select(pila);
        bool hall = File.Exists(HallFile);
        string? loadError = hall ? Bench.Generator.LoadFile(HallFile) : null;
        if (!hall) Bench.Generator.Apply(new SignalSpec(SignalShape.Sine, 1, 1.5, 50));
        var signal = views.Circuit.Component(pila).Signal;
        if (loadError is not null || signal is null || (hall && signal.Shape != SignalShape.File))
        {
            throw new InvalidDataException($"Autoprueba: el generador no cargó la señal ({loadError ?? signal?.Label() ?? "ninguna"}).");
        }

        // Osciloscopio: CH1 = DO, CH2 = AO, CH3 = la salida del generador, CH4 = GPIO32.
        Terminal?[] probes = [Terminal.Of(P(ky, "DO")), Terminal.Of(P(ky, "AO")), Terminal.Of(P(pila, "VCC")), Terminal.Of(P(micro, "G32"))];
        for (int ch = 0; ch < probes.Length; ch++) session.ScopeProbes[ch] = probes[ch];
        session.ArmScope(1);
        session.Probe(probes[1]!.Value);
        if (session.ScopeArm is not null || session.ProbeA is not null)
        {
            throw new InvalidDataException("Autoprueba: la punta del canal 2 fue al multímetro.");
        }

        session.Cancel();
        Bench.ShowTab("osciloscopio");
        Bench.Scope.Configure("2 ms/div", 0, ScopeEdge.Rising, 1.65);
        Bench.Scope.Tick();
        session.Live.Advance(0.7);
        Bench.Scope.Tick();
        var measures = Bench.Scope.Measures(0);
        double hz = measures?.FrequencyHz ?? double.NaN, high = measures?.HighSeconds ?? double.NaN;
        if (Math.Abs(hz - 113.7) > 1 || Math.Abs(high - 0.72e-3) > 0.15e-3 || Bench.Scope.Measures(1) is null || Bench.Scope.Measures(2) is null)
        {
            throw new InvalidDataException($"Autoprueba: el osciloscopio da en DO {hz:0.0} Hz y {high * 1000:0.000} ms en alto (se esperaban 113,7 Hz y 0,72 ms); CH2 {Bench.Scope.Measures(1) is not null}, CH3 {Bench.Scope.Measures(2) is not null}.");
        }

        double period = 1 / hz;
        Bench.Scope.SetCursors(0.001, 0.076, 0.001 + period, 3.284);
        string csv = session.Live.ScopeCsv();
        if (!csv.StartsWith("t (s);Canal 1 (V);Canal 2 (V);Canal 3 (V);Canal 4 (V)", StringComparison.Ordinal))
        {
            throw new InvalidDataException($"Autoprueba: el CSV del osciloscopio empieza por «{csv[..Math.Min(80, csv.Length)]}».");
        }

        string table = string.Join("\n", ScopePanel.Rows.Zip(ScopePanel.Column(measures)).Select(r => $"  {r.First}: {r.Second}"));
        Invoke("view.assembly");
        Canvas.Assembly.Camera.Target = session.Board.Position(new Hole("e", 30)).ToNumerics();
        Canvas.Assembly.Camera.Distance = 0.16f;
        await CaptureBothThemesAsync(dist, "autoprueba-osciloscopio");

        // Multímetro: Hz en DO con − a masa; V⎓ en GPIO34 (AO); continuidad entre las dos masas del micro (pita).
        Bench.ShowTab("multimetro");
        Invoke("mode.measure");
        session.Probe(Terminal.Of(P(ky, "DO")));
        session.Probe(Terminal.Of(P(micro, "GND")));
        Bench.SetFunction(MeterFunction.Frequency);
        session.Live.Advance(0.3);
        Bench.Refresh();
        double meterHz = Bench.Reading?.Value ?? double.NaN;
        string meterText = Bench.Reading?.Text ?? "nada";
        if (Math.Abs(meterHz - 113.7) > 1.5)
        {
            throw new InvalidDataException($"Autoprueba: el multímetro en Hz lee {Bench.Reading?.Text ?? "nada"} en DO (se esperaban 113,7 Hz).");
        }

        Bench.Expect("113,7 Hz", "DO a 150 km/h");
        await CaptureBothThemesAsync(dist, "autoprueba-multimetro");
        string noted = Bench.NoteMeasurement();
        var last = views.Assembly.Measurements[^1];
        if (last.Shown != Bench.Reading!.Text || last.Expected != "113,7 Hz" || last.Note != "DO a 150 km/h")
        {
            throw new InvalidDataException($"Autoprueba: anotar dejó «{last.Text}», esperado «{last.Expected}», etiqueta «{last.Note}».");
        }

        Bench.SetFunction(MeterFunction.Continuity);
        session.Probe(Terminal.Of(P(micro, "GND_3")));
        session.Probe(Terminal.Of(P(pila, "GND")));
        Bench.Refresh();
        string continuity = Bench.Reading?.Text ?? "nada";
        if (!Bench.Beeping)
        {
            throw new InvalidDataException($"Autoprueba: la continuidad entre dos masas marca {continuity} sin pitar.");
        }

        Bench.SetFunction(MeterFunction.VoltsDc);
        Invoke("mode.cancel");

        // ADC del micro: lo que leería GPIO34 (AO del KY-024) y GPIO32 (la NTC); el inspector del micro lo enseña.
        var def = session.Definition(micro)!;
        string adc34 = session.Live.Adc(P(micro, "G34")) is { } a34 ? AdcText.Line(def, def.Pin("G34"), a34) : "nada";
        string adc32 = session.Live.Adc(P(micro, "G32")) is { } a32 ? AdcText.Line(def, def.Pin("G32"), a32) : "nada";
        if (!adc34.StartsWith("GPIO34: ", StringComparison.Ordinal) || !adc34.Contains("(ADC1, 11 dB)", StringComparison.Ordinal) || !adc32.StartsWith("GPIO32: ", StringComparison.Ordinal))
        {
            throw new InvalidDataException($"Autoprueba: el ADC dice «{adc34}» y «{adc32}».");
        }

        _settings.Current.BenchShare = 0.3;
        ApplyBenchShare();
        session.SelectReference(micro);
        Refresh();
        await CaptureBothThemesAsync(dist, "autoprueba-adc");

        // Estímulo en el inspector: el KY-024 con sus imanes y su trimmer.
        session.SelectReference(ky);
        Refresh();
        await CaptureBothThemesAsync(dist, "autoprueba-estimulo");

        Bench.ShowTab("generador");
        session.SelectReference(pila);
        Refresh();
        await CaptureBothThemesAsync(dist, "autoprueba-generador");

        // Aviso en marcha: el seguidor del LM358 con la salida a masa llega a su corriente de cortocircuito y lleva icono sobre la pieza.
        session.Clear();
        string u = session.Views.AddComponent("LM358");
        string v = session.Views.AddComponent("Bateria_9V_clip");
        foreach (var (a, b) in new[] { (P(v, "VCC"), P(u, "8")), (P(v, "VCC"), P(u, "3")), (P(v, "GND"), P(u, "4")), (P(v, "GND"), P(u, "1")), (P(u, "1"), P(u, "2")) })
        {
            session.Views.Connect3D(Terminal.Of(a), Terminal.Of(b), "amarillo");
        }

        session.ViewsChanged();
        session.Analysis.Wait();
        session.Live.Advance(0.06);
        bool live = session.LiveWarnings.Any(w => w.Code == "SOBRECORRIENTE_SALIDA" && w.ComponentId == u);
        bool icon = session.WarningIcons().Any(w => w.Reference == u);
        if (!live || !icon)
        {
            throw new InvalidDataException($"Autoprueba: el LM358 con la salida a masa da aviso en marcha {live} e icono {icon}.");
        }

        session.Clear();
        _settings.Current.BenchShare = 0.25;
        ApplyBenchShare();
        Invoke("view.bench");
        return $"instrumentos: osciloscopio CH1 = DO del KY-024 a 113,7 Hz de estímulo, {ScopePanel.Column(measures)[0]} y {ScopePanel.Column(measures)[2]} en alto; multímetro Hz {meterText}, anotada «{noted}»; continuidad {continuity} con pitido; {adc34}; {adc32}; generador {signal.Label()}; aviso en marcha del LM358 con icono; capturas autoprueba-{{osciloscopio,multimetro,adc,estimulo,generador}}[-claro].png\ntabla_osciloscopio_CH1:\n{table}\n";
    }

    /// <summary>La ventana en Grafito y en Claro (sin tocar los ajustes guardados): <paramref name="name"/>.png y <paramref name="name"/>-claro.png.</summary>
    private async Task CaptureBothThemesAsync(string dist, string name)
    {
        AppSettings probe = _settings.Current.Clone();
        foreach (var (theme, suffix) in new[] { (AppSettings.GraphiteTheme, ""), (AppSettings.LightTheme, "-claro") })
        {
            probe.Theme = theme;
            ThemeResources.ApplyCurrent(probe);
            Canvas.Assembly.ApplyAppearance();
            Bench.Scope.Tick();
            Refresh();
            await Task.Delay(400);
            byte[] pixels = CaptureWindow(out int w, out int h);
            File.WriteAllBytes(Path.Combine(dist, name + suffix + ".png"), await PngImage.EncodeAsync(pixels, w, h));
        }

        ThemeResources.ApplyCurrent(_settings.Current);
        Canvas.Assembly.ApplyAppearance();
        Refresh();
    }
}
