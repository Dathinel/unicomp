// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using Unicomp.Core.Catalog;

namespace Unicomp.Core.Cosim;

/// <summary>De los pines de la placa (G27, TX, CLK…) a los GPIO del ESP32 (§2.4: los números de pin son GPIO, no patas).</summary>
public static class Esp32Pins
{
    /// <summary>El GPIO de un pin de la placa, o null si no es uno (3V3, GND, EN…).</summary>
    public static int? Gpio(string pin)
    {
        ArgumentNullException.ThrowIfNull(pin);
        switch (pin)
        {
            case "TX": return 1;
            case "RX": return 3;
            case "CLK": return 6;
            case "SD0": return 7;
            case "SD1": return 8;
            case "SD2": return 9;
            case "SD3": return 10;
            case "CMD": return 11;
        }
        if (pin.Length >= 2 && pin[0] == 'G' && int.TryParse(pin.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out int g) && CosimLayout.Exists(g)) return g;
        return null;
    }

    /// <summary>Los pines de la placa que cruzan la frontera (GPIO del montaje, sin los de la flash), con su GPIO.</summary>
    public static IReadOnlyList<(PinDefinition Pin, int Gpio)> Boundary(ComponentDefinition board)
    {
        ArgumentNullException.ThrowIfNull(board);
        var list = new List<(PinDefinition, int)>();
        foreach (var p in board.Pins)
            if (Gpio(p.Name) is int g && CosimLayout.IsBoundary(g) && list.TrueForAll(x => x.Item2 != g)) list.Add((p, g));
        return list;
    }

    /// <summary>La placa se emula con QEMU-ESP32 (las de la familia ESP32 del catálogo).</summary>
    public static bool IsEsp32(ComponentDefinition board)
    {
        ArgumentNullException.ThrowIfNull(board);
        string id = board.Source?.Component ?? board.Id;
        return board.Electrical.Model == ElectricalModel.Microcontroller && (id.StartsWith("ESP32_DevKit_", StringComparison.Ordinal) || id == "NodeMCU_32S");
    }
}
