// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text.RegularExpressions;
using Unicomp.Core.Editor;
using Unicomp.Core.Warnings;

namespace Unicomp.Core.Tests;

/// <summary>C1: cada regla de avisos tiene título, porqué y cómo (diseno.md §3.6); el qué es el mensaje del aviso.</summary>
public class WarningTextsTests
{
    private static readonly Regex Emitted = new("(?:new(?: CircuitWarning)?|Failure)\\(\"([A-Z_]{3,})\"", RegexOptions.CultureInvariant);

    /// <summary>Los códigos que las reglas emiten, leídos del fuente para que una regla nueva sin textos haga fallar la prueba.</summary>
    private static HashSet<string> CodesInSource()
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Unicomp.slnx"))) dir = dir.Parent;
        Assert.NotNull(dir);
        string core = Path.Combine(dir.FullName, "src", "Unicomp.Core");
        var codes = new HashSet<string>(StringComparer.Ordinal) { WireColorPolicy.Code };
        foreach (string file in new[] { Path.Combine(core, "Warnings", "WarningRules.cs"), Path.Combine(core, "Sync", "CircuitAnalysis.cs"), Path.Combine(core, "Editor", "ShortCircuit.cs"), Path.Combine(core, "Editor", "LiveSimulation.cs") })
            foreach (Match m in Emitted.Matches(File.ReadAllText(file))) codes.Add(m.Groups[1].Value);
        return codes;
    }

    [Fact]
    public void Ninguna_regla_sin_las_tres_frases()
    {
        var codes = CodesInSource();
        Assert.Contains("LED_SIN_RESISTENCIA", codes);
        Assert.True(codes.Count >= 10, $"Solo se encontraron {codes.Count} códigos en el fuente.");
        Assert.Equal(codes.OrderBy(c => c, StringComparer.Ordinal), WarningTexts.Codes.OrderBy(c => c, StringComparer.Ordinal));
        foreach (string code in codes)
        {
            var text = WarningTexts.Explain(new CircuitWarning(code, "X1", "qué pasa", Severity.Warning));
            Assert.Equal("qué pasa", text.What);
            foreach (string sentence in new[] { text.Title, text.Why, text.How })
            {
                Assert.False(string.IsNullOrWhiteSpace(sentence), $"{code} sin texto");
                Assert.DoesNotContain("  ", sentence, StringComparison.Ordinal);
            }
            Assert.EndsWith(".", text.Why, StringComparison.Ordinal);
            Assert.EndsWith(".", text.How, StringComparison.Ordinal);
            Assert.True(text.Title.Length <= 32, $"{code}: título largo «{text.Title}»");
        }
    }

    [Fact]
    public void Un_codigo_sin_textos_falla_en_vez_de_salir_vacio() =>
        Assert.Throws<KeyNotFoundException>(() => WarningTexts.Explain(new CircuitWarning("REGLA_NUEVA", "X1", "m", Severity.Info)));
}
