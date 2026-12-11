// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Runtime.Versioning;
using System.Text;
using Unicomp.App.Services.Micros;
using Unicomp.Core.Code.MicroPython;
using Xunit.Abstractions;

namespace Unicomp.App.Tests.Micros;

/// <summary>
/// La placa real de Daniel por USB (solo a veces): se omite sin puerto COM, y también si el que hay no contesta como MicroPython
/// (un Arduino con su sketch). Nunca graba nada: solo habla por el REPL en crudo y deja la flash como estaba.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class RealBoard
{
    private static readonly Lazy<(string? Port, string Why)> s_probe = new(Probe);

    public static string? Port => s_probe.Value.Port;

    public static string? Missing => s_probe.Value.Port is null ? s_probe.Value.Why : null;

    private static (string?, string) Probe()
    {
        string? wanted = Environment.GetEnvironmentVariable("UNICOMP_PLACA_COM");
        var ports = wanted is { Length: > 0 } ? [wanted] : SerialPortLink.Ports();
        if (ports.Count == 0) return (null, "no hay placa por USB (ningún puerto COM; UNICOMP_PLACA_COM=COMn fuerza uno)");
        var why = new StringBuilder();
        foreach (string port in ports)
        {
            try
            {
                using var link = new SerialPortLink(port);
                var repl = new RawRepl(link) { Timeout = 6 };
                repl.Enter();
                if (repl.Execute("print(1 + 1)").Output.Trim() == "2")
                {
                    repl.Leave();
                    return (port, "");
                }
            }
            catch (Exception e) when (e is ReplException or IOException)
            {
                why.Append(port).Append(": ").Append(e.Message).Append(' ');
            }
        }

        return (null, "ningún puerto contesta como MicroPython (" + why.ToString().Trim() + ")");
    }
}

[SupportedOSPlatform("windows")]
public sealed class RealBoardFactAttribute : FactAttribute
{
    public RealBoardFactAttribute() => Skip = RealBoard.Missing;
}

[SupportedOSPlatform("windows")]
public sealed class MicroPythonPlacaRealTests(ITestOutputHelper output)
{
    [RealBoardFact]
    public void El_mismo_main_py_del_canal_de_temperatura_sube_a_la_placa_real_por_el_REPL_en_crudo()
    {
        using var link = new SerialPortLink(RealBoard.Port!);
        var repl = new RawRepl(link) { Timeout = 20 };
        repl.Enter();
        var files = new ReplFiles(repl);
        string program = File.ReadAllText(MicroPythonBench.Program("f7_ds18x20"));
        // Con otro nombre que main.py: la prueba no pisa el programa que tenga la placa.
        const string path = "/f7_ds18x20_prueba.py";
        try
        {
            files.Put(path, program);
            Assert.Equal(program, files.GetText(path));
            Assert.Contains(files.List("/"), f => f.Name == "f7_ds18x20_prueba.py" && f.Size == Encoding.UTF8.GetByteCount(program));

            // Lo corre sin guardarlo (F5) unos segundos: sale su primera línea, haya o no un DS18B20 conectado.
            var seen = new StringBuilder();
            repl.StartRun(program);
            var buffer = new byte[256];
            double until = link.Now + 4;
            while (link.Now < until)
            {
                int n = link.Read(buffer);
                if (n > 0) seen.Append(Encoding.UTF8.GetString(buffer, 0, n));
                else link.Idle();
            }

            output.WriteLine(seen.ToString());
            Assert.Contains("# con MicroPython: onewire + ds18x20", seen.ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain("Traceback", seen.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            repl.Enter();
            try { new ReplFiles(repl).Delete(path); } catch (ReplException) { }
            repl.Leave();
        }
    }
}
