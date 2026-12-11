// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Geometry;

namespace Unicomp.Core.Catalog;

/// <summary>Posición en metros, y arriba; medidas de la abertura y de la clavija en mm.</summary>
public sealed record ComponentPort(string Name, string Kind, string Shape, double W, double H, double R,
    Vector3 Position, Vector3 Direction, IReadOnlyList<double>? PlugClearance = null, bool Inferred = false);

public sealed record MountingHole(string Name, double D, Vector3 Position, Vector3 Direction, double PadD, bool Inferred = false);

public sealed record ComponentKeepout(string Name, string Kind, Aabb Box, string? Note = null, bool Inferred = false);
