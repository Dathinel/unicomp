using Unicomp.Core.Circuit;
using Unicomp.Core.Editor;
using Unicomp.Core.Layout3D;
using Unicomp.Core.Nets;
using Unicomp.Core.Simulation;
using Unicomp.Core.Warnings;

namespace Unicomp.Core.Tests;

/// <summary>C1, «Arreglar»: resistencia de 220 Ω en serie con el LED y separar las patas, en un paso de deshacer; cuando no se puede, un motivo y nada editado.</summary>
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
    [InlineData(false)]
    [InlineData(true)]
    public void Arreglar_LED_sin_resistencia_pone_220_ohm_en_serie_y_el_LED_sigue_luciendo(bool anodeByPin)
    {
        var (s, led, supply) = LedWithoutResistor(anodeByPin);
        var warning = Warning(s, "LED_SIN_RESISTENCIA");
        Assert.True(WarningFixes.CanFix(s.Views, warning));

        Assert.True(s.Fix(warning));
        s.Settle();
        Assert.DoesNotContain(s.Warnings, w => w.Code == "LED_SIN_RESISTENCIA");
        var resistor = Assert.Single(s.Views.Circuit.Components, c => c.DefinitionId == "resistencia_330");
        Assert.Equal(WarningFixes.SeriesResistance, resistor.Value);
        Assert.NotNull(s.Views.Layout.PlacementOf(resistor.Reference));
        // La fuente llega a la resistencia, la resistencia al ánodo y el cátodo sigue en la masa: el circuito queda en serie.
        var nets = AutoPlace3D.Nets(s.Views.Circuit, s.Views.Layout, s.Views.Catalog);
        Assert.True(nets.Connected(new PinRef(supply, "+"), new PinRef(resistor.Reference, "1")));
        Assert.True(nets.Connected(new PinRef(resistor.Reference, "2"), new PinRef(led, "A")));
        Assert.False(nets.Connected(new PinRef(supply, "+"), new PinRef(led, "A")));
        Assert.True(nets.Connected(new PinRef(supply, "-"), new PinRef(led, "K")));
        var snapshot = s.Live.Advance(0.05);
        Assert.Equal(LedState.On, snapshot.Leds[led].State);
        Assert.InRange(snapshot.Current(led) * 1000, 10, 16); // (5 - 1,8) / 220 ≈ 14,5 mA

        Assert.Equal($"resistencia para {led}", s.Views.History.UndoLabel);
        s.Undo();
        s.Settle();
        Assert.DoesNotContain(s.Views.Circuit.Components, c => c.DefinitionId == "resistencia_330");
        Assert.Single(s.Warnings, w => w.Code == "LED_SIN_RESISTENCIA");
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
