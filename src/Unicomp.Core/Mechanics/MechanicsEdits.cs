// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

namespace Unicomp.Core.Mechanics;

/// <summary>Cambios en cadena (diseno-mecanica.md §8): lo demás (ranuras en T, encajes, esfuerzos, masas y lista) se recalcula solo porque se deriva del modelo.</summary>
public static class MechanicsEdits
{
    /// <summary>
    /// Pasa a <paramref name="materialId"/> de <paramref name="thickness"/> mm todas las láminas de <paramref name="fromMaterial"/>
    /// (y del espesor <paramref name="fromThickness"/>, si se da). Devuelve cuántas cambió.
    /// </summary>
    public static int ReplaceSheetMaterial(MechanicsModel model, string fromMaterial, double? fromThickness, string materialId, double thickness)
    {
        ArgumentNullException.ThrowIfNull(model);
        int n = 0;
        for (int i = 0; i < model.Parts.Count; i++)
        {
            var p = model.Parts[i];
            // Las piezas modeladas de lámina también: su T es el espesor nominal y regeneran en cadena (diseno-cad.md C2.7).
            if (p.Kind is not (PartKind.Sheet or PartKind.Modeled) || p.MaterialId != fromMaterial || (fromThickness is { } t && Math.Abs(p.NominalThickness - t) > 1e-9)) continue;
            model.Parts[i] = p with { MaterialId = materialId, NominalThickness = thickness };
            n++;
        }

        return n;
    }

    /// <summary>Lo mismo para una sola pieza.</summary>
    public static bool ReplacePartMaterial(MechanicsModel model, string partId, string materialId, double thickness)
    {
        ArgumentNullException.ThrowIfNull(model);
        int i = model.Parts.FindIndex(p => p.Id == partId);
        if (i < 0) return false;
        model.Parts[i] = model.Parts[i] with { MaterialId = materialId, NominalThickness = thickness };
        return true;
    }
}
