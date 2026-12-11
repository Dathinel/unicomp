// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using Unicomp.Core.Animation;

namespace Unicomp.Core.Tests.Animation;

public class AgxCubeTests(Xunit.Abstractions.ITestOutputHelper output)
{
    [AgxTheory]
    [InlineData(false, "e707a36f3e90ee79bc342332febf91334c02ce3974cac700ece00ca9d4507491")]
    [InlineData(true, "02f4d185608daa67fda01a1a48529bbc1533c8afdc826cde5c78f2eb5bb1b839")]
    public void Original_cube_accepts_both_line_endings(bool crlf, string expectedHash)
    {
        string text = File.ReadAllText(Agx.LutPath).ReplaceLineEndings(crlf ? "\r\n" : "\n");
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        Assert.Equal(expectedHash, Convert.ToHexStringLower(SHA256.HashData(bytes)));
        var previousCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("es-CO");
            var clock = Stopwatch.StartNew();
            var values = Agx.LoadCube(bytes);
            output.WriteLine($"Carga verificada ({(crlf ? "CRLF" : "LF")}): {clock.Elapsed.TotalMilliseconds:F3} ms");
            Assert.Equal(57 * 57 * 57, values.Length);
            Assert.Equal(Agx.Lut.ToArray(), values);
            Assert.Equal(new Vector3(.0000002f, 0, .0000018f), values[0]);
            Assert.Equal(new Vector3(.0051861f, 0, .0010161f), values[1]);
            clock.Restart();
            var parsed = Agx.ParseCube(text);
            output.WriteLine($"Parseo ({(crlf ? "CRLF" : "LF")}): {clock.Elapsed.TotalMilliseconds:F3} ms; {parsed.Length} filas");
            Assert.Equal(values, parsed);
        }
        finally { CultureInfo.CurrentCulture = previousCulture; }
    }

    [AgxFact]
    public void Changed_byte_is_rejected_before_parsing()
    {
        byte[] bytes = File.ReadAllBytes(Agx.LutPath);
        bytes[^3] ^= 1;
        var error = Assert.Throws<InvalidDataException>(() => Agx.LoadCube(bytes));
        Assert.Contains("SHA-256", error.Message, StringComparison.Ordinal);
        Assert.Contains(@"build\obtener-agx.ps1", error.Message, StringComparison.Ordinal);
    }

    [AgxFact]
    public void Parser_preserves_values_with_comments_whitespace_and_optional_headers()
    {
        string text = File.ReadAllText(Agx.LutPath);
        text = text[(text.IndexOf("LUT_3D_SIZE", StringComparison.Ordinal))..];
        text = text.Replace(" ", "\t", StringComparison.Ordinal).ReplaceLineEndings(" # comentario\n");
        Assert.Equal(Agx.Lut.ToArray(), Agx.ParseCube(text));
    }

    [Theory]
    [InlineData("LUT_3D_SIZE 56\n")]
    [InlineData("LUT_3D_SIZE 57\n0 0 0\n")]
    [InlineData("LUT_3D_SIZE 57\n0 NaN 0\n")]
    [InlineData("LUT_3D_SIZE 57\n0 0\n")]
    [InlineData("LUT_3D_SIZE 57\n0 0 0 0\n")]
    [InlineData("LUT_3D_SIZE 57\n0,1 0 0\n")]
    [InlineData("DOMAIN_MIN -1 0 0\n")]
    [InlineData("DOMAIN_MAX 2 1 1\n")]
    [InlineData("TITLE unquoted\n")]
    [InlineData("0 0 0\n")]
    public void Parser_rejects_invalid_headers_rows_and_numbers(string text)
    {
        Assert.Throws<InvalidDataException>(() => Agx.ParseCube(text));
    }
}
