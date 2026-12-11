// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Serialization;

namespace Unicomp.Core.Tests;

public class SkeletonTests
{
    [Fact]
    public void Format_version_is_five_since_uid_and_animation()
    {
        Assert.Equal(6, FormatVersion.Current);
    }
}
