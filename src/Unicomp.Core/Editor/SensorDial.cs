// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Catalog;

namespace Unicomp.Core.Editor;

/// <summary>
/// El mando de un estímulo (deslizador del inspector y rueda del 3D) en una escala de 0 a 1. La luz va en escala logarítmica
/// (de 0 a 100 klx no se podría elegir 10 lx con un deslizador lineal); lo demás, lineal.
/// </summary>
public static class SensorDial
{
    /// <summary>Lo que mueve cada muesca de la rueda: el 2 % del mando.</summary>
    public const double NotchStep = 0.02;

    /// <summary>Escala logarítmica cuando el rango abarca tres décadas o más desde cero o un valor positivo (la luz en lx).</summary>
    public static bool IsLogarithmic(SensorQuantity quantity)
    {
        ArgumentNullException.ThrowIfNull(quantity);
        return quantity.Min >= 0 && quantity.Max / Math.Max(quantity.Min, 1) >= 1000;
    }

    /// <summary>Posición del mando (0..1) de un valor; la logarítmica es log(1 + v) para que el cero quepa.</summary>
    public static double ToDial(SensorQuantity quantity, double value)
    {
        ArgumentNullException.ThrowIfNull(quantity);
        double v = Math.Clamp(value, quantity.Min, quantity.Max);
        if (quantity.Max <= quantity.Min) return 0;
        return IsLogarithmic(quantity)
            ? (Math.Log(1 + v) - Math.Log(1 + quantity.Min)) / (Math.Log(1 + quantity.Max) - Math.Log(1 + quantity.Min))
            : (v - quantity.Min) / (quantity.Max - quantity.Min);
    }

    /// <summary>Valor de una posición del mando, redondeado a lo que se lee: tres cifras en la logarítmica, una décima en la lineal.</summary>
    public static double FromDial(SensorQuantity quantity, double dial)
    {
        ArgumentNullException.ThrowIfNull(quantity);
        double t = Math.Clamp(dial, 0, 1);
        if (!IsLogarithmic(quantity)) return Math.Clamp(Math.Round(quantity.Min + t * (quantity.Max - quantity.Min), 1), quantity.Min, quantity.Max);
        double v = Math.Exp(Math.Log(1 + quantity.Min) + t * (Math.Log(1 + quantity.Max) - Math.Log(1 + quantity.Min))) - 1;
        if (v < 1) return Math.Round(v, 1);
        double digits = Math.Pow(10, Math.Floor(Math.Log10(v)) - 2);
        return Math.Clamp(Math.Round(v / digits) * digits, quantity.Min, quantity.Max);
    }

    /// <summary>El valor tras girar la rueda <paramref name="notches"/> muescas desde <paramref name="value"/>.</summary>
    public static double Turn(SensorQuantity quantity, double value, double notches) =>
        FromDial(quantity, ToDial(quantity, value) + notches * NotchStep);
}
