// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Cad;

namespace Unicomp.Core.Tests;

public class FaceColorMapTests
{
    [Theory]
    [InlineData(new int[] { }, "")]
    [InlineData(new[] { -1, -1 }, "")]
    [InlineData(new[] { 0x202020, -1, 0x202020 }, "#202020:1,3")]
    [InlineData(new[] { 0x202020, 0x202020, 0x202020, -1, 0x202020 }, "#202020:1-3,5")]
    [InlineData(new[] { 0xFFFFFF, 0x202020, 0x000000, 0xFFFFFF }, "#000000:3;#202020:2;#FFFFFF:1,4")]
    public void Colores_CodificaRangosYRecuperaLista(int[] colors, string expected)
    {
        string text = FaceColorMap.Encode(colors);
        Assert.Equal(expected, text);
        var decoded = FaceColorMap.Decode(text);
        Assert.Equal(colors.Count(c => c >= 0), decoded.Count);
        Assert.Equal(colors, Enumerable.Range(1, colors.Length).Select(i => decoded.GetValueOrDefault(i, -1)));
    }

    [Theory]
    [InlineData("#202020:1-3,5", new[] { 1, 2, 3, 5 })]
    [InlineData("basura;#ZZZZZZ:7;#202020:1,ruido,3;sincolor:9", new[] { 1, 3 })]
    [InlineData("; #202020:2-4 ; texto ; #ABC:7", new[] { 2, 3, 4 })]
    [InlineData("basura", new int[] { })]
    public void Decode_LeeCarasEIgnoraBasura(string text, int[] faces)
    {
        var map = FaceColorMap.Decode(text);
        Assert.Equal(faces, map.Keys.Order());
        Assert.All(map.Values, color => Assert.Equal(0x202020, color));
    }

    [Theory]
    [InlineData(0x000000, "#000000")]
    [InlineData(0x202020, "#202020")]
    [InlineData(0xABCDEF, "#ABCDEF")]
    [InlineData(0xFFFFFF, "#FFFFFF")]
    public void Hex_FormateaSeisDigitos(int color, string expected)
    {
        Assert.Equal(expected, FaceColorMap.Hex(color));
        Assert.Equal(color, FaceColorMap.ParseHex(expected));
    }

    [Theory]
    [InlineData("#ABCDEF", 0xABCDEF)]
    [InlineData("ABCDEF", 0xABCDEF)]
    [InlineData("#abcdef", 0xABCDEF)]
    [InlineData("abcdef", 0xABCDEF)]
    [InlineData("#000000", 0)]
    [InlineData("#12345", null)]
    [InlineData("1234567", null)]
    [InlineData("#GGGGGG", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void ParseHex_ValidaFormato(string? text, int? expected) =>
        Assert.Equal(expected, FaceColorMap.ParseHex(text));
}
