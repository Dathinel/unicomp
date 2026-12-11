// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text;
using Unicomp.App.Services.Shortcuts;
using Unicomp.App.Tests.Theme;

namespace Unicomp.App.Tests.Shortcuts;

/// <summary>
/// <c>docs/guia/atajos.md</c> se genera desde el catálogo y tiene que estar al día. Si cambia un atajo de fábrica, se
/// regenera con <c>UNICOMP_ESCRIBIR_ATAJOS=1</c> (la prueba escribe el archivo en lugar de compararlo).
/// </summary>
public sealed class ShortcutGuideTests
{
    private const string WriteVariable = "UNICOMP_ESCRIBIR_ATAJOS";

    [Fact]
    public void The_guide_in_the_repository_is_the_generated_one()
    {
        string expected = ShortcutGuide.ToMarkdown();
        string path = Path.Combine(NoLooseColorsTest.RepositoryRoot(), ShortcutGuide.GuidePath.Replace('/', Path.DirectorySeparatorChar));
        if (Environment.GetEnvironmentVariable(WriteVariable) == "1")
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, expected, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }

        Assert.True(File.Exists(path), $"No está {path}.");
        string actual = File.ReadAllText(path).Replace("\r\n", "\n", StringComparison.Ordinal);
        Assert.True(expected == actual, $"{ShortcutGuide.GuidePath} no coincide con el catálogo: regenérala con {WriteVariable}=1.");
    }

    [Fact]
    public void The_guide_lists_every_action_by_group()
    {
        string markdown = ShortcutGuide.ToMarkdown();

        Assert.StartsWith("# Atajos de teclado", markdown, StringComparison.Ordinal);
        Assert.Contains("\n## Archivo\n\n| Acción | Tecla |\n|---|---|\n| Nuevo | Ctrl+N |\n", markdown, StringComparison.Ordinal);
        Assert.Contains("| Guardar como… | Ctrl+Mayús+S |", markdown, StringComparison.Ordinal);
        Assert.Contains("| Simular o parar | F5, Espacio |", markdown, StringComparison.Ordinal);
        Assert.Contains("| Mover la selección | ←, →, ↑, ↓ |", markdown, StringComparison.Ordinal);
        Assert.Contains("Sin tecla de fábrica: Exportar PNG del montaje…", markdown, StringComparison.Ordinal);
        Assert.All(ShortcutGroups.Order, g => Assert.Contains("\n## " + ShortcutGroups.Display(g) + "\n", markdown, StringComparison.Ordinal));
        Assert.All(ShortcutCatalog.All, a => Assert.Contains(a.Label, markdown, StringComparison.Ordinal));
    }
}
