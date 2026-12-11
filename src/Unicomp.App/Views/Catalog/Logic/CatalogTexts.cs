// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using Unicomp.Core.Catalog;
using Unicomp.Core.Schematic;

namespace Unicomp.App.Views.Catalog.Logic;

/// <summary>Los textos en español de la pista y la Ficha de un componente, montados solo con lo que trae el catálogo.</summary>
public static class CatalogTexts
{
    /// <summary>Valor de fábrica con unidad («330 Ω», «100 nF», «12 V») o vacío.</summary>
    public static string Value(ComponentDefinition definition) => SymbolShapes.ValueText(definition, null);

    /// <summary>Descripción y patillaje resumido para la pista del catálogo.</summary>
    public static string Tooltip(ComponentDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        var external = definition.Pins.Where(p => !p.Internal).ToList();
        string pins = string.Join(" · ", external.Take(12).Select(p => p.Role == PinRole.Passive ? p.Name : $"{p.Name} ({Role(p.Role)})"));
        if (external.Count > 12) pins += " …";
        string head = string.IsNullOrWhiteSpace(definition.Description) ? definition.Name : definition.Description!;
        return pins.Length == 0 ? head : $"{head}\nPines: {pins}";
    }

    public static string Role(PinRole role) => role switch
    {
        PinRole.Anode => "ánodo",
        PinRole.Cathode => "cátodo",
        PinRole.Positive => "positivo",
        PinRole.Negative => "negativo",
        PinRole.PowerOut => "salida de alimentación",
        PinRole.PowerIn => "entrada de alimentación",
        PinRole.Ground => "masa",
        PinRole.Input => "entrada",
        PinRole.Output => "salida",
        PinRole.Bidirectional => "entrada/salida",
        _ => "",
    };

    public static string Kind(PinKind kind) => kind switch
    {
        PinKind.Male => "macho",
        PinKind.Female => "hembra",
        PinKind.Leg => "pata",
        PinKind.Terminal => "borne",
        PinKind.Jst => "JST",
        PinKind.Pad => "pad",
        PinKind.Wire => "cable",
        PinKind.Usb => "USB",
        PinKind.Jack => "jack",
        _ => "",
    };

    public static string Model(ElectricalModel model) => model switch
    {
        ElectricalModel.None => "sin modelo eléctrico (solo se dibuja)",
        ElectricalModel.Wire => "cable",
        ElectricalModel.Resistor => "resistencia",
        ElectricalModel.Capacitor => "condensador",
        ElectricalModel.Inductor => "bobina",
        ElectricalModel.Supply => "fuente",
        ElectricalModel.Diode => "diodo",
        ElectricalModel.Led => "LED",
        ElectricalModel.Bjt => "transistor bipolar",
        ElectricalModel.Mosfet => "MOSFET",
        ElectricalModel.Switch => "interruptor",
        ElectricalModel.Potentiometer => "potenciómetro",
        ElectricalModel.Relay => "relé",
        ElectricalModel.Motor => "motor",
        ElectricalModel.Fuse => "fusible",
        ElectricalModel.Microcontroller => "microcontrolador",
        _ => "módulo",
    };

    /// <summary>Límites de <see cref="ElectricalSpec"/> en una línea («máx. 20 mA · polarizado»), o vacío.</summary>
    public static string Limits(ElectricalSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        var parts = new List<string>();
        if (spec.MaxVoltage > 0) parts.Add($"máx. {Amount(spec.MaxVoltage, "V")}");
        if (spec.MaxCurrent > 0) parts.Add($"máx. {Amount(spec.MaxCurrent, "A")}");
        if (spec.Polarized) parts.Add("polarizado");
        return string.Join(" · ", parts);
    }

    /// <summary>«0.02 A» → «20 mA»; coma decimal sin depender de la cultura (la app corre con globalización invariante).</summary>
    public static string Amount(double value, string unit)
    {
        var (scale, prefix) = value >= 1 ? (1, "") : value >= 1e-3 ? (1e3, "m") : (1e6, "µ");
        return (value * scale).ToString("0.##", CultureInfo.InvariantCulture).Replace('.', ',') + " " + prefix + unit;
    }
}
