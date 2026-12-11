// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.App.Views.Guide.Logic;
using Unicomp.Core.Guides;
using Unicomp.Core.Nets;

namespace Unicomp.App.Tests.Views;

/// <summary>Panel Guía (diseno.md §3.5): contador, barra, pines con la referencia del alumno, color y avisos del paso «comprobar».</summary>
public sealed class GuidePanelTests
{
    private static readonly GuideProgress Progress = new([true, true, false, false], new Dictionary<string, string> { ["R1"] = "R3", ["V1"] = "V1" }, ["c"], []);

    [Fact]
    public void Counter_and_fraction()
    {
        Assert.Equal("Paso 3 de 9", GuidePanel.Counter(2, 9));
        Assert.Equal(0.5, GuidePanel.Fraction(Progress));
        Assert.Equal(0, GuidePanel.Fraction(new GuideProgress([], new Dictionary<string, string>(), [], [])));
    }

    [Fact]
    public void Connect_text_uses_the_student_reference_and_names_the_color()
    {
        var step = new GuideStep(GuideStepKind.Connect, "cable", From: "V1.+V1", To: "R1.2", Color: "rojo");
        Assert.Equal("Une V1.+V1 con R3.2 (R1).", GuidePanel.ConnectText(step, Progress));
        Assert.Equal("Une D1.K con V1.-V1.", GuidePanel.ConnectText(step with { From = "D1.K", To = "V1.-V1" }, Progress));
        Assert.Equal("Cable rojo: la guía lo exige.", GuidePanel.ColorText(step));
        var board = new Breadboard(BreadboardKind.Points830);
        Assert.Equal("Une el hueco j28 con el hueco top+22 (junto a la columna 28).", GuidePanel.ConnectText(step with { From = "j28", To = "top+22" }, Progress, board));
        Assert.Equal("Une el hueco bot-25 (junto a la columna 31) con R3.2 (R1).", GuidePanel.ConnectText(step with { From = "bot-25" }, Progress, board));
        Assert.Equal("Cualquier color.", GuidePanel.ColorText(step with { Color = null }));
    }

    [Fact]
    public void Place_hint_says_where_the_piece_really_went()
    {
        var catalog = Unicomp.Core.Catalog.CatalogJson.ReadFile(Path.Combine(Unicomp.App.Tests.Theme.NoLooseColorsTest.RepositoryRoot(), "tests", "Unicomp.Core.Tests", "Datos", "catalogo.json"));
        var step = new GuideStep(GuideStepKind.Place, "coloca", "U1", "FC-51");
        Assert.Equal("FC-51 como fantasma en j30: clic para clavarlo, R gira, Esc cancela.", GuidePanel.PlaceHint(step with { SuggestedHole = "j30" }, catalog.Get("FC-51")));
        // Con huella y sin hueco sugerido queda clavado en la placa, no «junto a» ella.
        Assert.Contains("en un sitio libre de la protoboard", GuidePanel.PlaceHint(step, catalog.Get("FC-51")), StringComparison.Ordinal);
        Assert.Contains("en la mesa, junto a la protoboard", GuidePanel.PlaceHint(step, catalog.Get("Fuente_12V_5A")), StringComparison.Ordinal);
    }

    [Fact]
    public void Version_2_steps_have_their_texts()
    {
        var guide = new Unicomp.Core.Guides.Guide { Version = 2, Steps = [new(GuideStepKind.Info, "a", Stage: "1. Rieles"), new(GuideStepKind.Check, "b")] };
        Assert.Equal("Paso 2 de 2 · 1. Rieles", GuidePanel.Counter(guide, 1));
        Assert.Equal("Colocar RT1", GuidePanel.PlaceButton(new GuideStep(GuideStepKind.Place, "x", "RT1", "Resistencia_1k")));
        Assert.Equal("Une R3.2 (R1) con el hueco top+5.", GuidePanel.ConnectText(new GuideStep(GuideStepKind.Connect, "x", From: "R1.2", To: "top+5"), Progress));

        var measure = new GuideStep(GuideStepKind.Measure, "x", From: "R1.2", To: "bot-10", Function: Unicomp.Core.Editor.MeterFunction.VoltsDc, Expected: 0.5444, Tolerance: 0.005);
        Assert.Equal("Multímetro en V⎓: punta roja en R3.2 (R1), negra en el hueco bot-10. Esperado 544,4 mV ± 5,000 mV.", GuidePanel.MeasureText(measure, Progress));
        Assert.Equal("544,4 mV ± 5,000 mV", GuidePanel.Expected(measure));
        Assert.EndsWith("negra en el hueco bot-10 (junto a la columna 13). Esperado 544,4 mV ± 5,000 mV.", GuidePanel.MeasureText(measure, Progress, new Breadboard(BreadboardKind.Points830)), StringComparison.Ordinal);

        // Lo esperado que «Medir» dejó en el banco se quita al cambiar de paso o cerrar la guía.
        Assert.False(GuidePanel.ExpectationIsStale(null, 3));
        Assert.False(GuidePanel.ExpectationIsStale(3, 3));
        Assert.True(GuidePanel.ExpectationIsStale(3, 4));
        Assert.True(GuidePanel.ExpectationIsStale(3, null));
        Assert.Equal("Sin lectura: pulsa «Medir».", GuidePanel.ReadingText(measure, null));
        Assert.Equal("Lectura 545,0 mV: dentro de lo esperado.", GuidePanel.ReadingText(measure, 0.545));
        Assert.StartsWith("Lectura 600,0 mV: fuera", GuidePanel.ReadingText(measure, 0.6), StringComparison.Ordinal);
        Assert.StartsWith("Osciloscopio en Hz", GuidePanel.MeasureText(measure with { Instrument = GuideInstrument.Scope, Function = Unicomp.Core.Editor.MeterFunction.Frequency }, Progress), StringComparison.Ordinal);

        var catalog = Unicomp.Core.Catalog.CatalogJson.ReadFile(Path.Combine(Unicomp.App.Tests.Theme.NoLooseColorsTest.RepositoryRoot(), "tests", "Unicomp.Core.Tests", "Datos", "catalogo.json"));
        Assert.Equal("NTC1: Temperatura a 20 °C.", GuidePanel.SetText(new GuideStep(GuideStepKind.Set, "x", "NTC1", Stimulus: 20), catalog.Get("Sonda_NTC_10k_B3950")));
        Assert.Equal("M3: cursor al 51,4 %.", GuidePanel.SetText(new GuideStep(GuideStepKind.Set, "x", "M3", Position: 0.5144), catalog.Get("KY-024")));
    }

    [Fact]
    public void Check_and_status_texts()
    {
        Assert.Equal("Sin avisos: el montaje está bien.", GuidePanel.CheckText(0, 0));
        Assert.Equal("1 error por arreglar: con errores no se puede terminar.", GuidePanel.CheckText(3, 1));
        Assert.Equal("2 avisos sin errores: se puede terminar.", GuidePanel.CheckText(2, 0));
        Assert.Equal("Paso cumplido: pulsa Siguiente (Ctrl+→).", GuidePanel.StatusText(Progress, 1));
        Assert.StartsWith("Pendiente", GuidePanel.StatusText(Progress, 2), StringComparison.Ordinal);
        Assert.Equal("Sobra R9.", GuidePanel.StatusText(Progress with { Extra = ["Sobra R9."] }, 2));
    }
}
