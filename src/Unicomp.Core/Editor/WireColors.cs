// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

namespace Unicomp.Core.Editor;

/// <summary>Paleta de cables (nombres en español; la App los traduce a su pincel con <c>ThemeResources.WireKey</c>).</summary>
public static class WireColors
{
    public static readonly IReadOnlyList<string> Names =
        ["rojo", "negro", "amarillo", "verde", "azul", "blanco", "naranja", "morado", "gris", "marrón", "rosa", "cian"];

    public static string Default => Names[0];
}
