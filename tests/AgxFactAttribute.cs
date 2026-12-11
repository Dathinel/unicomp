// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Animation;
using Xunit;

namespace Unicomp.Tests;

public class AgxFactAttribute : FactAttribute
{
    public AgxFactAttribute()
    {
        if (!Agx.IsAvailable) Skip = @"Falta la LUT de AgX: corre build\obtener-agx.ps1";
    }
}

public sealed class AgxTheoryAttribute : TheoryAttribute
{
    public AgxTheoryAttribute()
    {
        if (!Agx.IsAvailable) Skip = @"Falta la LUT de AgX: corre build\obtener-agx.ps1";
    }
}
