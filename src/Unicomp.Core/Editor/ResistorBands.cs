// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

namespace Unicomp.Core.Editor;

/// <summary>Colores del código de resistencias; el valor numérico de los diez primeros es su cifra.</summary>
public enum BandColor { Black, Brown, Red, Orange, Yellow, Green, Blue, Violet, Gray, White, Gold, Silver }

/// <summary>Valor en ohmios → cuatro bandas (dos cifras, multiplicador y tolerancia dorada del 5 %) o cinco (película metálica al 1 %: tres cifras, multiplicador y tolerancia marrón).</summary>
public static class ResistorBands
{
    private static readonly string[] Spanish = ["negro", "marrón", "rojo", "naranja", "amarillo", "verde", "azul", "violeta", "gris", "blanco", "dorado", "plateado"];

    /// <summary>null si el valor no es positivo o no cabe en el código (de 0,1 Ω a 99 GΩ); se redondea a dos cifras significativas, o tres con <paramref name="fiveBand"/>.</summary>
    public static IReadOnlyList<BandColor>? FromValue(double ohms, bool fiveBand = false)
    {
        if (!(ohms > 0)) return null;
        var figures = fiveBand ? 3 : 2;
        var exponent = (int)Math.Floor(Math.Log10(ohms)) - figures + 1;
        var digits = (int)Math.Round(ohms / Math.Pow(10, exponent), MidpointRounding.AwayFromZero);
        if (digits == (int)Math.Pow(10, figures)) { digits /= 10; exponent++; }
        if (exponent is < -2 or > 9) return null;
        var multiplier = exponent switch { -2 => BandColor.Silver, -1 => BandColor.Gold, _ => (BandColor)exponent };
        return fiveBand
            ? [(BandColor)(digits / 100), (BandColor)(digits / 10 % 10), (BandColor)(digits % 10), multiplier, BandColor.Brown]
            : [(BandColor)(digits / 10), (BandColor)(digits % 10), multiplier, BandColor.Gold];
    }

    public static string Name(BandColor color) => Spanish[(int)color];

    /// <summary>Las bandas de una pieza: solo si es una resistencia, con su valor propio o, sin él, el del catálogo.</summary>
    public static IReadOnlyList<BandColor>? Of(Catalog.ComponentDefinition definition, double? value, bool fiveBand = false)
    {
        ArgumentNullException.ThrowIfNull(definition);
        return definition.IsFixedResistor ? FromValue(value ?? definition.Electrical.Value, fiveBand) : null;
    }

    /// <summary>Nombre del nodo del GLB que lleva la banda <paramref name="index"/> (la biblioteca exporta <c>&lt;id&gt;_Banda0..3</c>, y <c>_Banda4</c> en las de película metálica).</summary>
    public static bool IsBandNode(string nodeName, int index) => nodeName.EndsWith("_Banda" + index, StringComparison.Ordinal);

    public static bool IsBandNode(string nodeName) => nodeName.Contains("_Banda", StringComparison.Ordinal);
}
