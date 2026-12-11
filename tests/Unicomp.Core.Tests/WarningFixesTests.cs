// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Editor;
using Unicomp.Core.Layout3D;
using Unicomp.Core.Nets;
using Unicomp.Core.Simulation;
using Unicomp.Core.Warnings;

namespace Unicomp.Core.Tests;

/// <summary>C1, «Arreglar»: la resistencia mínima calculada en serie con el LED (C3) y separar las patas, en un paso de deshacer; cuando no se puede, un motivo y nada editado.</summary>
public class WarningFixesTests
{
    /// <summary>LED en c20 (K) y c21 (A) con la fuente directa a sus tiras: LED_SIN_RESISTENCIA.</summary>
    private static (EditorSession Session, string Led, string Supply) LedWithoutResistor(bool anodeByPin = false)
    {
        var s = new EditorSession(TestCatalog.Create());
        string led = s.Views.AddComponent("led_5mm_rojo", anchor3D: new Hole("c", 20));
        string supply = s.Views.AddComponent("fuente_dc");
        s.Views.Connect3D(Terminal.Of(new PinRef(supply, "+")), anodeByPin ? Terminal.Of(new PinRef(led, "A")) : Terminal.Of(new Hole("a", 21)), "rojo");
        s.Views.Connect3D(Terminal.Of(new PinRef(supply, "-")), Terminal.Of(new Hole("a", 20)), "negro");
        s.ViewsChanged();
        s.Settle();
        return (s, led, supply);
    }

    private static CircuitWarning Warning(EditorSession s, string code) => Assert.Single(s.Warnings, w => w.Code == code);

    [Theory]
    [InlineData(5, 1.8, 0.02, 180)]
    [InlineData(12, 1.8, 0.02, 560)]
    [InlineData(3.3, 3.2, 0.02, 5.6)]
    [InlineData(1, 2, 0.02, 1)]
    [InlineData(9, 0, 0.01, 1000)]
    public void La_resistencia_minima_sube_al_E12_siguiente(double supply, double forward, double maxAmps, double expected) =>
        Assert.Equal(expected, WarningFixes.MinimumSeriesOhms(supply, forward, maxAmps));

    [Fact]
    public void La_tension_de_alimentacion_es_la_mayor_fuente_o_salida_y_5_V_sin_ninguna()
    {
        var catalog = TestCatalog.Create();
        var c = new Circuit.Circuit();
        Assert.Equal(5, WarningFixes.SupplyVolts(c, catalog));
        c.Components.Add(new ComponentInstance("U1", "esp32_devkit_30p"));
        Assert.Equal(3.3, WarningFixes.SupplyVolts(c, catalog));
        c.Components.Add(new ComponentInstance("V1", "fuente_dc", Value: 12));
        Assert.Equal(12, WarningFixes.SupplyVolts(c, catalog));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Arreglar_LED_sin_resistencia_pone_la_minima_calculada_en_serie_y_el_LED_sigue_luciendo(bool anodeByPin)
    {
        var (s, led, supply) = LedWithoutResistor(anodeByPin);
        var warning = Warning(s, "LED_SIN_RESISTENCIA");
        Assert.True(WarningFixes.CanFix(s.Views, warning));

        Assert.True(s.Fix(warning));
        s.Settle();
        Assert.DoesNotContain(s.Warnings, w => w.Code == "LED_SIN_RESISTENCIA");
        var resistor = Assert.Single(s.Views.Circuit.Components, c => c.DefinitionId == "resistencia_330");
        Assert.Equal(180, resistor.Value); // (5 − 1,8) / 20 mA = 160 → E12 siguiente
        Assert.NotNull(s.Views.Layout.PlacementOf(resistor.Reference));
        // La fuente llega a la resistencia, la resistencia al ánodo y el cátodo sigue en la masa: el circuito queda en serie.
        var nets = AutoPlace3D.Nets(s.Views.Circuit, s.Views.Layout, s.Views.Catalog);
        Assert.True(nets.Connected(new PinRef(supply, "+"), new PinRef(resistor.Reference, "1")));
        Assert.True(nets.Connected(new PinRef(resistor.Reference, "2"), new PinRef(led, "A")));
        Assert.False(nets.Connected(new PinRef(supply, "+"), new PinRef(led, "A")));
        Assert.True(nets.Connected(new PinRef(supply, "-"), new PinRef(led, "K")));
        var snapshot = s.Live.Advance(0.05);
        Assert.Equal(LedState.On, snapshot.Leds[led].State);
        Assert.InRange(snapshot.Current(led) * 1000, 15, 20); // (5 − 1,8) / 180 ≈ 17,8 mA, por debajo de los 20 máximos

        Assert.Equal($"resistencia para {led}", s.Views.History.UndoLabel);
        s.Undo();
        s.Settle();
        Assert.DoesNotContain(s.Views.Circuit.Components, c => c.DefinitionId == "resistencia_330");
        Assert.Single(s.Warnings, w => w.Code == "LED_SIN_RESISTENCIA");
    }

    /// <summary>Como la biblioteca real: un LDR (Resistor de 10 kΩ, radial) antes que las resistencias fijas, que son la familia de 4 huecos.</summary>
    private static ComponentCatalog WithLdrFirst()
    {
        var parts = TestCatalog.Create().Components;
        var r330 = parts.Single(c => c.Id == "resistencia_330");
        var ldr = r330 with { Id = "ldr", Electrical = r330.Electrical with { Value = 10_000 }, Footprint = new(r330.Footprint!.PitchMeters, [new("1", 0, 0), new("2", 1, 0)]) };
        var r180 = r330 with { Id = "resistencia_180", Electrical = r330.Electrical with { Value = 180 } };
        return new ComponentCatalog(1, [ldr, .. parts, r180]);
    }

    [Theory]
    [InlineData(5, "resistencia_180", null, "marrón gris marrón dorado")]   // el catálogo modela 180 Ω: esa pieza, con sus bandas de fábrica
    [InlineData(12, "resistencia_330", 560.0, "verde azul marrón dorado")]  // sin modelo de 560 Ω: una resistencia fija con las bandas recalculadas
    public void Arreglar_pone_el_modelo_de_ese_valor_o_una_resistencia_fija_con_sus_bandas(double supplyVolts, string definition, double? value, string bands)
    {
        var s = new EditorSession(WithLdrFirst());
        string led = s.Views.AddComponent("led_5mm_rojo", anchor3D: new Hole("c", 20));
        string supply = s.Views.AddComponent("fuente_dc", value: supplyVolts);
        s.Views.Connect3D(Terminal.Of(new PinRef(supply, "+")), Terminal.Of(new Hole("a", 21)), "rojo");
        s.Views.Connect3D(Terminal.Of(new PinRef(supply, "-")), Terminal.Of(new Hole("a", 20)), "negro");
        s.ViewsChanged();
        s.Settle();

        Assert.True(s.Fix(Warning(s, "LED_SIN_RESISTENCIA")));
        var resistor = Assert.Single(s.Views.Circuit.Components, c => c.Reference != led && c.Reference != supply);
        Assert.Equal((definition, value), (resistor.DefinitionId, resistor.Value));
        Assert.Equal(bands, string.Join(' ', ResistorBands.Of(s.Views.Catalog.Get(resistor.DefinitionId), resistor.Value)!.Select(ResistorBands.Name)));
    }

    [Fact]
    public void Con_otra_pieza_en_la_tira_del_anodo_no_se_arregla_solo_y_no_se_edita_nada()
    {
        var (s, _, _) = LedWithoutResistor();
        s.Views.AddComponent("pulsador", anchor3D: new Hole("a", 21));
        s.ViewsChanged();
        s.Settle();
        var warning = Warning(s, "LED_SIN_RESISTENCIA");
        string? label = s.Views.History.UndoLabel;

        Assert.False(s.Fix(warning));
        Assert.Contains("tira", s.Notice, StringComparison.Ordinal);
        Assert.Equal(label, s.Views.History.UndoLabel);
        Assert.DoesNotContain(s.Views.Circuit.Components, c => c.DefinitionId == "resistencia_330");
    }

    [Fact]
    public void Arreglar_pata_fuera_de_hueco_separa_las_patas_a_la_distancia_mas_cercana_que_cabe()
    {
        var s = new EditorSession(TestCatalog.Create());
        // Huella de 4 huecos desde c61: la pata 2 caería en la columna 65, fuera de la 830.
        string r = s.Views.AddComponent("resistencia_330", anchor3D: new Hole("c", 61));
        s.ViewsChanged();
        s.Settle();
        var warning = Warning(s, "PIN_A_MEDIAS");
        Assert.True(WarningFixes.CanFix(s.Views, warning));

        Assert.True(s.Fix(warning));
        s.Settle();
        Assert.Empty(s.Warnings);
        Assert.Equal(2, s.Views.Circuit.Component(r).LegSpan);
        Assert.Equal(new Hole("c", 63), AutoPlace3D.PinHoles(s.Board, s.Views.Layout.PlacementOf(r)!, s.Views.Circuit, s.Views.Catalog).Single(x => x.Pin == "2").Hole);
        Assert.Equal($"patas de {r}", s.Views.History.UndoLabel);
    }

    [Fact]
    public void Una_pieza_sin_patas_separables_no_ofrece_arreglo()
    {
        var s = new EditorSession(TestCatalog.Create());
        // El pulsador 6x6 desde j62 deja las patas 3 y 4 en la columna 65.
        s.Views.AddComponent("pulsador_6x6", anchor3D: new Hole("j", 62));
        s.ViewsChanged();
        s.Settle();
        var warning = s.Warnings.First(w => w.Code == "PIN_A_MEDIAS");
        Assert.False(WarningFixes.CanFix(s.Views, warning));
        Assert.False(s.Fix(warning));
        Assert.NotNull(s.Notice);
    }
}
