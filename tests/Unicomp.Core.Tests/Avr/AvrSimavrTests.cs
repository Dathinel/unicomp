// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Diagnostics;
using System.Globalization;
using System.Text;
using Unicomp.Core.Avr;
using Xunit.Abstractions;

namespace Unicomp.Core.Tests.Avr;

/// <summary>
/// simavr como oráculo (el «Terminado cuando» de F9): el mismo ELF de arduino-cli corre en nuestro AVR y en <c>run_avr</c> de simavr
/// (GPLv3, en <c>.entorno\simavr</c>, solo para pruebas, sin redistribuir), y se comparan la traza de los pines (el VCD de simavr, con
/// sus cambios de PORT) y lo que sale por la UART. Los sketches acaban con <c>cli(); sleep_cpu();</c> para que simavr termine solo.
/// </summary>
public sealed class AvrSimavrTests(ITestOutputHelper output)
{
    /// <summary>El <c>run_avr.exe</c> de simavr: <c>UNICOMP_SIMAVR</c> o <c>.entorno\simavr</c>.</summary>
    public static string? RunAvr
    {
        get
        {
            if (Environment.GetEnvironmentVariable("UNICOMP_SIMAVR") is { Length: > 0 } set && File.Exists(set)) return set;
            string? env = Environment.GetEnvironmentVariable("UNICOMP_ENTORNO");
            for (var dir = new DirectoryInfo(AppContext.BaseDirectory); env is null && dir is not null; dir = dir.Parent)
                if (Directory.Exists(Path.Combine(dir.FullName, ".entorno"))) env = Path.Combine(dir.FullName, ".entorno");
            string? path = env is null ? null : Path.Combine(env, "simavr", "run_avr.exe");
            return path is not null && File.Exists(path) ? path : null;
        }
    }

    private const string End = "Serial.flush(); cli(); set_sleep_mode(SLEEP_MODE_PWR_DOWN); sleep_enable(); sleep_cpu();";

    private sealed record Trace(List<(double Ns, bool Level)> Edges, string Uart);

    /// <summary>simavr: corre el ELF hasta que duerme con las interrupciones apagadas; la traza del pin y la UART (con «.» por cada carácter de control, como la imprime).</summary>
    private Trace Simavr(string elf, string mcu, string port, int bit, (int Channel, int Millivolts)? adc = null)
    {
        string dir = Path.Combine(Path.GetTempPath(), "unicomp-pruebas", "simavr", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string vcd = Path.Combine(dir, "salida.vcd");
        var psi = new ProcessStartInfo(RunAvr!) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = dir };
        foreach (string a in new[] { "-m", mcu, "-f", "16000000", "-o", vcd, "-at", $"PIN=portpin@{port}{bit}" }) psi.ArgumentList.Add(a);
        if (adc is { } a0)
        {
            // La entrada analógica por un VCD de entrada: la señal «adc0_N» va a la IRQ del canal N del ADC, en milivoltios.
            string input = Path.Combine(dir, "entrada.vcd");
            File.WriteAllText(input, string.Create(CultureInfo.InvariantCulture,
                $"$timescale 1ns $end\n$scope module logic $end\n$var wire 16 ! adc0_{a0.Channel} $end\n$upscope $end\n$enddefinitions $end\n#0\nb{Convert.ToString(a0.Millivolts, 2)} !\n"));
            psi.ArgumentList.Add("-i");
            psi.ArgumentList.Add(input);
        }
        psi.ArgumentList.Add(elf);
        using var p = Process.Start(psi)!;
        var err = p.StandardError.ReadToEndAsync();
        string stdout = p.StandardOutput.ReadToEnd();
        Assert.True(p.WaitForExit(120_000), "simavr no acabó en 2 min");
        output.WriteLine("simavr: " + stdout + err.Result);
        // La UART: las líneas que no son mensajes del propio run_avr.
        var uart = new StringBuilder();
        foreach (string line in (stdout + err.Result).Split('\n'))
        {
            string l = line.TrimEnd('\r');
            if (l.Length == 0 || l.StartsWith("Loaded ", StringComparison.Ordinal) || l.StartsWith("Adding ", StringComparison.Ordinal) || l.Contains("simavr", StringComparison.OrdinalIgnoreCase)
                || l.StartsWith("avr_", StringComparison.Ordinal) || l.Contains("sleeping with interrupts off", StringComparison.Ordinal)) continue;
            uart.Append(l).Append('\n');
        }
        var edges = new List<(double, bool)>();
        double t = 0;
        foreach (string raw in File.ReadAllLines(vcd))
        {
            string l = raw.Trim();
            if (l.StartsWith('#')) t = double.Parse(l[1..], CultureInfo.InvariantCulture);
            else if (l is "0!" or "1!") edges.Add((t, l[0] == '1'));
        }
        return new Trace(edges, uart.ToString());
    }

    /// <summary>Nuestro AVR: el mismo programa hasta <paramref name="ms"/>; la traza del pin (sin el primer nivel bajo al ponerlo de salida) y la UART con los caracteres de control como «.».</summary>
    private static Trace Ours(string hex, bool mega, int gpio, double ms, Func<int, double>? analog = null)
    {
        var host = new TraceHost();
        if (analog is not null) host.AnalogSource = (ch, _) => analog(ch);
        var chip = mega ? AvrChip.Atmega2560(host) : AvrChip.Atmega328P(host);
        chip.LoadHex(hex);
        chip.Run((ulong)(ms * 16_000));
        var edges = host.Edges(gpio).SkipWhile(e => !e.Level).Select(e => (e.Cycle * 62.5, e.Level)).ToList();
        var uart = new StringBuilder();
        foreach (char ch in host.Serial)
        {
            if (ch == '\n') uart.Append('\n');
            else uart.Append(ch < ' ' ? '.' : ch);
        }
        return new Trace(edges, uart.ToString());
    }

    /// <summary>
    /// Compara UART y flancos. simavr no cuenta los 4 ciclos (5 en el 2560) de entrar en una interrupción (<c>avr_service_interrupts</c>
    /// salta al vector sin sumar ciclos), y la hoja los pide («The interrupt execution response for all the enabled AVR interrupts is four
    /// clock cycles minimum»): con interrupciones (el Timer0 de millis cada 1,024 ms) nuestro reloj va por delante de simavr unos ciclos
    /// por interrupción. <paramref name="perMsNs"/> es ese margen por ms transcurrido; sin interrupciones (la prueba de ciclos) es 0.
    /// </summary>
    private void Compare(Trace ours, Trace sim, double toleranceNs, double perMsNs = 0)
    {
        output.WriteLine($"nuestro: {ours.Edges.Count} flancos; simavr: {sim.Edges.Count}");
        for (int i = 0; i < Math.Max(ours.Edges.Count, sim.Edges.Count); i++)
            output.WriteLine($"{(i < ours.Edges.Count ? ours.Edges[i].ToString() : "-"),-28} {(i < sim.Edges.Count ? sim.Edges[i].ToString() : "-")}");
        output.WriteLine("UART nuestra:\n" + ours.Uart);
        Assert.Equal(sim.Uart, ours.Uart);
        Assert.Equal(sim.Edges.Count, ours.Edges.Count);
        for (int i = 0; i < sim.Edges.Count; i++)
        {
            Assert.Equal(sim.Edges[i].Level, ours.Edges[i].Level);
            Assert.True(Math.Abs(sim.Edges[i].Ns - ours.Edges[i].Ns) <= toleranceNs + perMsNs * sim.Edges[i].Ns / 1e6,
                $"flanco {i}: nuestro a {ours.Edges[i].Ns:0} ns, simavr a {sim.Edges[i].Ns:0} ns");
        }
    }

    private static string Elf(string name, string source, string fqbn)
    {
        AvrBench.Hex(name, source, fqbn);
        return AvrBench.ElfOf(name, source, fqbn);
    }

    [SimavrTheory]
    [InlineData("arduino:avr:uno", "atmega328p", 'B', 5, 13, false)]
    [InlineData("arduino:avr:mega:cpu=atmega2560", "atmega2560", 'B', 7, 13, true)]
    public void Blink_y_el_puerto_serie_como_simavr(string fqbn, string mcu, char port, int bit, int gpio, bool mega)
    {
        string sketch = $$"""
            #include <avr/sleep.h>
            void setup() {
              Serial.begin(115200);
              pinMode(13, OUTPUT);
              for (int i = 0; i < 5; i++) { digitalWrite(13, HIGH); delay(10); digitalWrite(13, LOW); delay(5); }
              Serial.println("hola desde el AVR");
              Serial.println(millis());
              {{End}}
            }
            void loop() {}
            """;
        string name = mega ? "OraculoBlinkMega" : "OraculoBlinkUno";
        string elf = Elf(name, sketch, fqbn);
        var sim = Simavr(elf, mcu, port.ToString(), bit);
        var ours = Ours(AvrBench.Hex(name, sketch, fqbn), mega, gpio, 150);
        Compare(ours, sim, 2_000, 300);
    }

    /// <summary>Sin interrupciones (cli), esperas exactas por ciclos: el núcleo cuenta igual instrucción a instrucción.</summary>
    [SimavrTheory]
    [InlineData("arduino:avr:uno", "atmega328p", false)]
    [InlineData("arduino:avr:mega:cpu=atmega2560", "atmega2560", true)]
    public void Los_ciclos_sin_interrupciones_como_simavr(string fqbn, string mcu, bool mega)
    {
        string sketch = $$"""
            #include <avr/sleep.h>
            void setup() {
              pinMode(13, OUTPUT);
              cli();
              for (int i = 0; i < 4; i++) { digitalWrite(13, HIGH); __builtin_avr_delay_cycles(1000); digitalWrite(13, LOW); __builtin_avr_delay_cycles(3000); }
              set_sleep_mode(SLEEP_MODE_PWR_DOWN); sleep_enable(); sleep_cpu();
            }
            void loop() {}
            """;
        string name = mega ? "OraculoCiclosMega" : "OraculoCiclosUno";
        string elf = Elf(name, sketch, fqbn);
        var sim = Simavr(elf, mcu, "B", mega ? 7 : 5);
        var ours = Ours(AvrBench.Hex(name, sketch, fqbn), mega, 13, 10);
        // Solo las distancias entre flancos: el arranque (init de Arduino con sus interrupciones) no entra.
        // En ciclos: el VCD de simavr va en ns enteros (62,5 ns por ciclo, redondeado).
        var d1 = ours.Edges.Zip(ours.Edges.Skip(1), (x, y) => Math.Round((y.Ns - x.Ns) / 62.5)).ToList();
        var d2 = sim.Edges.Zip(sim.Edges.Skip(1), (x, y) => Math.Round((y.Ns - x.Ns) / 62.5)).ToList();
        output.WriteLine(string.Join(" ", d1) + "\n" + string.Join(" ", d2));
        Assert.Equal(d2, d1);
    }

    [SimavrFact]
    public void AnalogReadSerial_como_simavr()
    {
        string sketch = $$"""
            #include <avr/sleep.h>
            void setup() {
              Serial.begin(115200);
              analogReference(INTERNAL);
              for (int i = 0; i < 3; i++) Serial.println(analogRead(A0));
              {{End}}
            }
            void loop() {}
            """;
        string elf = Elf("OraculoAnalog", sketch, "arduino:avr:uno");
        var sim = Simavr(elf, "atmega328p", "B", 5, (0, 500));
        var ours = Ours(AvrBench.Hex("OraculoAnalog", sketch, "arduino:avr:uno"), false, 13, 100, ch => ch == 0 ? 0.5 : 0);
        Compare(ours, sim, 2_000, 300);
    }

    [SimavrFact]
    public void Servo_como_simavr()
    {
        string sketch = $$"""
            #include <avr/sleep.h>
            #include <Servo.h>
            Servo s;
            void setup() {
              Serial.begin(115200);
              s.attach(9);
              s.write(0); delay(60);
              s.write(90); delay(60);
              s.write(180); delay(60);
              s.detach();
              Serial.println("fin");
              {{End}}
            }
            void loop() {}
            """;
        string elf = Elf("OraculoServo", sketch, "arduino:avr:uno");
        var sim = Simavr(elf, "atmega328p", "B", 1);
        var ours = Ours(AvrBench.Hex("OraculoServo", sketch, "arduino:avr:uno"), false, 9, 250);
        Compare(ours, sim, 2_000, 300);
    }
}

/// <summary>Prueba contra simavr: omitida si falta arduino-cli o <c>run_avr.exe</c>.</summary>
public sealed class SimavrFactAttribute : FactAttribute
{
    public SimavrFactAttribute()
    {
        if (AvrBench.Cli is null) Skip = "falta arduino-cli (el del Arduino IDE) con el núcleo arduino:avr";
        else if (AvrSimavrTests.RunAvr is null) Skip = "falta run_avr.exe de simavr (.entorno\\simavr o UNICOMP_SIMAVR)";
    }
}

public sealed class SimavrTheoryAttribute : TheoryAttribute
{
    public SimavrTheoryAttribute()
    {
        if (AvrBench.Cli is null) Skip = "falta arduino-cli (el del Arduino IDE) con el núcleo arduino:avr";
        else if (AvrSimavrTests.RunAvr is null) Skip = "falta run_avr.exe de simavr (.entorno\\simavr o UNICOMP_SIMAVR)";
    }
}
