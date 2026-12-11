// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Numerics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace Unicomp.App.Theme;

/// <summary>Las claves de Palette.xaml y Typography.xaml desde el código; el 3D y el esquema leen aquí sus colores (que siguen al tema en caliente: <c>ThemeResources.Themes.cs</c>).</summary>
internal static partial class ThemeResources
{
    // Bajo Native AOT el cast directo del objeto WinRT falla (InvalidCastException): As<T> va por QueryInterface, como en Rodaje.
    public static Brush Brush(string key) => WinRT.CastExtensions.As<Brush>(Application.Current.Resources[key]);

    public static Color Color(string key) => (Color)Application.Current.Resources[key];

    public static Style Style(string key) => WinRT.CastExtensions.As<Style>(Application.Current.Resources[key]);

    /// <summary>El color de un pincel de la paleta: sigue a los cambios de tema en caliente, a diferencia de las claves <c>*Color</c>.</summary>
    public static Color SolidColor(string brushKey) => WinRT.CastExtensions.As<SolidColorBrush>(Application.Current.Resources[brushKey]).Color;

    public static double Size(string key) => (double)Application.Current.Resources[key];

    /// <summary>El color de un alias del equipo (#RRGGBB de <c>TeamIdentity.Palette</c>, que viaja en el proyecto); gris si no se entiende.</summary>
    public static SolidColorBrush TeamBrush(string hex) =>
        new(ToColor(0xFF000000u | (uint.TryParse(hex.TrimStart('#'), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out uint rgb) ? rgb & 0xFFFFFFu : 0x808080u)));

    /// <summary>El color de un alias como RGBA de 0 a 1, para las chinchetas del 3D.</summary>
    public static Vector4 TeamVector(string hex)
    {
        Color c = TeamBrush(hex).Color;
        return new Vector4(c.R / 255f, c.G / 255f, c.B / 255f, 1f);
    }

    /// <summary>Un glifo de Icons.xaml.</summary>
    public static string Icon(string key) => (string)Application.Current.Resources[key];

    /// <summary>Un color de la paleta como RGBA de 0 a 1, para las mallas del render 3D.</summary>
    public static Vector4 Vector(string colorKey)
    {
        Color c = Color(colorKey);
        return new Vector4(c.R / 255f, c.G / 255f, c.B / 255f, c.A / 255f);
    }

    /// <summary>La clave de la paleta (sin sufijo) del color de cable que Core nombra en español: «rojo» → <c>WireRed</c>.</summary>
    public static string WireKey(string coreName) => coreName switch
    {
        "rojo" => "WireRed",
        "negro" => "WireBlack",
        "amarillo" => "WireYellow",
        "verde" => "WireGreen",
        "azul" => "WireBlue",
        "blanco" => "WireWhite",
        "naranja" => "WireOrange",
        "morado" => "WirePurple",
        "gris" => "WireGray",
        "marrón" => "WireBrown",
        "rosa" => "WirePink",
        "cian" => "WireCyan",
        _ => "TextMuted",
    };

    /// <summary>La clave de la paleta (sin sufijo) de una banda del código de colores: <c>BandColor.Violet</c> → <c>BandViolet</c>.</summary>
    public static string BandKey(Unicomp.Core.Editor.BandColor band) => "Band" + band;
}
