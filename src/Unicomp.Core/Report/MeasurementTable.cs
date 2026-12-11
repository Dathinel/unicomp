// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using Unicomp.Core.Serialization;

namespace Unicomp.Core.Report;

/// <summary>Las lecturas anotadas, sin inventar una referencia cuando no se anotó.</summary>
public static class MeasurementTable
{
    public static ReportTable ForReport(IReadOnlyList<NotedMeasurement> measurements)
    {
        ArgumentNullException.ThrowIfNull(measurements);
        return new(["Medida y puntas (+ / −)", "Esperado", "Medido", "Error %"], measurements.Select(m =>
            (IReadOnlyList<string>)[(m.Note.Length > 0 ? m.Note + "\n" : "") + $"{m.A} / {m.B}",
                m.Expected ?? "—", m.Text, ErrorPercent(m.Text, m.Expected)]).ToList());
    }

    /// <summary>Compara la lectura mostrada y la referencia en la misma unidad, incluyendo prefijos SI.</summary>
    public static string ErrorPercent(string measured, string? expected)
    {
        if (expected is null || !TryValue(measured, out double actual, out string unit) ||
            !TryValue(expected, out double reference, out string expectedUnit) || unit != expectedUnit || reference == 0)
            return "—";
        double percent = Math.Abs((actual - reference) / reference) * 100;
        return double.IsFinite(percent) ? percent.ToString("0.00", CultureInfo.InvariantCulture).Replace('.', ',') : "—";
    }

    private static bool TryValue(string text, out double value, out string unit)
    {
        text = text.Trim().Replace('−', '-');
        int split = text.IndexOf(' ');
        value = 0;
        unit = "";
        if (split < 0 || !double.TryParse(text[..split].Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out value) || !double.IsFinite(value)) return false;
        unit = text[(split + 1)..].Trim();
        double scale = unit.Length > 1 ? unit[0] switch
        {
            'n' => 1e-9, 'µ' or 'μ' or 'u' => 1e-6, 'm' => 1e-3,
            'k' => 1e3, 'M' => 1e6, 'G' => 1e9, _ => 1,
        } : 1;
        if (scale != 1) unit = unit[1..];
        if (unit is not ("V" or "V~" or "A" or "Ω" or "Hz")) return false;
        value *= scale;
        return double.IsFinite(value);
    }
}
