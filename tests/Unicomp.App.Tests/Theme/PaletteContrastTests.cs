// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using System.Text.RegularExpressions;
using Unicomp.App.Services.Settings;

namespace Unicomp.App.Tests.Theme;

/// <summary>Contraste AA de la paleta (diseno.md §3.9) y Palette.xaml en sincronía con <see cref="Themes.Graphite"/>.</summary>
public sealed class PaletteContrastTests
{
    private static readonly Regex XamlColor = new("<Color x:Key=\"([A-Za-z0-9_]+)\">(#[0-9A-Fa-f]{6,8}|Transparent)</Color>", RegexOptions.CultureInvariant);

    [Fact]
    public void GrafitoYClaroCumplenAAEnCadaPareja()
    {
        var failures = new List<string>();
        foreach ((string name, IReadOnlyDictionary<string, uint> theme) in new[] { ("Grafito", Themes.Graphite), ("Claro", Themes.Light), ("Alto contraste", Themes.HighContrast), ("Crema", Themes.Cream), ("Medianoche", Themes.Midnight) })
        {
            foreach ((string fg, string bg, double minimum) in Themes.ContrastPairs)
            {
                double ratio = ColorMath.Contrast(theme[fg], theme[bg]);
                if (ratio < minimum)
                {
                    failures.Add($"{name}: {fg} sobre {bg} da {ratio.ToString("0.00", CultureInfo.InvariantCulture)}:1 (mínimo {minimum}:1)");
                }
            }
        }

        Assert.Empty(failures);
        Assert.Empty(Themes.Light.Keys.Except(Themes.Graphite.Keys));
        Assert.Empty(Themes.HighContrast.Keys.Except(Themes.Graphite.Keys));
        Assert.Empty(Themes.Cream.Keys.Except(Themes.Graphite.Keys));
        Assert.Empty(Themes.Midnight.Keys.Except(Themes.Graphite.Keys));
        Assert.True(Themes.IsLight(Themes.Cream));
        Assert.False(Themes.IsLight(Themes.Midnight));
    }

    [Fact]
    public void ElTemaDeLosAjustesSeResuelveYElAcentoPropioTraeSuFamilia()
    {
        Assert.Same(Themes.Light, Themes.Resolve(AppSettings.FollowWindowsTheme, windowsIsLight: true));
        Assert.Same(Themes.Graphite, Themes.Resolve(AppSettings.FollowWindowsTheme, windowsIsLight: false));
        Assert.Same(Themes.HighContrast, Themes.Resolve(AppSettings.HighContrastTheme, windowsIsLight: false));
        Assert.Same(Themes.HighContrast, Themes.Resolve(AppSettings.LightTheme, windowsIsLight: true, windowsHighContrast: true));
        Assert.Same(Themes.Cream, Themes.Resolve(AppSettings.CreamTheme, windowsIsLight: false));
        Assert.Same(Themes.Midnight, Themes.Resolve(AppSettings.MidnightTheme, windowsIsLight: true));
        Assert.Same(Themes.Graphite, Themes.Resolve("lo que sea", windowsIsLight: true));

        IReadOnlyDictionary<string, uint> blue = Themes.WithAccent(Themes.Light, 0xFF4F9DDE);
        Assert.True(ColorMath.Contrast(blue["AccentColor"], Themes.Light["PanelColor"]) >= ColorMath.UiContrast);
        Assert.True(ColorMath.Contrast(blue["AccentForegroundColor"], blue["AccentColor"]) >= ColorMath.TextContrast);
        Assert.Equal(0x4D, ColorMath.Alpha(blue["AccentSubtleColor"]));
        Assert.True(ColorMath.Luminance(blue["AccentHoverColor"]) < ColorMath.Luminance(blue["AccentColor"]));
        Assert.Equal(Themes.Light["PanelColor"], blue["PanelColor"]);
        Assert.Equal("#4F9DDE", ColorMath.ToHex(0xFF4F9DDE));
        Assert.Equal("#4D4F9DDE", ColorMath.ToHex(0x4D4F9DDE));
    }

    [Fact]
    public void PaletteXamlCoincideConGrafito()
    {
        string xaml = File.ReadAllText(Path.Combine(NoLooseColorsTest.AppDirectory(), "Theme", "Palette.xaml"));
        var fromXaml = new Dictionary<string, uint>(StringComparer.Ordinal);
        foreach (Match m in XamlColor.Matches(xaml))
        {
            uint argb = m.Groups[2].Value == "Transparent" ? 0 : Parse(m.Groups[2].Value);
            fromXaml[m.Groups[1].Value] = argb;
        }

        Assert.NotEmpty(fromXaml);
        Assert.Empty(fromXaml.Keys.Except(Themes.Graphite.Keys));
        Assert.Empty(Themes.Graphite.Keys.Except(fromXaml.Keys));
        Assert.Empty(fromXaml.Where(kv => Themes.Graphite[kv.Key] != kv.Value).Select(kv => $"{kv.Key}: XAML #{kv.Value:X8}, Themes #{Themes.Graphite[kv.Key]:X8}"));
    }

    [Fact]
    public void ElVerdeProtoboardCabeEnGrafitoYSeOscureceEnClaro()
    {
        (uint accent, bool adjusted) = Themes.FitAccent(Themes.Graphite, Themes.AccentDefault);
        Assert.False(adjusted);
        Assert.Equal(Themes.AccentDefault, accent);

        (accent, adjusted) = Themes.FitAccent(Themes.Light, Themes.AccentDefault);
        Assert.True(adjusted);
        Assert.True(ColorMath.Contrast(accent, Themes.Light["PanelColor"]) >= ColorMath.UiContrast);
        Assert.True(ColorMath.Luminance(accent) < ColorMath.Luminance(Themes.AccentDefault));
    }

    [Fact]
    public void LuminanciaYContrasteSonLosDeWcag()
    {
        Assert.Equal(21, ColorMath.Contrast(0xFFFFFFFF, 0xFF000000), 3);
        Assert.Equal(1, ColorMath.Luminance(0xFFFFFFFF), 6);
        Assert.Equal(0.2126, ColorMath.Luminance(0xFFFF0000), 4);
        Assert.True(ColorMath.TryParse("#3DAA6B", out uint opaque));
        Assert.Equal(Themes.AccentDefault, opaque);
        Assert.True(ColorMath.TryParse("4D3DAA6B", out uint translucent));
        Assert.Equal(0x4D3DAA6Bu, translucent);
        Assert.False(ColorMath.TryParse("#3DAA6", out _));
    }

    private static uint Parse(string hex)
    {
        Assert.True(ColorMath.TryParse(hex, out uint argb), hex);
        return argb;
    }
}
