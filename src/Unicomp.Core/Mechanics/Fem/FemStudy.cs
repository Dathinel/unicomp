// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Geometry;

namespace Unicomp.Core.Mechanics;

/// <summary>
/// Condiciones de borde del nivel 2 (diseno-mecanica.md §5.2): empotrado (la cara no se mueve), apoyo deslizante (no se mueve en su
/// normal), fuerza (N, total), presión (MPa, hacia dentro de la pieza) y perno en agujero (N, en coseno sobre la mitad cargada).
/// </summary>
public enum FemConditionKind { Fixed, Slider, Force, Pressure, Bearing }

/// <summary>
/// Una condición sobre una cara elegida en el 3D. Face es la misma referencia que las relaciones (D-001: la cara por su consulta
/// topológica o su número en la malla, con una copia de su plano o eje). Value va en N (fuerza, perno) o MPa (presión); Direction, en el
/// marco del ensamble (y arriba).
/// </summary>
public sealed record FemCondition(string Id, FemConditionKind Kind, MateRef Face)
{
    public double Value { get; init; }
    public Vector3 Direction { get; init; }
}

/// <summary>Estudio de elementos finitos de una pieza: sus condiciones, el peso propio, si la carga es corta o sostenida y el tope de nodos.</summary>
public sealed record FemStudy(string Id, string Name, string PartId)
{
    public IReadOnlyList<FemCondition> Conditions { get; init; } = [];
    public bool SelfWeight { get; init; } = true;
    public LoadDuration Duration { get; init; } = LoadDuration.Sustained;
    public int MaxNodes { get; init; } = Fem.Voxelizer.DefaultMaxNodes;
}
