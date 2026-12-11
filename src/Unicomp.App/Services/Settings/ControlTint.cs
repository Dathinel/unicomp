// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

namespace Unicomp.App.Services.Settings;

/// <summary>
/// Los colores de fábrica de <c>ControlColors.xaml</c> (los controles de WinUI) derivados del tema por su nivel: cada
/// gris sale de la clave de la paleta que lo originó (o de la mezcla de dos) y la familia del verde, el texto sobre el
/// acento y los iconos del InfoBar toman el acento y los avisos del tema. Con Grafito cada color vuelve a ser el de
/// fábrica, byte a byte (prueba; por eso el arranque con Grafito no recorre los pinceles); con Claro los grises se
/// invierten y con un acento propio toda la familia lo sigue.
/// Mismo patrón que el <c>ControlTint</c> de Rodaje, con la tabla de Unicomp.
/// </summary>
internal static class ControlTint
{
    /// <summary>Blanco en un tema oscuro y negro en uno claro: hacia donde se intensifica el texto al pasar o con el foco.</summary>
    private const string Pole = "*";

    // Un color de fábrica, de qué clave sale y, con destino, la mezcla entre dos (la cantidad reproduce el color en Grafito;
    // un destino «#RRGGBB» es un color fijo: los tonos intermedios del acento que WinUI usa en casillas y barras de progreso,
    // que en ControlColors.xaml son ya esa mezcla exacta).
    private static readonly (uint Stock, string From, string? To, double Amount)[] Levels =
    [
        (0x121212, "BackgroundColor", null, 0),
        (0x252525, "BarColor", null, 0),
        (0x222222, "PanelColor", "ControlColor", 6.0 / 15),
        (0x2B2B2B, "ControlColor", null, 0),
        (0x393939, "ControlHoverColor", null, 0),
        (0x484848, "ControlPressedColor", null, 0),
        (0x5C5C5C, "ControlBorderColor", "PanelColor", 26.0 / 90),
        (0x767676, "ControlBorderColor", null, 0),
        (0x7B7B7B, "TextDisabledColor", null, 0),
        (0x8C8C8C, "ControlBorderColor", "TextColor", 22.0 / 119),
        (0xA0A0A0, "ControlBorderColor", "TextColor", 42.0 / 119),
        (0xB3B3B3, "TextMutedColor", null, 0),
        (0xEDEDED, "TextColor", null, 0),
        (0xFFFFFF, "TextColor", Pole, 1),
        (0x3DAA6B, "AccentColor", null, 0),
        (0x55BD82, "AccentHoverColor", null, 0),
        (0x2F8E57, "AccentPressedColor", null, 0),
        (0x7DC69C, "AccentColor", "#FFFFFF", 0.33),
        (0xA8D9BC, "AccentColor", "#FFFFFF", 0.55),
        (0x297248, "AccentColor", "#000000", 0.33),
        (0x1E5536, "AccentColor", "#000000", 0.50),
        (0x0E1A12, "AccentForegroundColor", null, 0),
        (0x4A90E2, "InfoColor", null, 0),
        (0xF2B134, "WarningColor", null, 0),
        (0xE5484D, "WarningErrorColor", null, 0),
    ];

    /// <summary>Los colores de fábrica que se derivan, sin alfa.</summary>
    public static IReadOnlyList<uint> Stock { get; } = Levels.Select(l => l.Stock).ToArray();

    /// <summary>
    /// El color del tema para un color de fábrica de los controles, con el alfa de <paramref name="original"/>; <c>null</c>
    /// si no es uno de la tabla. Con <paramref name="graysToo"/> falso solo se derivan el acento y los avisos (lo que vale
    /// para los pinceles de fábrica de WinUI, cuyos grises ya cambian con su tema claro u oscuro).
    /// </summary>
    public static uint? Derive(uint original, IReadOnlyDictionary<string, uint> theme, bool graysToo = true)
    {
        ArgumentNullException.ThrowIfNull(theme);
        uint rgb = original & 0x00FFFFFF;
        foreach ((uint stock, string from, string? to, double amount) in Levels)
        {
            if (stock != rgb || (!graysToo && ColorMath.IsAchromatic(stock)))
            {
                continue;
            }

            uint color = theme[from];
            if (to is not null)
            {
                uint target = to == Pole ? TextPole(theme) : to[0] == '#' ? Parse(to) : theme[to];
                color = ColorMath.Mix(color, target, amount);
            }

            return ColorMath.WithAlpha(color, ColorMath.Alpha(original));
        }

        return null;
    }

    /// <summary>Hacia dónde se intensifica el texto: blanco si el texto es más claro que los paneles, negro si no.</summary>
    public static uint TextPole(IReadOnlyDictionary<string, uint> theme)
    {
        ArgumentNullException.ThrowIfNull(theme);
        return ColorMath.Luminance(theme["TextColor"]) > ColorMath.Luminance(theme["PanelColor"]) ? 0xFFFFFFFF : 0xFF000000;
    }

    private static uint Parse(string hex) => ColorMath.TryParse(hex, out uint argb) ? argb : throw new InvalidOperationException(hex);
}
