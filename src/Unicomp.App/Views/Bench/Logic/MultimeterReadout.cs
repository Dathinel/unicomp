// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Editor;
using Unicomp.Core.Nets;

namespace Unicomp.App.Views.Bench.Logic;

/// <summary>Textos del multímetro del banco (seis funciones del selector, pantalla, puntas y anotar), sin WinUI para poder probarlo.</summary>
public static class MultimeterReadout
{
    /// <summary>Las posiciones del selector en su orden, con el símbolo grande, el nombre y la pista de dónde poner las puntas.</summary>
    public static IReadOnlyList<(MeterFunction Function, string Symbol, string Key, string Name, string Hint)> Functions { get; } =
    [
        (MeterFunction.VoltsDc, "V⎓", "Continua", "Tensión continua", "+ y − sobre dos puntos: la media de los últimos 0,2 s."),
        (MeterFunction.VoltsAc, "V~", "Alterna", "Tensión alterna (eficaz)", "+ y − sobre dos puntos: el valor eficaz de lo que varía."),
        (MeterFunction.Amps, "A", "Corriente", "Corriente", "Clic en un cable (en serie con él), en una pata (lo que entra por ella) o + y − a los dos lados de una pieza."),
        (MeterFunction.Ohms, "Ω", "Ohmios", "Resistencia", "Sin alimentación o con la simulación en pausa: + y − a los dos lados."),
        (MeterFunction.Continuity, "•))", "Pitido", "Continuidad", "Pita por debajo de 50 Ω, como uno de mano; sin alimentación."),
        (MeterFunction.Frequency, "Hz", "Frecuencia", "Frecuencia", "+ sobre la señal y − a masa: cuenta los cruces de su nivel medio."),
    ];

    public static string Symbol(MeterFunction function) => Functions.First(f => f.Function == function).Symbol;

    public static string Name(MeterFunction function) => Functions.First(f => f.Function == function).Name;

    public static string Hint(MeterFunction function) => Functions.First(f => f.Function == function).Hint;

    /// <summary>La pantalla: la lectura (cuatro dígitos con unidad), «Sin red» si las puntas caen donde no hay nada y «—» sin puntas.</summary>
    public static string Display(MeterReading? reading, bool probed) => reading?.Text ?? (probed ? "Sin red" : MeterReading.NoReading);

    /// <summary>La pestaña del banco con la lectura a la vista: «Multímetro · 3,284 V»; sin lectura, solo el nombre.</summary>
    public static string Tab(MeterReading? reading) => reading is { Value: not null } r ? $"Multímetro · {r.Text}" : "Multímetro";

    /// <summary>Lo que se anota en las magnitudes de siempre (V, A, Ω); V~, Hz y continuidad van solo en el texto de la pantalla.</summary>
    public static Measurement ToMeasurement(MeterReading reading)
    {
        ArgumentNullException.ThrowIfNull(reading);
        return reading.Function switch
        {
            MeterFunction.VoltsDc => new Measurement(reading.Value, null, null),
            MeterFunction.Amps => new Measurement(null, reading.Value, null),
            MeterFunction.Ohms => new Measurement(null, null, reading.Value),
            _ => new Measurement(null, null, null),
        };
    }

    /// <summary>Rótulo de una punta: «+ R1.1», «− Fila c · columna 12» o «+ —» sin poner.</summary>
    public static string Probe(string sign, Terminal? terminal) =>
        sign + " " + (terminal is { } t ? t.Pin?.ToString() ?? t.Hole!.Value.Describe() : "—");

    /// <summary>Nota tras <c>Expect</c>: la del paso solo pisa una nota vacía o la del paso anterior; sin paso (null) se quita la del paso y queda la que escribió el estudiante.</summary>
    public static string NoteText(string current, string? previousStepNote, string? stepNote) =>
        current.Length == 0 || current == previousStepNote ? stepNote ?? "" : current;

    /// <summary>«Sin medidas anotadas», «1 medida anotada» o «3 medidas anotadas».</summary>
    public static string Count(int noted) => noted switch
    {
        0 => "Sin medidas anotadas",
        1 => "1 medida anotada",
        _ => $"{noted} medidas anotadas",
    };

    /// <summary>Pista tras anotar: «Anotada: 4,980 V (caída en R1) · 3 medidas anotadas», con lo esperado si lo pedía la guía.</summary>
    public static string Noted(string shown, string note, int total, string? expected = null)
    {
        ArgumentNullException.ThrowIfNull(shown);
        string label = string.IsNullOrWhiteSpace(note) ? "" : $" ({note.Trim()})";
        string wanted = string.IsNullOrWhiteSpace(expected) ? "" : $", se esperaba {expected.Trim()}";
        return $"Anotada: {shown}{label}{wanted} · {Count(total)}";
    }
}
