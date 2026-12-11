// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text.RegularExpressions;

namespace Unicomp.App.Tests.Theme;

/// <summary>
/// Regla de accesibilidad de diseno.md §3.9: todo botón cuyo contenido sea solo un icono tiene que llevar
/// <c>AutomationProperties.Name</c> para que el Narrador lo lea (mismo enfoque de prueba-grep que <see cref="NoLooseColorsTest"/>).
/// </summary>
public sealed class IconOnlyButtonsTest
{
    private static readonly Regex ButtonTag = new(
        "<(Button|ToggleButton|AppBarButton|HyperlinkButton)\\b(?<attrs>[^>/]*)(?<body>/>|>(?<inner>.*?)</\\1>)",
        RegexOptions.Singleline | RegexOptions.CultureInvariant);
    private static readonly Regex IconContent = new("Content=\"\\{StaticResource \\w*Icon\\}\"", RegexOptions.CultureInvariant);
    private static readonly Regex IconElement = new("<(FontIcon|SymbolIcon|PathIcon|BitmapIcon|ImageIcon)\\b", RegexOptions.CultureInvariant);
    private static readonly Regex LiteralContent = new("Content=\"[^\"\\{]", RegexOptions.CultureInvariant);
    private static readonly Regex TextBlockWithText = new("<TextBlock\\b[^>]*Text=\"[^\"]", RegexOptions.CultureInvariant);

    [Fact]
    public void Todo_boton_de_solo_icono_tiene_nombre_accesible()
    {
        string app = NoLooseColorsTest.AppDirectory();
        var offences = new List<string>();
        foreach (string xaml in XamlFiles(app))
        {
            string text = File.ReadAllText(xaml);
            string name = Path.GetRelativePath(app, xaml);
            foreach (Match m in ButtonTag.Matches(text))
            {
                string attrs = m.Groups["attrs"].Value;
                string inner = m.Groups["inner"].Success ? m.Groups["inner"].Value : "";
                if (!IsIconOnly(attrs, inner))
                {
                    continue;
                }

                if (!attrs.Contains("AutomationProperties.Name", StringComparison.Ordinal))
                {
                    int line = 1 + text[..m.Index].Count(c => c == '\n');
                    offences.Add($"{name}:{line}: <{m.Groups[1].Value}> de solo icono sin AutomationProperties.Name");
                }
            }
        }

        Assert.Empty(offences);
    }

    // Solo icono: el contenido es un {StaticResource XxxIcon} o dentro solo hay elementos de icono, sin texto literal.
    private static bool IsIconOnly(string attrs, string inner)
    {
        if (LiteralContent.IsMatch(attrs) && !IconContent.IsMatch(attrs))
        {
            return false;
        }

        if (IconContent.IsMatch(attrs))
        {
            return true;
        }

        return inner.Length > 0 && IconElement.IsMatch(inner) && !TextBlockWithText.IsMatch(inner);
    }

    private static IEnumerable<string> XamlFiles(string app) =>
        Directory.EnumerateFiles(app, "*.xaml", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal));
}
