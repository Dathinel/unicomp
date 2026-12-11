// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text.RegularExpressions;
using Unicomp.Core.Catalog;

namespace Unicomp.Core.Code;

/// <summary>
/// El autocompletado de los pines de la placa (diseno-micros-fisica.md §2.7 y ronda F2.3): dentro del primer argumento de
/// <c>pinMode</c>, <c>digitalWrite</c>, <c>analogRead</c>… propone los GPIO que la placa saca y valen para esa llamada (sin los
/// de la flash; sin los de solo entrada en las de salida; solo los de ADC en las analógicas), con su número y sus nombres de
/// Arduino, y lo que tiene cada uno (ADC, táctil, arranque) en el detalle. Se suma a lo que dé el LSP.
/// </summary>
public static partial class BoardPins
{
    private enum Need { Any, Output, Adc, Touch, Dac }

    /// <summary>Las propuestas para el texto de la línea hasta el cursor; vacío si el cursor no está en el pin de una llamada.</summary>
    public static IReadOnlyList<CompletionItem> Complete(McuCard card, string lineBeforeCursor)
    {
        ArgumentNullException.ThrowIfNull(card);
        ArgumentNullException.ThrowIfNull(lineBeforeCursor);
        if (PinArgument().Match(lineBeforeCursor) is not { Success: true } m) return [];
        var need = m.Groups["f"].Value switch
        {
            "digitalWrite" or "analogWrite" or "ledcAttach" or "ledcAttachPin" or "ledcAttachChannel" or "tone" or "noTone" => Need.Output,
            "analogRead" or "analogReadMilliVolts" or "adcAttachPin" or "analogSetPinAttenuation" => Need.Adc,
            "touchRead" or "touchAttachInterrupt" => Need.Touch,
            "dacWrite" or "dacDisable" => Need.Dac,
            _ => Need.Any,
        };
        string prefix = m.Groups["p"].Value;
        var items = new List<CompletionItem>();
        foreach (var (pin, info) in card.Pins.OrderBy(p => card.Number(p.Key) ?? 99))
        {
            if (card.Number(pin) is not { } g || info.Flash) continue;
            bool ok = need switch
            {
                Need.Output => !info.InputOnly,
                Need.Adc => info.Adc is not null,
                Need.Touch => info.Touch is not null,
                Need.Dac => info.Dac is not null,
                _ => true,
            };
            if (!ok) continue;
            string detail = Describe(card, pin, g, info);
            items.Add(new CompletionItem(g.ToString(System.Globalization.CultureInfo.InvariantCulture), CompletionKind.Constant, detail, SortText: $"0{g:00}"));
            foreach (string name in info.Arduino ?? [])
                if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    items.Add(new CompletionItem(name, CompletionKind.Constant, detail, SortText: $"1{name}"));
        }

        return [.. items.Where(i => i.Label.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))];
    }

    /// <summary>«G34 · ADC1_CH6 · solo entrada» o «G12 · ADC2_CH5 (no con Wi-Fi) · T5 · arranque: flash a 1,8 V si está alto».</summary>
    public static string Describe(McuCard card, string pin, int gpio, McuPin info)
    {
        ArgumentNullException.ThrowIfNull(card);
        ArgumentNullException.ThrowIfNull(info);
        var parts = new List<string> { pin == $"G{gpio}" ? pin : $"{pin} (G{gpio})" };
        if (info.Adc is { } adc) parts.Add(card.AdcUnit(gpio)?.Conflict == "wifi" ? $"{adc} (no con Wi-Fi)" : adc);
        if (info.Touch is { } t) parts.Add(t);
        if (info.Dac is { } d) parts.Add(d);
        if (info.InputOnly) parts.Add("solo entrada");
        if (info.Uart is { } u) parts.Add($"{u}, monitor serie");
        if (info.Strap is { } s)
            parts.Add(s switch
            {
                "flash-voltage" => "arranque: flash a 1,8 V si está alto",
                "boot-mode" => "arranque: en bajo entra en modo de carga",
                "boot-log" => "arranque: en bajo calla el registro de arranque",
                _ => "arranque",
            });
        if (card.BuiltinLed == pin) parts.Add("LED de la placa");
        return string.Join(" · ", parts);
    }

    [GeneratedRegex(@"\b(?<f>pinMode|digitalWrite|digitalRead|analogRead|analogReadMilliVolts|analogWrite|analogSetPinAttenuation|adcAttachPin|ledcAttach|ledcAttachPin|ledcAttachChannel|attachInterrupt|digitalPinToInterrupt|touchRead|touchAttachInterrupt|dacWrite|dacDisable|tone|noTone|pulseIn)\s*\(\s*(?<p>\w*)$")]
    private static partial Regex PinArgument();
}
