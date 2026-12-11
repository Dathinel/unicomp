// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Code;

namespace Unicomp.Core.Tests.Code;

/// <summary>El protobuf mínimo del cliente de arduino-cli daemon y el informe de compilación que sale de su BuilderResult.</summary>
public class ProtobufTests
{
    [Fact]
    public void Lo_escrito_se_lee_campo_a_campo()
    {
        var w = new ProtoWriter().Message(1, new ProtoWriter().Number(1, 7)).Text(2, "esp32:esp32:nodemcu-32s").Flag(16, true).Number(4, 300).Text(9, "");
        var fields = ProtoReader.Fields(w.ToArray()).ToList();
        Assert.Equal([1, 2, 16, 4], fields.Select(f => f.Number));
        Assert.Equal(7ul, ProtoReader.Fields(fields[0].Data).Single().Value);
        Assert.Equal("esp32:esp32:nodemcu-32s", fields[1].Text);
        Assert.Equal(1ul, fields[2].Value);
        Assert.Equal(300ul, fields[3].Value);
    }

    [Fact]
    public void Un_mensaje_cortado_lanza()
    {
        byte[] bad = [0x12, 0x10, 0x41];
        Assert.Throws<FormatException>(() => ProtoReader.Fields(bad).ToList());
    }

    [Fact]
    public void El_BuilderResult_da_el_mismo_informe_que_el_JSON()
    {
        var result = new ProtoWriter()
            .Text(1, @"C:\build\abc")
            .Message(2, new ProtoWriter().Text(1, "Wire").Text(21, "3.3.12").Number(24, 2))
            .Message(3, new ProtoWriter().Text(1, "text").Number(2, 962356).Number(3, 1310720))
            .Message(3, new ProtoWriter().Text(1, "data").Number(2, 49888).Number(3, 327680))
            .Message(5, new ProtoWriter().Text(1, "esp32:esp32").Text(2, "3.3.12"))
            .Message(8, new ProtoWriter().Text(1, "ERROR").Text(2, "'x' was not declared in this scope\n  x = 1;").Text(3, @"C:\s\s.ino").Number(4, 481).Number(5, 3));
        var ok = CompileReport.FromDaemon(result.ToArray(), "salida", "", null);
        Assert.True(ok.Success);
        Assert.Equal(@"C:\build\abc", ok.BuildPath);
        Assert.Equal(new SketchSize(962356, 1310720, 49888, 327680), ok.Size);
        Assert.Equal(("Wire", "3.3.12", "platform"), (ok.Libraries[0].Name, ok.Libraries[0].Version, ok.Libraries[0].Location));
        Assert.Equal("esp32:esp32", ok.Platform!.Name);
        var d = Assert.Single(ok.Diagnostics);
        Assert.Equal((480, 2, DiagnosticSeverity.Error, "'x' was not declared in this scope"), (d.Start.Line, d.Start.Column, d.Severity, d.Message));

        var failed = CompileReport.FromDaemon(result.ToArray(), "", "error: algo\n", "Error during build: exit status 1");
        Assert.False(failed.Success);
        Assert.Equal("Error during build: exit status 1", failed.Error);
    }
}
