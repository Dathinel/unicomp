// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Circuit;

namespace Unicomp.Core.Nets;

/// <summary>Red eléctrica: conjunto de pines al mismo potencial.</summary>
public sealed record Net(int Id, IReadOnlyList<PinRef> Pins);
