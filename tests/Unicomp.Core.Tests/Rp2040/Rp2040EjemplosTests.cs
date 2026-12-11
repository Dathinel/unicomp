// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text;
using Unicomp.Core.Code.MicroPython;
using Unicomp.Core.Cosim;
using Unicomp.Core.Rp2040;
using Xunit.Abstractions;

namespace Unicomp.Core.Tests.Rp2040;

/// <summary>
/// Los ejemplos de la Pico de <c>guias\firmware\f10_*</c> tal como están en el repositorio: los de Arduino-Pico compilan y hacen lo que
/// dicen, y los de MicroPython corren en el UF2 oficial (el LED de GP25, el ADC, el I²C con un AHT20 de las llamadas, el PIO).
/// </summary>
public sealed class Rp2040EjemplosTests(ITestOutputHelper output)
{
    private const ulong Ms = 1_000_000_000;

    private static string Example(string folder, string file) => Path.Combine(Camera.PythonBench.RepositoryRoot(), "guias", "firmware", folder, file);

    private static (Rp2040Chip Chip, RpTraceHost Host) Sketch(string name, RpTraceHost? host = null)
    {
        host ??= new RpTraceHost();
        var chip = host.Chip(File.ReadAllBytes(Rp2040Bench.Uf2(name, File.ReadAllText(Example(name, name + ".ino")))));
        return (chip, host);
    }

    [ArduinoPicoFact]
    public void Los_ejemplos_de_Arduino_Pico_hacen_lo_que_dicen()
    {
        var (blink, bh) = Sketch("f10_blink");
        blink.RunUntil(2500 * Ms);
        Assert.Equal(3, bh.Edges(25).SkipWhile(e => !e.Level).Count());
        Assert.Equal(3, bh.Edges(15).SkipWhile(e => !e.Level).Count());

        var (adc, ah) = Sketch("f10_analogreadserial", new RpTraceHost { AnalogSource = (row, _) => row switch { 0 => 1.0, 4 => 3.3, _ => double.NaN } });
        adc.RunUntil(1000 * Ms);
        // 1 V de 3,3: ⌊1·4096/3,3⌉ = 1241, a 10 bits 310.
        Assert.Contains("310\r\n", ah.Serial(0));

        var log = new List<string>();
        var (wire, wh) = Sketch("f10_wire_aht20", new RpTraceHost { CallHandler = Rp2040SketchTests.FakeAht20(log) });
        wire.RunUntil(1000 * Ms);
        Assert.Contains("62.50 % HR  31.25 °C", wh.Serial(0));

        var (servo, sh) = Sketch("f10_servo");
        servo.RunUntil(500 * Ms);
        Assert.True(sh.Edges(15).Count > 40);

        var (pio, ph) = Sketch("f10_pio_parpadeo");
        pio.RunUntil(1600 * Ms);
        var edges = ph.Edges(25).SkipWhile(e => !e.Level).ToList();
        Assert.True(edges.Count >= 5);
        Assert.All(edges.Zip(edges.Skip(1), (a, b) => b.Ns - a.Ns), g => Assert.Equal(250_000_000ul, g));
        output.WriteLine($"blink {blink.Instructions}, adc {adc.Instructions}, wire {wire.Instructions}, servo {servo.Instructions}, pio {pio.Instructions} instrucciones");
    }

    /// <summary>Lanza el main.py del ejemplo por el REPL en crudo (como F5) y deja correr <paramref name="seconds"/>.</summary>
    private static (Rp2040Chip Chip, RpTraceHost Host, string Output) Python(string folder, double seconds, Action<Rp2040Chip, RpTraceHost>? setup = null)
    {
        var (chip, host) = Rp2040MicroPythonTests.Boot();
        setup?.Invoke(chip, host);
        Rp2040MicroPythonTests.Send(chip, host, "\r\n", ">>> ");
        int start = host.Uart.Count;
        var repl = new RawRepl(new MicroPythonLink(chip, host));
        repl.Enter();
        repl.Launch(File.ReadAllText(Example(folder, "main.py")));
        chip.RunUntil(chip.NowPs + (ulong)(seconds * 1000) * Ms);
        return (chip, host, Encoding.UTF8.GetString([.. host.Uart.Skip(start).Where(u => u.Uart == 0).Select(u => u.Value)]));
    }

    private sealed class MicroPythonLink(Rp2040Chip chip, RpTraceHost host) : IReplLink
    {
        private int _read = host.Uart.Count;

        public double Now => chip.NowPs / 1e12;

        public void Write(ReadOnlySpan<byte> bytes) => chip.Usb.Send(bytes);

        public int Read(Span<byte> buffer)
        {
            int n = 0;
            while (n < buffer.Length && _read < host.Uart.Count)
            {
                var u = host.Uart[_read++];
                if (u.Uart == 0) buffer[n++] = u.Value;
            }
            return n;
        }

        public void Idle() => chip.RunUntil(chip.NowPs + 5 * Ms);
    }

    [MicroPythonPicoFact]
    public void Los_ejemplos_de_MicroPython_hacen_lo_que_dicen()
    {
        // El pulsador de GP14 suelto: el pull-up lo deja en 1 y el LED parpadea cada 0,5 s.
        var (_, ph, _) = Python("f10_mpy_pin", 3, (c, _) => c.Gpio.Input(14, true));
        Assert.True(ph.Edges(25).Count >= 5, $"GP25 cambió {ph.Edges(25).Count} veces");

        var (_, _, adc) = Python("f10_mpy_adc", 2.5, (_, h) => h.AnalogSource = (row, _) => row switch { 0 => 1.0, 4 => 3.3, _ => double.NaN });
        output.WriteLine(adc);
        Assert.Contains("GP26 = 1.000 V  T = 27.", adc);

        var log = new List<string>();
        var (_, _, i2c) = Python("f10_mpy_i2c", 1.5, (_, h) => h.CallHandler = Rp2040SketchTests.FakeAht20(log));
        output.WriteLine(i2c);
        Assert.Contains("dispositivos: ['0x38']", i2c);
        Assert.Contains("62.50 % HR  31.25 °C", i2c);

        var (_, pioHost, _) = Python("f10_mpy_pio", 1);
        var edges = pioHost.Edges(25).SkipWhile(e => !e.Level).ToList();
        Assert.True(edges.Count >= 8);
        Assert.All(edges.Zip(edges.Skip(1), (a, b) => b.Ns - a.Ns), g => Assert.Equal(80_000_000ul, g));
    }
}
