// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Code.MicroPython;
using Xunit.Abstractions;

namespace Unicomp.Core.Tests.Rp2040;

/// <summary>
/// El reinicio en blando con un main.py que no acaba (la plantilla que parpadea GP25): Ctrl+C lo para y vuelve el REPL, llegue
/// cuando llegue tras el Ctrl+D (la autoprueba de E1 vio el REPL callado tras cargar MicroPython).
/// </summary>
public sealed class Rp2040SoftResetTests(ITestOutputHelper output)
{
    private const ulong Ms = 1_000_000_000;

    [MicroPythonPicoFact]
    public void Ctrl_C_para_el_main_py_tras_el_reinicio_en_blando()
    {
        var (chip, host) = Rp2040MicroPythonTests.Boot(output);
        Rp2040MicroPythonTests.Send(chip, host, "\r\n", ">>> ");
        string code = MicroPythonProject.TemplateFor(25).Replace("\n", "\\n", StringComparison.Ordinal);
        string wrote = Rp2040MicroPythonTests.Send(chip, host, $"f=open('main.py','w'); f.write(\"{code}\"); f.close()\r", ">>> ");
        Assert.DoesNotContain("Error", wrote, StringComparison.Ordinal);
        foreach (int delayMs in new[] { 0, 5, 50, 400, 1500 })
        {
            // Ctrl+D: reinicio en blando, corre main.py (imprime su saludo y parpadea para siempre).
            Rp2040MicroPythonTests.Send(chip, host, "\x04", "Hola desde MicroPython", 5);
            chip.RunUntil(chip.NowPs + (ulong)delayMs * Ms / 1000);
            string got = "";
            // Como mpremote: Ctrl+C hasta que vuelva el prompt (uno puede llegar antes de que main.py empiece).
            for (int i = 0; i < 3 && !got.Contains(">>> ", StringComparison.Ordinal); i++)
                got += Rp2040MicroPythonTests.Send(chip, host, "\x03", ">>> ", 1);
            output.WriteLine($"{delayMs} ms: {got.Replace("\r\n", " | ", StringComparison.Ordinal)}");
            Assert.Contains(">>> ", got, StringComparison.Ordinal);
            Assert.Contains("42", Rp2040MicroPythonTests.Send(chip, host, "print(6*7)\r", "42\r\n>>> "), StringComparison.Ordinal);
        }

        // Un Ctrl+C pegado al Ctrl+D llega antes de que main.py empiece y se pierde (como en la placa): hace falta repetirlo.
        string lost = Rp2040MicroPythonTests.Send(chip, host, "\x04\x03", "\r\n>>> ", 3);
        output.WriteLine($"pegado: {lost.Replace("\r\n", " | ", StringComparison.Ordinal)}");
        string again = Rp2040MicroPythonTests.Send(chip, host, "\x03", ">>> ", 2);
        Assert.Contains(">>> ", lost + again, StringComparison.Ordinal);
    }
}
