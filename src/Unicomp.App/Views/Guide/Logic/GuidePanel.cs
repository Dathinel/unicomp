// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Catalog;
using Unicomp.Core.Editor;
using Unicomp.Core.Guides;
using Unicomp.Core.Mechanics;
using Unicomp.Core.Nets;
using GuideDoc = Unicomp.Core.Guides.Guide;

namespace Unicomp.App.Views.Guide.Logic;

/// <summary>Textos y cifras del panel Guía (diseno.md §3.5), sin WinUI para poder probarlos.</summary>
public static class GuidePanel
{
    public const string Completed = "Lab completado";

    public static string Counter(int step, int count) => $"Paso {step + 1} de {count}";

    /// <summary>«Paso 12 de 109 · 3. Temperatura»: con la etapa, si la guía las tiene.</summary>
    public static string Counter(GuideDoc guide, int step)
    {
        ArgumentNullException.ThrowIfNull(guide);
        return guide.StageOf(step) is { } stage ? $"{Counter(step, guide.Steps.Count)} · {stage}" : Counter(step, guide.Steps.Count);
    }

    /// <summary>Pasos cumplidos sobre el total, para la barra.</summary>
    public static double Fraction(GuideProgress progress)
    {
        ArgumentNullException.ThrowIfNull(progress);
        return progress.Done.Count == 0 ? 0 : progress.Done.Count(d => d) / (double)progress.Done.Count;
    }

    /// <summary>«Une V1.+V1 con R1.1», con la referencia del alumno (y la de la guía entre paréntesis) cuando la pieza ya está y se llama distinto; un hueco va tal cual.</summary>
    public static string ConnectText(GuideStep step, GuideProgress progress, BoardSet? boards = null)
    {
        ArgumentNullException.ThrowIfNull(step);
        ArgumentNullException.ThrowIfNull(progress);
        return $"Une {End(step.From!, progress, boards)} con {End(step.To!, progress, boards)}.";
    }

    private static string End(string text, GuideProgress progress, BoardSet? boards)
    {
        if (GuideStep.IsHole(text)) return Hole.TryParse(text, out var hole) && boards?.ColumnBeside(hole) is { } beside ? $"el hueco {text} (junto a la columna {beside})" : $"el hueco {text}";
        var p = GuideStep.ParsePin(text);
        return progress.Mapping.TryGetValue(p.Component, out var r) && r != p.Component ? $"{r}.{p.Pin} ({p.Component})" : text;
    }

    public static string ColorText(GuideStep step)
    {
        ArgumentNullException.ThrowIfNull(step);
        return step.Color is { } c ? $"Cable {c}: la guía lo exige." : "Cualquier color.";
    }

    /// <summary>El botón del paso Place: «Colocar RT1», con la referencia que la pieza tendrá.</summary>
    public static string PlaceButton(GuideStep step)
    {
        ArgumentNullException.ThrowIfNull(step);
        return step.Reference is { Length: > 0 } reference ? $"Colocar {reference}" : "Colocar";
    }

    /// <summary>Pista de la barra de estado al pulsar «Colocar».</summary>
    public static string PlaceHint(GuideStep step, ComponentDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(step);
        ArgumentNullException.ThrowIfNull(definition);
        if (step.SuggestedHole is { } hole) return $"{definition.Name} como fantasma en {hole}: clic para clavarlo, R gira, Esc cancela.";
        if (step.Table is not null) return $"{definition.Name} colocado en la mesa donde dice la guía.";
        // Sin hueco sugerido, lo que tiene huella se clava en el primer sitio libre de la placa; solo lo demás va a la mesa.
        return definition.Footprint is null ? $"{definition.Name} colocado en la mesa, junto a la protoboard." : $"{definition.Name} colocado en un sitio libre de la protoboard: arrástralo si lo quieres en otro sitio o fuera de ella.";
    }

    /// <summary>Qué pide el paso Measure: «Multímetro en V⎓: punta roja en U1.3, negra en el hueco bot-10. Esperado 1,019 V ± 5,000 mV.»</summary>
    public static string MeasureText(GuideStep step, GuideProgress progress, BoardSet? boards = null)
    {
        ArgumentNullException.ThrowIfNull(step);
        ArgumentNullException.ThrowIfNull(progress);
        string instrument = step.Instrument == GuideInstrument.Scope ? "Osciloscopio" : "Multímetro";
        string unit = Unit(step.Function);
        return $"{instrument} en {FunctionName(step.Function)}: punta roja en {End(step.From!, progress, boards)}, negra en {End(step.To!, progress, boards)}. "
            + $"Esperado {Expected(step)}.";
    }

    /// <summary>Lo esperado que «Medir» dejó en el banco es de otro paso (o ya no hay guía): hay que quitarlo.</summary>
    public static bool ExpectationIsStale(int? measuring, int? step) => measuring is { } m && m != step;

    /// <summary>Lo esperado de un paso Measure, como lo guarda «Anotar medida»: «544,4 mV ± 5,000 mV».</summary>
    public static string Expected(GuideStep step)
    {
        ArgumentNullException.ThrowIfNull(step);
        string unit = Unit(step.Function);
        return $"{MeterReading.Format(step.Expected ?? 0, unit)} ± {MeterReading.Format(step.Tolerance ?? 0, unit)}";
    }

    /// <summary>La lectura anotada frente a lo esperado; sin lectura, qué hacer.</summary>
    public static string ReadingText(GuideStep step, double? reading)
    {
        ArgumentNullException.ThrowIfNull(step);
        if (reading is not { } value) return "Sin lectura: pulsa «Medir».";
        string shown = MeterReading.Format(value, Unit(step.Function));
        return GuideRunner.InRange(step, value) ? $"Lectura {shown}: dentro de lo esperado." : $"Lectura {shown}: fuera de lo esperado. Revisa la etapa o el ajuste anterior.";
    }

    /// <summary>Qué deja el paso Set: «NTC1: Temperatura a 20 °C», «M3: cursor al 51,4 %», «S1: cerrado», «V1: seno ±2 V 50 Hz».</summary>
    public static string SetText(GuideStep step, ComponentDefinition? definition)
    {
        ArgumentNullException.ThrowIfNull(step);
        string what = step switch
        {
            { Stimulus: { } s } => definition?.Electrical.Sensor is { } sensor ? $"{sensor.Quantity.Name} a {s.ToString("0.##", SpanishNumbers.Culture)} {sensor.Quantity.Unit}" : $"estímulo a {s.ToString("0.##", SpanishNumbers.Culture)}",
            { Position: { } p } => $"cursor al {(p * 100).ToString("0.#", SpanishNumbers.Culture)} %",
            { Closed: { } closed } => closed ? "cerrado" : "abierto",
            { Signal: { } signal } => signal.Label(),
            _ => "",
        };
        return $"{step.Reference}: {what}.";
    }

    private static string Unit(MeterFunction? function) => function switch
    {
        MeterFunction.Amps => "A",
        MeterFunction.Ohms or MeterFunction.Continuity => "Ω",
        MeterFunction.Frequency => "Hz",
        _ => "V",
    };

    private static string FunctionName(MeterFunction? function) => function switch
    {
        MeterFunction.VoltsAc => "V~",
        MeterFunction.Amps => "A",
        MeterFunction.Ohms => "Ω",
        MeterFunction.Continuity => "continuidad",
        MeterFunction.Frequency => "Hz",
        _ => "V⎓",
    };

    /// <summary>Encabezado de la lista de avisos del paso «comprobar»: con errores no se termina.</summary>
    public static string CheckText(int warnings, int errors) =>
        warnings == 0 ? "Sin avisos: el montaje está bien."
        : errors > 0 ? $"{Plural(errors, "error", "errores")} por arreglar: con errores no se puede terminar."
        : $"{Plural(warnings, "aviso", "avisos")} sin errores: se puede terminar.";

    public static string StatusText(GuideProgress progress, int step)
    {
        ArgumentNullException.ThrowIfNull(progress);
        return progress.Extra.Count > 0 ? string.Join(Environment.NewLine, progress.Extra)
            : progress.Done[step] ? "Paso cumplido: pulsa Siguiente (Ctrl+→)."
            : "Pendiente: lo marcado en magenta en el 3D y en el esquema.";
    }

    private static string Plural(int count, string singular, string plural) => $"{count} {(count == 1 ? singular : plural)}";
}
