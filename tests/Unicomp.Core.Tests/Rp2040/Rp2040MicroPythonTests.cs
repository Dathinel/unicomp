// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text;
using Unicomp.Core.Rp2040;
using Xunit.Abstractions;

namespace Unicomp.Core.Tests.Rp2040;

/// <summary>
/// MicroPython 1.29 para la Pico (el UF2 oficial) en el RP2040 propio: arranca por el boot2 de la flash, enumera su USB CDC con el
/// anfitrión del chip y da su REPL. El oráculo es lo que la hoja y el REPL dicen que tiene que salir.
/// </summary>
public sealed class Rp2040MicroPythonTests(ITestOutputHelper output)
{
    private const ulong Ms = 1_000_000_000;

    internal static (Rp2040Chip Chip, RpTraceHost Host) Boot(ITestOutputHelper? output = null)
    {
        var host = new RpTraceHost();
        var chip = host.Chip(File.ReadAllBytes(Rp2040Bench.MicroPython!));
        var ring = new string[64];
        long n = 0;
        if (Environment.GetEnvironmentVariable("UNICOMP_RP2040_TRAZA") == "1")
            chip.Core0.Tracer = (c, pc, op) => ring[n++ % ring.Length] = $"{pc:X8} {op:X4} r0={c[0]:X8} r1={c[1]:X8} r2={c[2]:X8} r3={c[3]:X8} sp={c[13]:X8} lr={c[14]:X8}";
        for (int i = 0; i < 300 && !chip.Usb.CdcOpen; i++) chip.RunUntil(chip.NowPs + 10 * Ms);
        output?.WriteLine($"USB: {chip.Usb.HostLog}; {chip.Instructions / 1e6:0.0} M instrucciones en {chip.NowPs / 1e12:0.000} s; avisos: {string.Join(" | ", host.Notices)}");
        if (!chip.Usb.CdcOpen)
            output?.WriteLine(string.Join(Environment.NewLine, Enumerable.Range(0, ring.Length).Select(i => ring[(n + i) % ring.Length]).Where(x => x is not null)));
        if (!chip.Usb.CdcOpen)
            output?.WriteLine($"PC0 0x{chip.Core0.Pc:X8} bloqueado={chip.Core0.Locked} ({chip.Core0.FaultReason}) dormido={chip.Core0.Sleeping}; fallos: {string.Join(" | ", chip.Core0.FaultLog)}");
        return (chip, host);
    }

    internal static string Send(Rp2040Chip chip, RpTraceHost host, string text, string until, double seconds = 3)
    {
        int start = host.Uart.Count(u => u.Uart == 0);
        chip.Usb.Send(Encoding.UTF8.GetBytes(text));
        for (int i = 0; i < seconds * 100; i++)
        {
            chip.RunUntil(chip.NowPs + 10 * Ms);
            string got = Encoding.UTF8.GetString([.. host.Uart.Where(u => u.Uart == 0).Skip(start).Select(u => u.Value)]);
            if (got.Contains(until, StringComparison.Ordinal)) return got;
        }
        return Encoding.UTF8.GetString([.. host.Uart.Where(u => u.Uart == 0).Skip(start).Select(u => u.Value)]);
    }

    [MicroPythonPicoFact]
    public void MicroPython_da_su_REPL_por_el_USB_y_print_1_mas_1_da_2()
    {
        var (chip, host) = Boot(output);
        Assert.True(chip.Usb.CdcOpen, $"el USB no llegó a abrir el CDC: {chip.Usb.HostLog}; PC 0x{chip.Core0.Pc:X8} {chip.Core0.FaultReason}");
        string banner = Send(chip, host, "\r\n", ">>> ");
        output.WriteLine(banner);
        Assert.Contains(">>> ", banner);
        string reply = Send(chip, host, "print(1+1)\r\n", "\r\n>>> ");
        output.WriteLine(reply);
        Assert.Contains("print(1+1)\r\n2\r\n>>> ", reply);
    }
}
