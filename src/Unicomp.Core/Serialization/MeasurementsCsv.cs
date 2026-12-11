// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using System.Text;
using Unicomp.Core.Editor;

namespace Unicomp.Core.Serialization;

/// <summary>
/// Volcado CSV de las medidas anotadas con el multímetro (D4): etiqueta, puntas, valores crudos y hora, y al final la función
/// (V⎓, V~, A, Ω, •)), Hz), lo que mostraba la pantalla y lo esperado; las siete primeras columnas son las de antes, en el mismo orden.
/// Separador «;» como el resto de exportaciones y campos con comillas cuando hace falta.
/// </summary>
public static class MeasurementsCsv
{
    public static string Write(IReadOnlyList<NotedMeasurement> measurements)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Etiqueta;Punta +;Punta -;Voltios;Amperios;Ohmios;Hora;Función;Mostrado;Esperado");
        foreach (NotedMeasurement m in measurements)
        {
            sb.Append(Field(m.Note)).Append(';')
              .Append(Field(m.A.ToString())).Append(';')
              .Append(Field(m.B.ToString())).Append(';')
              .Append(m.Reading.Volts?.ToString("0.######", CultureInfo.InvariantCulture) ?? "").Append(';')
              .Append(m.Reading.Amps?.ToString("0.######", CultureInfo.InvariantCulture) ?? "").Append(';')
              .Append(m.Reading.Ohms?.ToString("0.######", CultureInfo.InvariantCulture) ?? "").Append(';')
              .Append(m.Time?.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) ?? "").Append(';')
              .Append(Field(Symbol(m))).Append(';')
              .Append(Field(m.Text)).Append(';')
              .AppendLine(Field(m.Expected ?? ""));
        }

        return sb.ToString();
    }

    /// <summary>Símbolo de la función; en medidas anotadas antes de guardarla se deduce de la magnitud que trae o, si no trae
    /// ninguna (V~, Hz y continuidad solo guardaban la pantalla), de la unidad con que acaba lo mostrado.</summary>
    private static string Symbol(NotedMeasurement m) => m.Function switch
    {
        MeterFunction.VoltsDc => "V⎓",
        MeterFunction.VoltsAc => "V~",
        MeterFunction.Amps => "A",
        MeterFunction.Ohms => "Ω",
        MeterFunction.Continuity => "•))",
        MeterFunction.Frequency => "Hz",
        _ => m.Reading.Volts is not null ? "V⎓" : m.Reading.Amps is not null ? "A" : m.Reading.Ohms is not null ? "Ω" : UnitOf(m.Shown),
    };

    private static string UnitOf(string? shown) =>
        shown is null ? "" : shown.EndsWith("Hz", StringComparison.Ordinal) ? "Hz" : shown.EndsWith('V') ? "V~" : shown.EndsWith('Ω') ? "•))" : "";

    /// <summary>Campo de un CSV con «;» (RFC 4180): entre comillas si trae separador, comillas o salto de línea.</summary>
    internal static string Field(string text) =>
        text.IndexOfAny([';', '"', '\r', '\n']) >= 0 ? $"\"{text.Replace("\"", "\"\"", StringComparison.Ordinal)}\"" : text;
}
