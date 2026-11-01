using Unicomp.Core.Catalog;
using Unicomp.Core.Warnings;

namespace Unicomp.Core.Tests;

public class WarningTests
{
    private static readonly CatalogEntry Supply = new("fuente", "Fuente 5 V")
    {
        Model = ElectricalModel.Supply,
        Pins = [new("+", PinRole.PowerOut, NominalVoltage: 5), new("-", PinRole.Ground)],
    };

    private static readonly CatalogEntry Wire = new("cable", "Cable") { Model = ElectricalModel.Wire, Pins = [new("a"), new("b")] };
    private static readonly CatalogEntry Res = new("r", "Resistencia") { Model = ElectricalModel.Resistor, Pins = [new("1"), new("2")] };
    private static readonly CatalogEntry Led = new("led", "LED") { Model = ElectricalModel.Led, Pins = [new("A", PinRole.Anode), new("K", PinRole.Cathode)] };

    private static readonly CatalogEntry Elco = new("elco", "Electrolítico")
    {
        Model = ElectricalModel.Capacitor,
        Limits = new(Polarized: true),
        Pins = [new("+", PinRole.Positive), new("-", PinRole.Negative)],
    };

    private static readonly CatalogEntry Esp32 = new("esp32", "ESP32")
    {
        Model = ElectricalModel.Module,
        Pins = [new("GND", PinRole.Ground), new("IO2", PinRole.Input, MaxVoltage: 3.3), new("IO4", PinRole.Output)],
    };

    private static readonly CatalogEntry Dip = new("dip", "555") { Package = Package.Dip, Pins = [new("1"), new("2")] };

    private static ComponentPlacement Place(string id, CatalogEntry entry, params int?[] nets)
        => new(id, entry, [.. entry.Pins.Select((p, i) => new PinPlacement(p.Name, nets[i]))]);

    private static string[] Codes(params ComponentPlacement[] components) => [.. WarningRules.Check(components).Select(w => w.Code)];

    [Fact]
    public void Corto_por_cable_entre_mas_y_gnd()
    {
        var codes = Codes(Place("F1", Supply, 1, 0), Place("W1", Wire, 1, 0));
        Assert.Equal(["CORTO"], codes);
    }

    [Fact]
    public void Led_sin_resistencia_e_invertido()
    {
        Assert.Equal(["LED_SIN_RESISTENCIA"], Codes(Place("F1", Supply, 1, 0), Place("D1", Led, 1, 0)));
        Assert.Equal(["LED_INVERTIDO"], Codes(Place("F1", Supply, 1, 0), Place("R1", Res, 1, 2), Place("D1", Led, 0, 2)));
        Assert.Empty(Codes(Place("F1", Supply, 1, 0), Place("R1", Res, 1, 2), Place("D1", Led, 2, 0)));
    }

    [Fact]
    public void Electrolitico_al_reves_y_pin_de_3_3_V_a_5_V()
    {
        var all = WarningRules.Check([Place("F1", Supply, 1, 0), Place("C1", Elco, 0, 1), Place("U1", Esp32, 0, 1, 3)]);
        Assert.Contains(all, w => w.Code == "ELECTROLITICO_INVERTIDO" && w.ComponentId == "C1" && w.Severity == Severity.Error);
        Assert.Contains(all, w => w.Code == "SOBRETENSION_PIN" && w.Message.Contains("IO2", StringComparison.Ordinal));
        Assert.Equal(2, all.Count);
    }

    [Fact]
    public void Salida_contra_salida_y_sin_gnd_comun()
    {
        var codes = Codes(Place("F1", Supply, 1, 0), Place("U1", Esp32, 0, null, 3), Place("U2", Esp32, 4, null, 3));
        Assert.Equal(["SALIDA_CONTRA_SALIDA", "SIN_GND_COMUN"], codes);
    }

    [Fact]
    public void Pin_a_medias_y_dip_fuera_del_canal()
    {
        var dip = new ComponentPlacement("U1", Dip, [new("1", 1), new("2", 2, Seated: false)], DipCrossesChannel: false);
        var codes = Codes(dip);
        Assert.Equal(["DIP_CANAL", "PIN_A_MEDIAS"], codes);
        Assert.All(WarningRules.Check([dip]), w => Assert.DoesNotContain('\n', w.Message));
    }
}
