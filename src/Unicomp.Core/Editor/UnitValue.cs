// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;

namespace Unicomp.Core.Editor;

/// <summary>Valores con prefijo del inspector y del esquema: lee «4.7k», «4,7 kΩ», «100n», «2M2» o «12» y escribe «4,7 kΩ».</summary>
public static class UnitValue
{
    private static readonly (string Prefix, double Factor)[] Scale =
        [("G", 1e9), ("M", 1e6), ("k", 1e3), ("", 1), ("m", 1e-3), ("µ", 1e-6), ("n", 1e-9), ("p", 1e-12)];
    private static readonly string[] Units = ["ohms", "ohm", "Ω", "Hz", "F", "V", "H", "A", "W"];

    /// <summary>Valor positivo del texto, con coma o punto, prefijo al final (4.7k) o en medio (2M2) y unidad opcional; false si no es un valor.</summary>
    public static bool TryParse(string? text, out double value)
    {
        value = 0;
        if (text is null) return false;
        var t = text.Trim();
        foreach (var unit in Units)
            if (t.EndsWith(unit, StringComparison.OrdinalIgnoreCase)) { t = t[..^unit.Length]; break; }
        t = t.Replace(" ", "", StringComparison.Ordinal).Replace(',', '.').Replace('K', 'k').Replace('u', 'µ');
        if (t.Length == 0) return false;
        var factor = 1.0;
        var at = t.IndexOfAny(['G', 'M', 'k', 'm', 'µ', 'n', 'p']);
        if (at >= 0)
        {
            factor = Scale.First(s => s.Prefix == t[at].ToString()).Factor;
            // «2M2» es 2,2 M; «4.7k» lleva el prefijo al final.
            t = at == t.Length - 1 ? t[..at] : t.Contains('.', StringComparison.Ordinal) ? "" : t[..at] + "." + t[(at + 1)..];
        }
        if (!double.TryParse(t, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var v) || !(v > 0) || !double.IsFinite(v * factor)) return false;
        value = v * factor;
        return true;
    }

    /// <summary>«4,7 kΩ», «100 nF», «12 V»; sin unidad, «4,7k». Vacío si el valor no es positivo.</summary>
    public static string Format(double value, string unit = "")
    {
        if (!(value > 0)) return "";
        var (prefix, factor) = Scale.FirstOrDefault(s => value >= s.Factor * 0.9999, Scale[^1]);
        var number = (value / factor).ToString("0.##", CultureInfo.InvariantCulture).Replace('.', ',');
        return unit.Length == 0 ? number + prefix : $"{number} {prefix}{unit}";
    }
}
