// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using Unicomp.Core.Catalog;
using Unicomp.Core.Simulation;

namespace Unicomp.App.Views.Bench.Logic;

/// <summary>Lo que leería el firmware en una entrada analógica, dicho como lo escribe un estudiante: «GPIO32: 0,544 V → 675 cuentas (ADC1, 11 dB)».</summary>
public static class AdcText
{
    /// <summary>
    /// La línea del globo y del inspector. En un ESP32 añade la unidad (ADC1 en los GPIO 32 a 39, ADC2 en los demás: el que no se
    /// puede usar con Wi-Fi) y la atenuación de 11 dB del rango de 3,3 V; fuera de la zona exacta del ADC lo marca con su rango.
    /// </summary>
    public static string Line(ComponentDefinition micro, PinDefinition pin, AdcReading reading)
    {
        ArgumentNullException.ThrowIfNull(micro);
        ArgumentNullException.ThrowIfNull(pin);
        string name = pin.Aliases?.FirstOrDefault(a => a.StartsWith("GPIO", StringComparison.Ordinal)) ?? pin.Name;
        string text = $"{name}: {Volts(reading.Volts)} → {reading.Counts.ToString(CultureInfo.InvariantCulture)} cuentas";
        if (Esp32Unit(micro, name) is { } unit) text += $" ({unit}, 11 dB)";
        if (!reading.InRange)
            text += $" · fuera de rango ({Volts(micro.Electrical.Param("adcMin", 0), unit: false)}–{Volts(micro.Electrical.Param("adcMax", micro.Electrical.Param("adcFullScale", 3.3)))})";
        return text;
    }

    /// <summary>«ADC1» o «ADC2» en un ESP32; null en otro micro o si el nombre no es un GPIO.</summary>
    public static string? Esp32Unit(ComponentDefinition micro, string gpioName)
    {
        ArgumentNullException.ThrowIfNull(micro);
        ArgumentNullException.ThrowIfNull(gpioName);
        bool esp32 = micro.Id.Contains("ESP32", StringComparison.OrdinalIgnoreCase) || micro.Id.Contains("32S", StringComparison.OrdinalIgnoreCase);
        if (!esp32 || !gpioName.StartsWith("GPIO", StringComparison.Ordinal) || !int.TryParse(gpioName.AsSpan(4), NumberStyles.None, CultureInfo.InvariantCulture, out int gpio)) return null;
        return gpio is >= 32 and <= 39 ? "ADC1" : "ADC2";
    }

    private static string Volts(double v, bool unit = true) => v.ToString("0.000", CultureInfo.InvariantCulture).Replace('.', ',') + (unit ? " V" : "");
}
