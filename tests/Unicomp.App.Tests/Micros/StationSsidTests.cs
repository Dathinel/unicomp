// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Runtime.Versioning;
using Unicomp.App.Services.Micros;

namespace Unicomp.App.Tests.Micros;

/// <summary>La red Wi-Fi del montaje sale del programa del micro: lo que pasa a <c>WiFi.begin</c>, como literal, constante o <c>#define</c>.</summary>
[SupportedOSPlatform("windows")]
public sealed class StationSsidTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "unicomp-ssid-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_folder, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private string? Ssid(string sketch)
    {
        Directory.CreateDirectory(_folder);
        File.WriteAllText(Path.Combine(_folder, "prueba.ino"), sketch);
        return ArduinoCli.StationSsid(_folder);
    }

    [Theory]
    [InlineData("void setup() { WiFi.begin(\"RedDelAula\", \"clave\"); }", "RedDelAula")]
    [InlineData("#define RED \"Laboratorio 3\"\nvoid setup() { WiFi.begin(RED, CLAVE); }", "Laboratorio 3")]
    [InlineData("const char* ssid = \"mi_red\";\nvoid setup() { WiFi . begin ( ssid , pass ); }", "mi_red")]
    [InlineData("/* WiFi.begin(\"RedVieja\"); */ void setup() { WiFi.begin(\"RedNueva\"); }", "RedNueva")]
    [InlineData("/* antes:\n   WiFi.begin(\"RedVieja\", \"x\");\n*/\nvoid setup() { WiFi.begin(\"RedNueva\"); }", "RedNueva")]
    [InlineData("// WiFi.begin(\"comentada\", \"x\");\nvoid setup() { WiFi.begin(\"real\"); }", "real")]
    public void Se_lee_la_red_que_pide_el_programa(string sketch, string expected) => Assert.Equal(expected, Ssid(sketch));

    [Theory]
    [InlineData("void setup() { WiFi.softAP(\"mi_ap\", \"clave123\"); }")]
    [InlineData("void setup() { WiFi.begin(leerRed(), \"x\"); }")]
    [InlineData("void setup() { WiFi.begin(\"una red con un nombre demasiado largo para el 802.11\"); }")]
    [InlineData("void setup() { }")]
    public void Sin_una_red_que_se_pueda_saber_no_hay_red_del_montaje(string sketch) => Assert.Null(Ssid(sketch));
}
