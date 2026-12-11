// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text.RegularExpressions;

namespace Unicomp.App.Tests.Theme;

/// <summary>Regla dura de diseno.md §3.9: fuera de Theme\ ninguna vista usa color ni tamaño que no sea clave de la paleta.</summary>
public sealed class NoLooseColorsTest
{
    private static readonly Regex HexColor = new("#[0-9A-Fa-f]{6,8}\\b", RegexOptions.CultureInvariant);
    private static readonly Regex LiteralFontSize = new("FontSize=\"[0-9]", RegexOptions.CultureInvariant);
    private static readonly Regex ResourceUse = new("\\{(?:Theme|Static)Resource ([A-Za-z0-9_]+)\\}", RegexOptions.CultureInvariant);
    private static readonly Regex ResourceKey = new("x:Key=\"([A-Za-z0-9_]+)\"", RegexOptions.CultureInvariant);
    private static readonly Regex LooseCodeColor = new("\\b(?:Colors\\.[A-Z][A-Za-z]+|Color\\.FromArgb\\()", RegexOptions.CultureInvariant);

    [Fact]
    public void LosXamlFueraDeThemeSoloUsanClavesDeLaPaleta()
    {
        string app = AppDirectory();
        string themeDir = Path.Combine(app, "Theme");
        var themeKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (string xaml in Directory.EnumerateFiles(themeDir, "*.xaml"))
        {
            foreach (Match m in ResourceKey.Matches(File.ReadAllText(xaml)))
            {
                themeKeys.Add(m.Groups[1].Value);
            }
        }

        Assert.Contains("AccentBrush", themeKeys);
        var offences = new List<string>();
        foreach (string xaml in SourceFiles(app, "*.xaml").Where(f => !f.StartsWith(themeDir, StringComparison.OrdinalIgnoreCase)))
        {
            string text = File.ReadAllText(xaml);
            string name = Path.GetRelativePath(app, xaml);
            var localKeys = new HashSet<string>(ResourceKey.Matches(text).Select(m => m.Groups[1].Value), StringComparer.Ordinal);
            offences.AddRange(HexColor.Matches(text).Select(m => $"{name}: color suelto {m.Value}"));
            offences.AddRange(LiteralFontSize.Matches(text).Select(m => $"{name}: tamaño suelto {m.Value}"));
            offences.AddRange(ResourceUse.Matches(text).Select(m => m.Groups[1].Value)
                .Where(key => !themeKeys.Contains(key) && !localKeys.Contains(key))
                .Select(key => $"{name}: clave ajena a la paleta {key}"));
        }

        Assert.Empty(offences);
    }

    [Fact]
    public void ElCodigoDeLasVistasNoCreaColoresSueltos()
    {
        string app = AppDirectory();
        var offences = new List<string>();
        foreach (string cs in SourceFiles(app, "*.cs").Where(f => !f.Contains($"{Path.DirectorySeparatorChar}Theme{Path.DirectorySeparatorChar}", StringComparison.Ordinal)))
        {
            offences.AddRange(LooseCodeColor.Matches(File.ReadAllText(cs)).Select(m => $"{Path.GetRelativePath(app, cs)}: {m.Value}"));
        }

        Assert.Empty(offences);
    }

    private static IEnumerable<string> SourceFiles(string app, string pattern) =>
        Directory.EnumerateFiles(app, pattern, SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal));

    internal static string AppDirectory() => Path.Combine(RepositoryRoot(), "src", "Unicomp.App");

    internal static string RepositoryRoot()
    {
        for (DirectoryInfo? dir = new(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Unicomp.slnx")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException("No encuentro Unicomp.slnx subiendo desde las pruebas.");
    }
}
