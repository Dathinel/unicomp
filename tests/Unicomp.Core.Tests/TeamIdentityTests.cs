// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Collab;

namespace Unicomp.Core.Tests;

/// <summary>Ronda E0: la identidad local del equipo (alias, color e iniciales), sin correo.</summary>
public class TeamIdentityTests
{
    [Theory]
    [InlineData("Ana", "AN")]
    [InlineData("  ana   maría  ", "AM")]
    [InlineData("Grupo 3 - Luis", "G3")]
    [InlineData("Ñoño", "ÑO")]
    public void Initials_come_from_the_alias(string alias, string initials)
    {
        var team = TeamIdentity.From(alias, null, null)!;
        Assert.Equal(initials, team.Initials);
        Assert.DoesNotContain("  ", team.Alias, StringComparison.Ordinal);
    }

    [Fact]
    public void No_alias_no_identity_and_an_email_is_not_an_alias()
    {
        Assert.Null(TeamIdentity.From("   ", "#2F6FDE", "AB"));
        Assert.Null(TeamIdentity.From(null, null, null));
        var (alias, problem) = TeamIdentity.CleanAlias("ana@uni.edu.co");
        Assert.Null(alias);
        Assert.Contains("correo", problem, StringComparison.Ordinal);
        Assert.Null(TeamIdentity.From("ana@uni.edu.co", null, null));
        Assert.NotNull(TeamIdentity.CleanAlias("a\u0007b").Problem);
    }

    [Fact]
    public void Colour_is_from_the_palette_and_stable_for_an_alias()
    {
        Assert.Equal(TeamIdentity.ColorFor("Ana"), TeamIdentity.From("Ana", null, null)!.Color);
        Assert.Equal(TeamIdentity.ColorFor("Ana"), TeamIdentity.From("ana", "#123456", null)!.Color);
        Assert.Equal("#8A4FD1", TeamIdentity.From("Ana", "#8a4fd1", null)!.Color);
        Assert.Contains(TeamIdentity.Palette, p => p.Hex == TeamIdentity.ColorFor("Cualquiera"));
    }

    [Fact]
    public void Own_initials_up_to_three_letters_and_alias_up_to_forty()
    {
        Assert.Equal("ABC", TeamIdentity.From("Ana", null, "a.b-c")!.Initials);
        Assert.Equal("AN", TeamIdentity.From("Ana", null, "ABCD")!.Initials);
        Assert.Equal(TeamIdentity.MaxAlias, TeamIdentity.From(new string('x', 60), null, null)!.Alias.Length);
        // Un emoji en el carácter 40 no se parte por la mitad.
        Assert.Equal(new string('x', 39), TeamIdentity.From(new string('x', 39) + "😀yy", null, null)!.Alias);
    }
}
