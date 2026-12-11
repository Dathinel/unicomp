// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

namespace Unicomp.App.Services.Settings;

/// <summary>
/// Los temas de serie como datos (clave <c>*Color</c> de Palette.xaml → ARGB), las parejas que deben cumplir AA y el
/// ajuste del acento. Grafito es la fuente de Palette.xaml (una prueba exige que coincidan); <c>ThemeResources.ApplyTheme</c>
/// lleva cualquiera de ellos a los pinceles en caliente (B7, diseno.md §5).
/// </summary>
internal static class Themes
{
    public const uint AccentDefault = 0xFF3DAA6B;

    /// <summary>Parejas que deben cumplir AA: texto sobre fondo (4,5:1) y acento, bordes y avisos sobre su fondo (3:1).</summary>
    public static IReadOnlyList<(string Foreground, string Background, double Minimum)> ContrastPairs { get; } =
    [
        ("TextColor", "PanelColor", ColorMath.TextContrast),
        ("TextColor", "BackgroundColor", ColorMath.TextContrast),
        ("TextColor", "BarColor", ColorMath.TextContrast),
        ("TextColor", "ControlColor", ColorMath.TextContrast),
        ("TextColor", "CanvasColor", ColorMath.TextContrast),
        ("TextMutedColor", "PanelColor", ColorMath.TextContrast),
        ("TextMutedColor", "BarColor", ColorMath.TextContrast),
        ("AccentForegroundColor", "AccentColor", ColorMath.TextContrast),
        ("AccentColor", "PanelColor", ColorMath.UiContrast),
        ("AccentColor", "BarColor", ColorMath.UiContrast),
        ("ControlBorderColor", "PanelColor", ColorMath.UiContrast),
        ("WarningErrorColor", "PanelColor", ColorMath.UiContrast),
        ("WarningColor", "PanelColor", ColorMath.UiContrast),
        ("InfoColor", "PanelColor", ColorMath.UiContrast),
    ];

    public static IReadOnlyDictionary<string, uint> Graphite { get; } = new Dictionary<string, uint>(StringComparer.Ordinal)
    {
        ["BackgroundColor"] = 0xFF121212, ["BarColor"] = 0xFF252525, ["PanelColor"] = 0xFF1C1C1C, ["CanvasColor"] = 0xFF1F1F21,
        ["ControlColor"] = 0xFF2B2B2B, ["ControlHoverColor"] = 0xFF393939, ["ControlPressedColor"] = 0xFF484848,
        ["StrokeColor"] = 0xFF393939, ["ControlBorderColor"] = 0xFF767676,
        ["TextColor"] = 0xFFEDEDED, ["TextMutedColor"] = 0xFFB3B3B3, ["TextDisabledColor"] = 0xFF7B7B7B,
        ["AccentColor"] = AccentDefault, ["AccentHoverColor"] = 0xFF55BD82, ["AccentPressedColor"] = 0xFF2F8E57,
        ["AccentSubtleColor"] = 0x4D3DAA6B, ["AccentForegroundColor"] = 0xFF0E1A12, ["TransparentColor"] = 0x00000000,
        ["WarningErrorColor"] = 0xFFE5484D, ["WarningColor"] = 0xFFF2B134, ["InfoColor"] = 0xFF4A90E2,
        ["SelectionColor"] = 0xFFF2D16B, ["GhostColor"] = 0xFF6BD98A, ["NetHighlightColor"] = 0xFF33E6FF, ["GuideMarkerColor"] = 0xFFFF4DE6,
        ["PendingColor"] = 0xFFFF991A, ["ProbePlusColor"] = 0xFFE62626, ["ProbeMinusColor"] = 0xFF1A1A1A, ["Scope1Color"] = 0xFFF2C230, ["Scope2Color"] = 0xFF33C8E6, ["Scope3Color"] = 0xFFE64DB8, ["Scope4Color"] = 0xFF7B93FF,
        ["FlowLowColor"] = 0xFF3366FF, ["FlowHighColor"] = 0xFFFF4026, ["SmokeColor"] = 0xFF9AA0A6, ["SchematicPinColor"] = 0xFF4A90E2, ["SchematicWireColor"] = 0xFFC84A3F,
        ["BoardLabelColor"] = 0xFF3A3A3A, ["GridColor"] = 0xFF28282A,
        ["WireRedColor"] = 0xFFD92626, ["WireBlackColor"] = 0xFF1F1F1F, ["WireYellowColor"] = 0xFFF2C733,
        ["WireGreenColor"] = 0xFF2E9E4D, ["WireBlueColor"] = 0xFF3373E6, ["WireWhiteColor"] = 0xFFEBEBEB,
        ["BandBlackColor"] = 0xFF1A1A1A, ["BandBrownColor"] = 0xFF7B4B1F, ["BandRedColor"] = 0xFFD12F2F, ["BandOrangeColor"] = 0xFFF07E1A,
        ["BandYellowColor"] = 0xFFF2D21B, ["BandGreenColor"] = 0xFF2F9E44, ["BandBlueColor"] = 0xFF2F6FD6, ["BandVioletColor"] = 0xFF8A3FC2,
        ["BandGrayColor"] = 0xFF8C8C8C, ["BandWhiteColor"] = 0xFFF2F2F2, ["BandGoldColor"] = 0xFFC9A227, ["BandSilverColor"] = 0xFFBFC4C9,
        ["WireOrangeColor"] = 0xFFF07A1A, ["WirePurpleColor"] = 0xFF8A4FD6, ["WireGrayColor"] = 0xFF8C8C8C,
        ["WireBrownColor"] = 0xFF8B5A2B, ["WirePinkColor"] = 0xFFF26FB5, ["WireCyanColor"] = 0xFF2BC4D9,
        // «Papel» de la vista previa del informe (D1): fijo en todos los temas porque el HTML exportado también es blanco.
        ["PaperColor"] = 0xFFFFFFFF, ["PaperInkColor"] = 0xFF000000, ["PaperInkSoftColor"] = 0xFF555555, ["PaperAccentColor"] = 0xFF0A6EBD,
    };

    /// <summary>Grises invertidos, verde oscurecido hasta AA sobre el panel claro y avisos más oscuros; el dominio no cambia.</summary>
    public static IReadOnlyDictionary<string, uint> Light { get; } = With(Graphite, new Dictionary<string, uint>(StringComparer.Ordinal)
    {
        ["BackgroundColor"] = 0xFFE6E6E6, ["BarColor"] = 0xFFDCDCDC, ["PanelColor"] = 0xFFF3F3F3, ["CanvasColor"] = 0xFFECECEE,
        ["ControlColor"] = 0xFFFFFFFF, ["ControlHoverColor"] = 0xFFE9E9E9, ["ControlPressedColor"] = 0xFFDADADA,
        ["StrokeColor"] = 0xFFCFCFCF, ["ControlBorderColor"] = 0xFF858585,
        ["TextColor"] = 0xFF1A1A1A, ["TextMutedColor"] = 0xFF5C5C5C, ["TextDisabledColor"] = 0xFF9A9A9A,
        ["AccentColor"] = 0xFF27804D, ["AccentHoverColor"] = 0xFF2F9A5D, ["AccentPressedColor"] = 0xFF1F6A3F,
        ["AccentSubtleColor"] = 0x4D27804D, ["AccentForegroundColor"] = 0xFFFFFFFF,
        ["WarningColor"] = 0xFF8F6400, ["InfoColor"] = 0xFF2F6FBF, ["GridColor"] = 0xFFE2E2E4,
        ["Scope1Color"] = 0xFF9A7400, ["Scope2Color"] = 0xFF0A7F99, ["Scope3Color"] = 0xFFB0237F, ["Scope4Color"] = 0xFF3550C8,
    });

    /// <summary>Negro, blanco y cian (la combinación «Alto contraste» de Windows); los colores de dominio no cambian.</summary>
    public static IReadOnlyDictionary<string, uint> HighContrast { get; } = With(Graphite, new Dictionary<string, uint>(StringComparer.Ordinal)
    {
        ["BackgroundColor"] = 0xFF000000, ["BarColor"] = 0xFF000000, ["PanelColor"] = 0xFF000000, ["CanvasColor"] = 0xFF000000,
        ["ControlColor"] = 0xFF000000, ["ControlHoverColor"] = 0xFF1A1A1A, ["ControlPressedColor"] = 0xFF333333,
        ["StrokeColor"] = 0xFFFFFFFF, ["ControlBorderColor"] = 0xFFFFFFFF,
        ["TextColor"] = 0xFFFFFFFF, ["TextMutedColor"] = 0xFFFFFFFF, ["TextDisabledColor"] = 0xFFA6A6A6,
        ["AccentColor"] = 0xFF1AEBFF, ["AccentHoverColor"] = 0xFF66F0FF, ["AccentPressedColor"] = 0xFF00C8DC,
        ["AccentSubtleColor"] = 0x4D1AEBFF, ["AccentForegroundColor"] = 0xFF000000, ["GridColor"] = 0xFF333333,
    });

    /// <summary>Crema sobre Light: papel y marrón, inspirado en CreamUI de @sammwyy (Apache-2.0) con colores propios.</summary>
    public static IReadOnlyDictionary<string, uint> Cream { get; } = With(Light, new Dictionary<string, uint>(StringComparer.Ordinal)
    {
        ["BackgroundColor"] = 0xFFFBF6EE, ["BarColor"] = 0xFFEDE0CF, ["PanelColor"] = 0xFFF5EBDD, ["CanvasColor"] = 0xFFF3E9DB,
        ["ControlColor"] = 0xFFFDF9F3, ["ControlHoverColor"] = 0xFFE9D9C5, ["ControlPressedColor"] = 0xFFDDC7AE,
        ["StrokeColor"] = 0xFFD8C6B0, ["ControlBorderColor"] = 0xFF92765D,
        ["TextColor"] = 0xFF39291F, ["TextMutedColor"] = 0xFF705441, ["TextDisabledColor"] = 0xFF836B58,
        ["AccentColor"] = 0xFF9C482B, ["AccentHoverColor"] = 0xFF8A3E24, ["AccentPressedColor"] = 0xFF7A3320,
        ["AccentSubtleColor"] = 0x4D9C482B, ["AccentForegroundColor"] = 0xFFFFF9F0,
        ["WarningColor"] = 0xFF8F6400, ["InfoColor"] = 0xFF4A6FA8, ["GridColor"] = 0xFFEADBC9,
    });

    /// <summary>Medianoche sobre Grafito: azul noche con acento cielo; los colores de dominio no cambian.</summary>
    public static IReadOnlyDictionary<string, uint> Midnight { get; } = With(Graphite, new Dictionary<string, uint>(StringComparer.Ordinal)
    {
        ["BackgroundColor"] = 0xFF0D1420, ["BarColor"] = 0xFF1C2C43, ["PanelColor"] = 0xFF162235, ["CanvasColor"] = 0xFF101A2B,
        ["ControlColor"] = 0xFF22344D, ["ControlHoverColor"] = 0xFF2C4260, ["ControlPressedColor"] = 0xFF365172,
        ["StrokeColor"] = 0xFF2A3D57, ["ControlBorderColor"] = 0xFF728CAA,
        ["TextColor"] = 0xFFE6EFFA, ["TextMutedColor"] = 0xFFA7BCD6, ["TextDisabledColor"] = 0xFF8098B5,
        ["AccentColor"] = 0xFF87C5FF, ["AccentHoverColor"] = 0xFFA5D4FF, ["AccentPressedColor"] = 0xFF6AAEE0,
        ["AccentSubtleColor"] = 0x4D87C5FF, ["AccentForegroundColor"] = 0xFF0D1420,
        ["GridColor"] = 0xFF1B2B40,
    });

    /// <summary>
    /// El tema de los ajustes: «windows» da Claro o Grafito según el modo de Windows; con el contraste alto de Windows
    /// activo manda Alto contraste, diga lo que diga el ajuste.
    /// </summary>
    public static IReadOnlyDictionary<string, uint> Resolve(string? setting, bool windowsIsLight, bool windowsHighContrast = false) =>
        windowsHighContrast ? HighContrast : setting switch
        {
            AppSettings.LightTheme => Light,
            AppSettings.HighContrastTheme => HighContrast,
            AppSettings.CreamTheme => Cream,
            AppSettings.MidnightTheme => Midnight,
            AppSettings.FollowWindowsTheme => windowsIsLight ? Light : Graphite,
            _ => Graphite,
        };

    /// <summary>
    /// El tema con un acento propio ya pasado por <see cref="FitAccent"/>: el color, sus variantes al pasar y pulsado, la
    /// selección translúcida y el texto encima (negro o blanco, el que llegue a 4,5:1).
    /// </summary>
    public static IReadOnlyDictionary<string, uint> WithAccent(IReadOnlyDictionary<string, uint> theme, uint accent)
    {
        ArgumentNullException.ThrowIfNull(theme);
        uint fitted = FitAccent(theme, accent).Accent;
        bool light = IsLight(theme);
        return With(theme, new Dictionary<string, uint>(StringComparer.Ordinal)
        {
            ["AccentColor"] = fitted,
            ["AccentHoverColor"] = light ? ColorMath.Darken(fitted, 0.12) : ColorMath.Lighten(fitted, 0.18),
            ["AccentPressedColor"] = ColorMath.Darken(fitted, light ? 0.25 : 0.13),
            ["AccentSubtleColor"] = ColorMath.WithAlpha(fitted, 0x4D),
            ["AccentForegroundColor"] = ColorMath.Luminance(fitted) > 0.18 ? 0xFF000000 : 0xFFFFFFFF,
        });
    }

    /// <summary>Un tema es claro si su panel lo es: entonces los controles de WinUI se visten con su tema claro.</summary>
    public static bool IsLight(IReadOnlyDictionary<string, uint> theme)
    {
        ArgumentNullException.ThrowIfNull(theme);
        return ColorMath.Luminance(theme["PanelColor"]) > 0.5;
    }

    /// <summary>El acento que llega a 3:1 sobre los paneles del tema (si el elegido no llega, se aleja del fondo) y si hubo que tocarlo.</summary>
    public static (uint Accent, bool Adjusted) FitAccent(IReadOnlyDictionary<string, uint> theme, uint accent)
    {
        ArgumentNullException.ThrowIfNull(theme);
        return ColorMath.EnsureContrast(ColorMath.WithAlpha(accent, 0xFF), theme["PanelColor"], ColorMath.UiContrast);
    }

    private static Dictionary<string, uint> With(IReadOnlyDictionary<string, uint> theme, Dictionary<string, uint> changes)
    {
        var result = new Dictionary<string, uint>(theme, StringComparer.Ordinal);
        foreach ((string key, uint color) in changes)
        {
            result[key] = color;
        }

        return result;
    }
}
