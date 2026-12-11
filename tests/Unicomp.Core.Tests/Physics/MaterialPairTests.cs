// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text.Json;
using Unicomp.Core.Mechanics;

namespace Unicomp.Core.Tests.Physics;

/// <summary>La tabla de pares de materiales de build\materiales.json (diseno-micros-fisica.md §5.2, ronda F5).</summary>
public sealed class MaterialPairTests
{
    private static readonly MaterialLibrary Library = MechanicsLibraryTests.Materials();

    [Theory]
    [InlineData("pla-fdm", "pla-fdm")]
    [InlineData("pla-fdm", "acero-1020-hr")]
    [InlineData("acero-1020-hr", "pla-fdm")]
    [InlineData("goma-nbr", "pla-fdm")]
    [InlineData("mdf", "mdf")]
    [InlineData("laton-cuzn37", "pla-fdm")]
    [InlineData("acero-dc01", "mdf")]
    public void The_pairs_physics_needs_are_there_in_any_order(string a, string b)
    {
        var p = Library.Pair(a, b);
        Assert.NotNull(p);
        Assert.InRange(p.Friction, 0.05, 1.5);
        Assert.True(p.StaticFriction >= p.Friction);
        Assert.InRange(p.Restitution, 0, 1);
        Assert.False(string.IsNullOrWhiteSpace(p.Source));
    }

    [Fact]
    public void Every_pair_names_known_materials_once()
    {
        var ids = Library.Materials.Select(m => m.Id).ToHashSet(StringComparer.Ordinal);
        Assert.All(Library.Pairs, p => Assert.True(ids.Contains(p.A) && ids.Contains(p.B), $"{p.A}–{p.B}"));
        Assert.Equal(Library.Pairs.Count, Library.Pairs.Select(p => string.CompareOrdinal(p.A, p.B) < 0 ? (p.A, p.B) : (p.B, p.A)).Distinct().Count());
    }

    [Fact]
    public void A_bad_pair_is_rejected_when_reading()
    {
        const string json = """{"version":1,"materials":[],"pairs":[{"a":"x","b":"y","friction":-1,"staticFriction":0,"restitution":0}]}""";
        Assert.Throws<JsonException>(() => MechanicsLibraryJson.ReadMaterials(json));
        Assert.Empty(MechanicsLibraryJson.ReadMaterials("""{"version":1,"materials":[]}""").Pairs);
    }
}
