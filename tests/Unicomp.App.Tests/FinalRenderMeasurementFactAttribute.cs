// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

namespace Unicomp.App.Tests;

public sealed class FinalRenderMeasurementFactAttribute : AgxFactAttribute
{
    public FinalRenderMeasurementFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("UNICOMP_MEDIR") != "1") Skip = "Medición 4K: requiere UNICOMP_MEDIR=1.";
    }
}
