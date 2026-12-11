// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Catalog;
using Unicomp.Core.Geometry;
using Unicomp.Core.Warnings;

namespace Unicomp.Core.Tests;

public class WarningTests
{
    private static PinDefinition Pin(string name, PinRole role = PinRole.Passive, double? maxVoltage = null, double? nominalVoltage = null)
        => new(name, PinKind.Leg, Vector3.Zero, Vector3.Up, Role: role, MaxVoltage: maxVoltage, NominalVoltage: nominalVoltage);

    private static ComponentDefinition Def(string id, ElectricalModel model, params PinDefinition[] pins)
        => new(id, id, "pruebas", "X", pins, new(model), new(SymbolKind.Module));

    private static readonly ComponentDefinition Supply = Def("fuente", ElectricalModel.Supply, Pin("+", PinRole.PowerOut, nominalVoltage: 5), Pin("-", PinRole.Ground));
    private static readonly ComponentDefinition Wire = Def("cable", ElectricalModel.Wire, Pin("a"), Pin("b"));
    private static readonly ComponentDefinition Res = Def("r", ElectricalModel.Resistor, Pin("1"), Pin("2"));
    private static readonly ComponentDefinition Led = Def("led", ElectricalModel.Led, Pin("A", PinRole.Anode), Pin("K", PinRole.Cathode));
    private static readonly ComponentDefinition Elco = Def("elco", ElectricalModel.Capacitor, Pin("+", PinRole.Positive), Pin("-", PinRole.Negative)) with { Electrical = new(ElectricalModel.Capacitor, Polarized: true) };
    private static readonly ComponentDefinition Esp32 = Def("esp32", ElectricalModel.Module, Pin("GND", PinRole.Ground), Pin("IO2", PinRole.Input, 3.3), Pin("IO4", PinRole.Output));
    private static readonly ComponentDefinition Dip = Def("dip", ElectricalModel.None, Pin("1"), Pin("2")) with { Package = Package.Dip };

    private static ComponentPlacement Place(string id, ComponentDefinition entry, params int?[] nets)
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
