// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using System.Text;
using Unicomp.Core.Catalog;

namespace Unicomp.App.Views.Inspector.Logic;

/// <summary>Los textos de la ficha «Tarjeta de la placa» del inspector (diseno-micros-fisica.md §2.7, ronda F2.9), sin WinUI.</summary>
public static class BoardCardText
{
    private static readonly CultureInfo Es = Unicomp.Core.Mechanics.SpanishNumbers.Culture;

    /// <summary>La ficha: micro, memoria, placa de Arduino, ADC, PWM, buses, radio y los pines con algo que saber.</summary>
    public static string Describe(McuCard card)
    {
        ArgumentNullException.ThrowIfNull(card);
        var b = new StringBuilder();
        b.AppendLine(card.Board);
        b.AppendLine(string.Create(Es, $"{card.Chip}{(card.Module is { } m ? $" ({m})" : "")}: {card.Cores} núcleos a {card.ClockMHz:0} MHz"));
        b.AppendLine(string.Create(Es, $"Flash {card.FlashMB:0.#} MB · SRAM {card.SramKB:0} KB{(card.PsramMB > 0 ? $" · PSRAM {card.PsramMB:0.#} MB" : "")}"));
        if (card.Engine?.Fqbn is { } fqbn) b.AppendLine(Es, $"Arduino: {fqbn}");
        if (card.Logic is { } l)
            b.AppendLine(string.Create(Es, $"Lógica {l.Vdd:0.0} V (alto ≥ {l.Vih * l.Vdd:0.00} V, bajo ≤ {l.Vil * l.Vdd:0.00} V) · {l.PinMaxMa:0} mA por pin como máximo"));
        if (card.Adc is { } adc)
        {
            string units = string.Join("; ", adc.Units.Select(u => $"{u.Id}: {Range(u.Pins)}{(u.Conflict == "wifi" ? " (no con Wi-Fi)" : "")}"));
            var widest = adc.Atten.MaxBy(a => a.Max);
            b.AppendLine(string.Create(Es, $"ADC de {adc.Bits} bits · {units}{(widest is null ? "" : $" · a {widest.Db:0.#} dB lee de {widest.Min:0.00} a {widest.Max:0.00} V")}"));
        }

        if (card.Pwm is { } pwm) b.AppendLine(string.Create(Es, $"PWM {pwm.Kind.ToUpperInvariant()}: {pwm.Channels} canales, hasta {pwm.MaxBits} bits (frecuencia × 2^bits ≤ {pwm.ClockHz / 1e6:0} MHz)"));
        if (card.Buses is { } bus) b.AppendLine(Es, $"Buses: {bus.I2c} I²C, {bus.Spi} SPI, {bus.Uart} UART, {bus.I2s} I²S, {bus.Can} CAN{(bus.OneWire is null ? "" : ", 1-Wire por software")}");
        if (card.Radio is { } r) b.AppendLine("Radio: " + string.Join(", ", new[] { r.Wifi ? "Wi-Fi" : null, r.EspNow ? "ESP-NOW" : null, r.Ble ? "BLE" : null }.OfType<string>()));
        var only = card.Pins.Where(p => p.Value.InputOnly).Select(p => p.Key).ToList();
        if (only.Count > 0) b.AppendLine(Es, $"Solo entrada, sin pull-up: {string.Join(", ", only)}");
        var straps = card.Pins.Where(p => p.Value.Strap is not null).Select(p => p.Key).ToList();
        if (straps.Count > 0) b.AppendLine(Es, $"De arranque (cuidado al conectar): {string.Join(", ", straps)}");
        var flash = card.Pins.Where(p => p.Value.Flash).Select(p => p.Key).ToList();
        if (flash.Count > 0) b.AppendLine(Es, $"De la flash (no usar): {string.Join(", ", flash)}");
        if (card.BuiltinLed is { } led) b.AppendLine(Es, $"LED de la placa: {led}");
        return b.ToString().TrimEnd();
    }

    /// <summary>Lo que el micro emulado no hace, para la línea en gris.</summary>
    public static string NotEmulated(McuCard card)
    {
        ArgumentNullException.ThrowIfNull(card);
        if (card.NotEmulated.Count == 0) return "";
        return "No emulado (en la simulación no hace nada): " + string.Join(", ", card.NotEmulated.Select(n => n switch
        {
            "dac" => "DAC",
            "touch" => "pines táctiles",
            "ble" => "Bluetooth LE",
            "hall-interno" => "sensor Hall interno",
            _ => n,
        }));
    }

    private static string Range(IReadOnlyList<string> pins)
    {
        var g = pins.Select(McuCard.Gpio).OfType<int>().Order().ToList();
        // Rango con nombres de GPIO del ESP32; los de las placas AVR (A0–A5) ya se leen bien tal cual.
        return g.Count > 2 && g[^1] - g[0] + 1 == g.Count && pins.All(p => p.StartsWith('G')) ? $"G{g[0]}–G{g[^1]}" : string.Join(", ", pins);
    }
}
