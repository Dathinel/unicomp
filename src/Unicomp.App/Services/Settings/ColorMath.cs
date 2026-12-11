// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;

namespace Unicomp.App.Services.Settings;

/// <summary>Colores como ARGB en un <c>uint</c>, sin WinUI: contraste WCAG y ajuste del acento (diseno.md §3.9).</summary>
internal static class ColorMath
{
    /// <summary>Contraste mínimo AA del texto normal.</summary>
    public const double TextContrast = 4.5;

    /// <summary>Contraste mínimo AA de controles, bordes, iconos y texto grande.</summary>
    public const double UiContrast = 3.0;

    public static byte Alpha(uint argb) => (byte)(argb >> 24);

    public static byte Red(uint argb) => (byte)(argb >> 16);

    public static byte Green(uint argb) => (byte)(argb >> 8);

    public static byte Blue(uint argb) => (byte)argb;

    public static uint FromArgb(byte a, byte r, byte g, byte b) => ((uint)a << 24) | ((uint)r << 16) | ((uint)g << 8) | b;

    public static uint WithAlpha(uint argb, byte alpha) => (argb & 0x00FFFFFF) | ((uint)alpha << 24);

    /// <summary><c>#RRGGBB</c> o <c>#AARRGGBB</c> (el <c>#</c> es opcional) a ARGB; sin alfa, opaco.</summary>
    public static bool TryParse(string? text, out uint argb)
    {
        argb = 0;
        string hex = text?.Trim().TrimStart('#') ?? "";
        if ((hex.Length != 6 && hex.Length != 8) || !uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint value))
        {
            return false;
        }

        argb = hex.Length == 6 ? 0xFF000000 | value : value;
        return true;
    }

    /// <summary>Luminancia relativa WCAG (0 negro, 1 blanco); el alfa no cuenta.</summary>
    public static double Luminance(uint argb)
    {
        static double Channel(byte c)
        {
            double v = c / 255.0;
            return v <= 0.03928 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
        }

        return (0.2126 * Channel(Red(argb))) + (0.7152 * Channel(Green(argb))) + (0.0722 * Channel(Blue(argb)));
    }

    /// <summary>Relación de contraste WCAG, de 1 a 21.</summary>
    public static double Contrast(uint a, uint b)
    {
        double la = Luminance(a) + 0.05;
        double lb = Luminance(b) + 0.05;
        return la > lb ? la / lb : lb / la;
    }

    /// <summary>Mezcla hacia <paramref name="target"/>: 0 deja el color, 1 da el destino. Conserva el alfa.</summary>
    public static uint Mix(uint argb, uint target, double amount)
    {
        amount = Math.Clamp(amount, 0, 1);
        byte Lerp(byte from, byte to) => (byte)Math.Round(from + ((to - from) * amount));
        return FromArgb(Alpha(argb), Lerp(Red(argb), Red(target)), Lerp(Green(argb), Green(target)), Lerp(Blue(argb), Blue(target)));
    }

    public static uint Lighten(uint argb, double amount) => Mix(argb, 0xFFFFFFFF, amount);

    public static uint Darken(uint argb, double amount) => Mix(argb, 0xFF000000, amount);

    /// <summary>Un gris: los tres canales casi iguales.</summary>
    public static bool IsAchromatic(uint argb)
    {
        int max = Math.Max(Red(argb), Math.Max(Green(argb), Blue(argb)));
        int min = Math.Min(Red(argb), Math.Min(Green(argb), Blue(argb)));
        return max - min <= 8;
    }

    /// <summary>El gris opuesto (claro ↔ oscuro) con el mismo alfa.</summary>
    public static uint Invert(uint argb) => FromArgb(Alpha(argb), (byte)(255 - Red(argb)), (byte)(255 - Green(argb)), (byte)(255 - Blue(argb)));

    public static string ToHex(uint argb) => Alpha(argb) == 0xFF ? $"#{argb & 0xFFFFFF:X6}" : $"#{argb:X8}";

    /// <summary>
    /// Si <paramref name="color"/> no llega a <paramref name="minimum"/> sobre <paramref name="background"/>, lo aleja del
    /// fondo (lo oscurece sobre fondo claro, lo aclara sobre oscuro) en pasos de 2 % hasta llegar; dice si hubo que tocarlo.
    /// </summary>
    public static (uint Color, bool Adjusted) EnsureContrast(uint color, uint background, double minimum)
    {
        if (Contrast(color, background) >= minimum)
        {
            return (color, false);
        }

        uint target = Luminance(background) > 0.18 ? 0xFF000000 : 0xFFFFFFFF;
        for (int step = 1; step <= 50; step++)
        {
            uint candidate = Mix(color, target, step * 0.02);
            if (Contrast(candidate, background) >= minimum)
            {
                return (candidate, true);
            }
        }

        return (WithAlpha(target, Alpha(color)), true);
    }
}
