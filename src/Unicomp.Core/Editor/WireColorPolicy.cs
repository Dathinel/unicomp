// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Catalog;

namespace Unicomp.Core.Editor;

/// <summary>Convención de colores de los cables: rojo para la alimentación, negro para la tierra.</summary>
public static class WireColorPolicy
{
    public const string Power = "rojo";
    public const string Ground = "negro";
    public const string Code = "COLOR_CABLE";

    /// <summary>Color que sugieren los papeles de los pines de la red: negro con tierra, rojo con una salida de alimentación; null si nada manda (o hay de los dos).</summary>
    public static string? Suggest(IEnumerable<PinRole> roles)
    {
        ArgumentNullException.ThrowIfNull(roles);
        var (ground, power) = Classify(roles);
        return ground == power ? null : ground ? Ground : Power;
    }

    /// <summary>Texto del aviso si un cable rojo acaba en una red de tierra; null si el color no contradice la red.</summary>
    public static string? Mismatch(string? color, IEnumerable<PinRole> roles)
    {
        ArgumentNullException.ThrowIfNull(roles);
        var (ground, power) = Classify(roles);
        return color == Power && ground && !power ? "Cable rojo en una red de tierra: el rojo se reserva para la alimentación." : null;
    }

    private static (bool Ground, bool Power) Classify(IEnumerable<PinRole> roles)
    {
        bool ground = false, power = false;
        foreach (var r in roles)
        {
            ground |= r == PinRole.Ground;
            power |= r == PinRole.PowerOut;
        }
        return (ground, power);
    }
}
