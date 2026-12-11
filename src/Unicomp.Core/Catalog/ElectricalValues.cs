// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

namespace Unicomp.Core.Catalog;

public static class ElectricalValues
{
    /// <summary>Tensión de una salida: en una fuente manda el valor de la instancia, luego el nominal del pin y por último el del modelo. Si la fuente lleva señal, su primera salida (la que la señal gobierna) vale el nivel más alto de la señal.</summary>
    public static double? OutputVolts(ComponentDefinition definition, PinDefinition output, double? instanceValue = null, Circuit.SignalSpec? signal = null) =>
        output.Role != PinRole.PowerOut ? null
        : definition.Electrical.Model != ElectricalModel.Supply ? output.NominalVoltage
        : signal is not null && output == definition.Pins.First(p => p.Role == PinRole.PowerOut) ? signal.PeakVolts()
        : instanceValue ?? output.NominalVoltage ?? definition.Electrical.Value;
}
