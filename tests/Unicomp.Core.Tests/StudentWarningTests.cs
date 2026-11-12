using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Editor;
using Unicomp.Core.Geometry;
using Unicomp.Core.Nets;
using Unicomp.Core.Serialization;
using Unicomp.Core.Sync;
using Unicomp.Core.Warnings;

namespace Unicomp.Core.Tests;

public class StudentWarningTests
{
    public static TheoryData<string, bool> RuleCases
    {
        get
        {
            var data = new TheoryData<string, bool>();
            foreach (string code in new[] { "CORTO", "FUENTES_ENFRENTADAS", "DIP_CANAL", "VALOR_NO_VALIDO", "FUENTE_SIN_GND", "PIEZA_PUENTEADA", "PIN_A_MEDIAS", "SALIDA_CONTRA_SALIDA", "SOBRETENSION_PIN", "SIN_GND_COMUN", "LED_SIN_RESISTENCIA", "LED_INVERTIDO", "ELECTROLITICO_INVERTIDO" })
            {
                data.Add(code, true);
                data.Add(code, false);
            }
            return data;
        }
    }

    private static ComponentDefinition Definition(string id, ElectricalModel model, params PinRole[] roles) =>
        new(id, id, "pruebas", "X", [.. roles.Select((role, i) => new PinDefinition("p" + i, PinKind.Terminal, Vector3.Zero, Vector3.Up, ["alias" + i], role, MaxVoltage: role == PinRole.Input ? 3.3 : null, NominalVoltage: role == PinRole.PowerOut ? 5 : null))], new(model, 100, Polarized: model == ElectricalModel.Capacitor), new(SymbolKind.Module));

    private static ComponentPlacement Place(string id, ComponentDefinition definition, params int?[] nets) =>
        new(id, definition, [.. nets.Select((net, i) => new PinPlacement("alias" + i, net))]);

    [Theory]
    [MemberData(nameof(RuleCases))]
    public void Aliased_pins_preserve_the_warning_and_its_nearby_negative_case(string code, bool trigger)
    {
        var source = Definition("fuente", ElectricalModel.Supply, PinRole.PowerOut, PinRole.Ground);
        var resistor = Definition("resistencia", ElectricalModel.Resistor, PinRole.Passive, PinRole.Passive);
        var led = Definition("led", ElectricalModel.Led, PinRole.Anode, PinRole.Cathode);
        var module = Definition("modulo", ElectricalModel.Module, PinRole.Output, PinRole.Ground, PinRole.Input);
        List<ComponentPlacement> components = code switch
        {
            "CORTO" => [Place("V1", source, 1, 0), Place("S1", Definition("interruptor", ElectricalModel.Switch, PinRole.Passive, PinRole.Passive), 1, 0) with { SwitchClosed = trigger }],
            "FUENTES_ENFRENTADAS" => [Place("V1", source, 1, 0), Place("V2", source, 1, 0) with { Value = trigger ? 5.101 : 5.099 }],
            "DIP_CANAL" => [Place("U1", module with { Package = Package.Dip }, 1, 0, 2) with { DipCrossesChannel = !trigger }],
            "VALOR_NO_VALIDO" => [Place("R1", resistor, 1, 2) with { Value = trigger ? -1e-9 : 1e-9 }],
            "FUENTE_SIN_GND" => [Place("V1", trigger ? source with { Pins = [source.Pins[0]] } : source, trigger ? [1] : [1, 0])],
            "PIEZA_PUENTEADA" => [Place("R1", resistor, 1, trigger ? 1 : 2)],
            "PIN_A_MEDIAS" => [Place("R1", resistor, 1, 2) with { Pins = [new("alias0", 1, !trigger), new("alias1", 2)] }],
            "SALIDA_CONTRA_SALIDA" => [Place("U1", module, 1, 0, 3), Place("U2", module, trigger ? 1 : 2, 0, 4)],
            "SOBRETENSION_PIN" => [Place("V1", source, 1, 0) with { Value = trigger ? 3.401 : 3.399 }, Place("U1", module, 2, 0, 1)],
            "SIN_GND_COMUN" => [Place("U1", module, 1, 0, 3), Place("U2", module, 2, trigger ? 4 : 0, 5)],
            "LED_SIN_RESISTENCIA" => [Place("V1", source, 1, 0), Place("D1", led, 2, 0), Place("S1", Definition("interruptor", ElectricalModel.Switch, PinRole.Passive, PinRole.Passive), 1, 2) with { SwitchClosed = trigger }],
            "LED_INVERTIDO" => [Place("V1", source, 1, 0), Place("R1", resistor, 1, 2), Place("D1", led, trigger ? 0 : 2, trigger ? 2 : 0)],
            "ELECTROLITICO_INVERTIDO" => [Place("V1", source, 1, 0), Place("R1", resistor, 1, 2), Place("C1", Definition("electrolitico", ElectricalModel.Capacitor, PinRole.Positive, PinRole.Negative), trigger ? 0 : 2, trigger ? 2 : 0)],
            _ => throw new ArgumentOutOfRangeException(nameof(code)),
        };
        var warnings = WarningRules.Check(components);
        Assert.Equal(trigger ? [code] : Array.Empty<string>(), warnings.Select(w => w.Code));
        if (trigger)
        {
            var warning = Assert.Single(warnings);
            Assert.False(string.IsNullOrWhiteSpace(warning.ComponentId));
            Assert.False(string.IsNullOrWhiteSpace(warning.Message));
            Assert.Equal(code is "VALOR_NO_VALIDO" or "PIEZA_PUENTEADA" or "PIN_A_MEDIAS" or "SIN_GND_COMUN" or "LED_INVERTIDO" ? Severity.Warning : Severity.Error, warning.Severity);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Ground_color_warning_disappears_when_only_the_color_is_corrected(bool trigger)
    {
        var views = new CircuitViews(TestCatalog.Create());
        var source = views.AddComponent("fuente_dc");
        var r = views.AddComponent("resistencia_330");
        views.Connect(new(source, "-"), new PinRef(r, "1"), trigger ? "rojo" : "negro");
        var warnings = CircuitAnalysis.Warnings(views.Circuit, views.Catalog, views.Layout);
        Assert.Equal(trigger ? ["COLOR_CABLE"] : Array.Empty<string>(), warnings.Select(w => w.Code));
        views.SetWireColor(Assert.Single(views.Layout.Wires).Id, "negro");
        Assert.Empty(CircuitAnalysis.Warnings(views.Circuit, views.Catalog, views.Layout));
    }

    [Theory]
    [InlineData(3.3, 82)]
    [InlineData(9, 390)]
    [InlineData(24, 1200)]
    public void Automatic_LED_fix_leaves_no_other_warning_and_is_exactly_reversible(double volts, double expectedOhms)
    {
        var views = new CircuitViews(TestCatalog.Create());
        var source = views.AddComponent("fuente_dc", value: volts);
        var led = views.AddComponent("led_5mm_rojo");
        views.Connect(new(source, "+"), new(led, "A"), "rojo");
        views.Connect(new(led, "K"), new(source, "-"), "negro");
        var warning = Assert.Single(CircuitAnalysis.Warnings(views.Circuit, views.Catalog, views.Layout));
        var before = AssemblyJson.Write(views.Assembly);
        Assert.True(WarningFixes.CanFix(views, warning));
        Assert.Null(WarningFixes.Apply(views, warning));
        Assert.Empty(CircuitAnalysis.Warnings(views.Circuit, views.Catalog, views.Layout));
        var resistor = Assert.Single(views.Circuit.Components, c => c.DefinitionId == "resistencia_330");
        Assert.Equal(expectedOhms, resistor.Value);
        var after = AssemblyJson.Write(views.Assembly);
        views.Undo();
        Assert.Equal(before, AssemblyJson.Write(views.Assembly));
        views.Redo();
        Assert.Equal(after, AssemblyJson.Write(views.Assembly));
        Assert.Empty(CircuitAnalysis.Warnings(views.Circuit, views.Catalog, views.Layout));
    }

    [Theory]
    [InlineData("led-basico.json")]
    [InlineData("led-con-pulsador.json")]
    [InlineData("divisor-con-potenciometro.json")]
    [InlineData("esp32-fc51.json")]
    public void Shipped_completed_assembly_has_no_error_severity(string file)
    {
        var session = StudentTestSupport.CompleteGuide(file);
        using var live = session.Live;
        Assert.DoesNotContain(session.Warnings, warning => warning.Severity == Severity.Error);
        Assert.Equal(GuideStepCount(file), session.Views.Circuit.Components.Count + session.Views.Circuit.Wires.Count + 1);
    }

    private static int GuideStepCount(string file) => Unicomp.Core.Guides.GuideJson.ReadFile(Path.Combine(StudentTestSupport.Root, "guias", file)).Steps.Count;
}
