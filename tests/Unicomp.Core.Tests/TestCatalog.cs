// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Catalog;
using Unicomp.Core.Geometry;

namespace Unicomp.Core.Tests;

/// <summary>Catálogo mínimo con las piezas de los labs: fuente, resistencia, LED 5 mm, ESP32 DevKit 30P, pulsador, interruptor, potenciómetro y zumbador.</summary>
public static class TestCatalog
{
    private static readonly Vector3 Down = new(0, -1, 0);
    private static readonly Vector3 Up = new(0, 1, 0);

    // Orden del índice de la biblioteca: EN..VIN (lado 1) y G23..3V3 (lado 2).
    public static readonly string[] Esp32Pins =
    [
        "EN", "G36", "G39", "G34", "G35", "G32", "G33", "G25", "G26", "G27", "G14", "G12", "G13", "GND", "VIN",
        "G23", "G22", "TX", "RX", "G21", "G19", "G18", "G5", "G17", "G16", "G4", "G2", "G15", "GND_2", "3V3",
    ];

    public static ComponentCatalog Create()
    {
        var p = Breadboard830Pitch;
        var source = new ComponentDefinition("fuente_dc", "Fuente DC", "fuentes", "V",
            [new("+", PinKind.Terminal, new(0, 0.01f, 0.005f), Up, Role: PinRole.PowerOut, NominalVoltage: 5), new("-", PinKind.Terminal, new(0, 0.01f, -0.005f), Up, Role: PinRole.Ground)],
            new(ElectricalModel.Supply, 5), new(SymbolKind.Source));
        var resistor = new ComponentDefinition("resistencia_330", "Resistencia 330 Ω", "pasivos", "R",
            [new("1", PinKind.Leg, new(0, 0, 0), Down), new("2", PinKind.Leg, new(4 * p, 0, 0), Down)],
            new(ElectricalModel.Resistor, 330, 0, 0.25), new(SymbolKind.Resistor),
            new(p, [new("1", 0, 0), new("2", 4, 0)]));
        var led = new ComponentDefinition("led_5mm_rojo", "LED 5 mm rojo", "optoelectrónica", "LED",
            [new("A", PinKind.Leg, new(p, 0, 0), Down, ["anodo"], PinRole.Anode), new("K", PinKind.Leg, new(0, 0, 0), Down, ["catodo"], PinRole.Cathode)],
            new(ElectricalModel.Led, 1.8, 0, 0.02), new(SymbolKind.Led),
            new(p, [new("A", 1, 0), new("K", 0, 0)]));
        // El ESP32 cruza el canal: lado 1 en la fila del ancla (j, z = -13,97 mm), lado 2 nueve filas más abajo (a, +13,97 mm).
        var espPins = Esp32Pins.Select((n, i) => new PinDefinition(n, PinKind.Male,
            new((i % 15) * p, 0, i < 15 ? -0.01397f : 0.01397f), Down, Role: EspRole(n), MaxVoltage: n[0] == 'G' && n != "GND" ? 3.3 : null,
            NominalVoltage: n == "3V3" ? 3.3 : null)).ToList();
        var espFootprint = new Footprint(p, Esp32Pins.Select((n, i) => new FootprintPin(n, i % 15, i < 15 ? 0 : -9)).ToList());
        var esp = new ComponentDefinition("esp32_devkit_30p", "ESP32 DevKit 30P", "micros", "U",
            espPins, new(ElectricalModel.Microcontroller, 3.3, 3.6, 0.02), new(SymbolKind.Module, Esp32Pins), espFootprint);
        var button = new ComponentDefinition("pulsador", "Pulsador", "basicos", "S",
            [new("1", PinKind.Leg, new(0, 0, 0), Down), new("2", PinKind.Leg, new(2 * p, 0, 0), Down)],
            new(ElectricalModel.Switch, 0, 0, 0.05), new(SymbolKind.Switch),
            new(p, [new("1", 0, 0), new("2", 2, 0)]));
        var button6 = new ComponentDefinition("pulsador_6x6", "Pulsador 6x6", "basicos", "S",
            [new("1", PinKind.Leg, new(0, 0, 0), Down), new("2", PinKind.Leg, new(0, 0, 7 * p), Down), new("3", PinKind.Leg, new(3 * p, 0, 0), Down), new("4", PinKind.Leg, new(3 * p, 0, 7 * p), Down)],
            new(ElectricalModel.Switch), new(SymbolKind.Switch),
            new(p, [new("1", 0, 0), new("2", 0, -5), new("3", 3, 0), new("4", 3, -5)]))  // de j a e: 7 pasos cruzando el canal
        { Bonds = [["1", "3"], ["2", "4"]] };
        // DIP de 8: dos filas a 7,62 mm (de e a f), pines 1-4 en el ancla y 5-8 enfrente.
        var dip = new ComponentDefinition("dip8", "DIP 8", "integrados", "U",
            [.. Enumerable.Range(1, 8).Select(n => new PinDefinition(n.ToString(System.Globalization.CultureInfo.InvariantCulture), PinKind.Leg, new((n <= 4 ? n - 1 : 8 - n) * p, 0, n <= 4 ? 0 : -3 * p), Down))],
            new(ElectricalModel.None), new(SymbolKind.Ic),
            new(p, [.. Enumerable.Range(1, 8).Select(n => new FootprintPin(n.ToString(System.Globalization.CultureInfo.InvariantCulture), n <= 4 ? n - 1 : 8 - n, n <= 4 ? 0 : 1))]))
        { Package = Package.Dip };
        var fc51 = new ComponentDefinition("fc-51", "FC-51", "sensores", "U",
            [new("GND", PinKind.Male, new(0, 0.005f, 0), new(1, 0, 0), Role: PinRole.Ground), new("OUT", PinKind.Male, new(0, 0.005f, p), new(1, 0, 0), Role: PinRole.Output), new("VCC", PinKind.Male, new(0, 0.005f, 2 * p), new(1, 0, 0), Role: PinRole.PowerIn)],
            new(ElectricalModel.Module), new(SymbolKind.Module));
        var toggle = new ComponentDefinition("interruptor", "Interruptor", "basicos", "S",
            [new("1", PinKind.Leg, new(0, 0, 0), Down), new("2", PinKind.Leg, new(2 * p, 0, 0), Down)],
            new(ElectricalModel.Switch, 0, 0, 0.05), new(SymbolKind.Switch),
            new(p, [new("1", 0, 0), new("2", 2, 0)]));
        var buzzer = new ComponentDefinition("zumbador", "Zumbador 12 mm", "basicos", "BZ",
            [new("+", PinKind.Leg, new(0, 0, 0), Down), new("-", PinKind.Leg, new(3 * p, 0, 0), Down)],
            new(ElectricalModel.Module, 0, 5, 0.03), new(SymbolKind.Module),
            new(p, [new("+", 0, 0), new("-", 3, 0)]));
        var pot = new ComponentDefinition("potenciometro_10k", "Potenciómetro 10 kΩ", "pasivos", "RV",
            [new("1", PinKind.Leg, new(0, 0, 0), Down), new("2", PinKind.Leg, new(p, 0, 0), Down), new("3", PinKind.Leg, new(2 * p, 0, 0), Down)],
            new(ElectricalModel.Potentiometer, 10000), new(SymbolKind.Module),
            new(p, [new("1", 0, 0), new("2", 1, 0), new("3", 2, 0)]));
        return new ComponentCatalog(1, [source, resistor, led, esp, button, button6, fc51, dip, pot, toggle, buzzer]);
    }

    private static PinRole EspRole(string pin) => pin switch
    {
        "GND" or "GND_2" => PinRole.Ground,
        "3V3" => PinRole.PowerOut,
        "VIN" => PinRole.PowerIn,
        "G34" or "G35" or "G36" or "G39" => PinRole.Input,
        _ => PinRole.Bidirectional,
    };

    private const float Breadboard830Pitch = 0.00254f;
}
