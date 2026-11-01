using System.Text.RegularExpressions;
using Unicomp.App.Services.Settings;

namespace Unicomp.App.Tests.Theme;

/// <summary>La tabla de grises (y del acento y los avisos) de ControlColors.xaml se deriva del tema por niveles (diseno.md §3.9, B7).</summary>
public sealed class ControlTintTests
{
    [Fact]
    public void ConGrafito_CadaColorVuelveASerElDeFabrica()
    {
        foreach (uint stock in ControlTint.Stock)
        {
            uint derived = ControlTint.Derive(0xFF000000 | stock, Themes.Graphite)!.Value;
            if (ControlTint.Approximate.Contains(stock))
            {
                // Los tonos intermedios del acento son mezclas hacia blanco o negro: a 6 unidades por canal del de fábrica.
                int off = Math.Max(Math.Abs(ColorMath.Red(derived) - ColorMath.Red(stock)), Math.Max(Math.Abs(ColorMath.Green(derived) - ColorMath.Green(stock)), Math.Abs(ColorMath.Blue(derived) - ColorMath.Blue(stock))));
                Assert.True(off <= 6, $"#{stock:X6} → #{derived:X8}");
            }
            else
            {
                Assert.Equal(0xFF000000 | stock, derived);
            }
        }

        // El alfa se conserva y lo que no es de los controles no se toca.
        Assert.Equal(0x80EDEDEDu, ControlTint.Derive(0x80EDEDED, Themes.Graphite));
        Assert.Equal(0x4D3DAA6Bu, ControlTint.Derive(0x4D3DAA6B, Themes.Graphite));
        Assert.Null(ControlTint.Derive(0x00000000, Themes.Graphite));
        Assert.Null(ControlTint.Derive(0xFF1F1F1F, Themes.Graphite));
    }

    [Fact]
    public void ConClaro_LosGrisesSeInviertenYElAcentoSeOscurece()
    {
        Assert.Equal(0xFFFFFFFFu, ControlTint.TextPole(Themes.Graphite));
        Assert.Equal(0xFF000000u, ControlTint.TextPole(Themes.Light));
        Assert.Equal(Themes.Light["TextColor"], ControlTint.Derive(0xFFEDEDED, Themes.Light));
        Assert.Equal(Themes.Light["ControlColor"], ControlTint.Derive(0xFF2B2B2B, Themes.Light));
        Assert.Equal(0xFF000000u, ControlTint.Derive(0xFFFFFFFF, Themes.Light));
        Assert.Equal(Themes.Light["AccentColor"], ControlTint.Derive(0xFF3DAA6B, Themes.Light));
        Assert.Equal(Themes.Light["InfoColor"], ControlTint.Derive(0xFF4A90E2, Themes.Light));
        // Un nivel intermedio (borde al pasar) queda entre sus dos claves y sigue siendo gris.
        uint hover = ControlTint.Derive(0xFF8C8C8C, Themes.Light)!.Value;
        Assert.True(ColorMath.IsAchromatic(hover));
        Assert.InRange(ColorMath.Red(hover), ColorMath.Red(Themes.Light["TextColor"]), ColorMath.Red(Themes.Light["ControlBorderColor"]));
        foreach (uint gray in ControlTint.Stock.Where(ColorMath.IsAchromatic))
        {
            Assert.True(ColorMath.IsAchromatic(ControlTint.Derive(0xFF000000 | gray, Themes.Light)!.Value), $"#{gray:X6}");
        }
    }

    [Fact]
    public void ConAcentoPropio_LaFamiliaDelVerdeLoSigue()
    {
        IReadOnlyDictionary<string, uint> blue = Themes.WithAccent(Themes.Graphite, 0xFF4F9DDE);
        Assert.Equal(0xFF4F9DDEu, ControlTint.Derive(0xFF3DAA6B, blue));
        Assert.Equal(blue["AccentHoverColor"], ControlTint.Derive(0xFF55BD82, blue));
        Assert.Equal(0x4D4F9DDEu, ControlTint.Derive(0x4D3DAA6B, blue));
        Assert.False(ColorMath.IsAchromatic(ControlTint.Derive(0xFF7CCB9C, blue)!.Value));
        // Para los pinceles de fábrica de WinUI solo se deriva el acento: sus grises ya cambian con su tema claro u oscuro.
        Assert.Null(ControlTint.Derive(0xFF2B2B2B, blue, graysToo: false));
        Assert.Equal(0xFF4F9DDEu, ControlTint.Derive(0xFF3DAA6B, blue, graysToo: false));
    }

    [Fact]
    public void TodosLosColoresDeControlColorsEstanEnLaTabla()
    {
        string xaml = File.ReadAllText(Path.Combine(NoLooseColorsTest.AppDirectory(), "Theme", "ControlColors.xaml"));
        var colors = new SortedSet<uint>();
        foreach (Match match in Regex.Matches(xaml, "#([0-9A-Fa-f]{6,8})\\b"))
        {
            Assert.True(ColorMath.TryParse(match.Groups[1].Value, out uint argb));
            colors.Add(argb & 0x00FFFFFF);
        }

        Assert.NotEmpty(colors);
        Assert.Empty(colors.Except(ControlTint.Stock).Select(c => $"#{c:X6}"));
    }
}
