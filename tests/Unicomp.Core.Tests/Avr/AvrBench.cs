// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Unicomp.Core.Avr;
using Unicomp.Core.Cosim;

namespace Unicomp.Core.Tests.Avr;

/// <summary>
/// Lo que necesitan las pruebas del AVR con programas de verdad: el <c>arduino-cli</c> del Arduino IDE (o <c>UNICOMP_ARDUINO_CLI</c>)
/// con el núcleo <c>arduino:avr</c>. Cada sketch se compila una vez y su HEX queda en el temporal, por la huella del fuente.
/// </summary>
internal static class AvrBench
{
    public static string? Cli
    {
        get
        {
            if (Environment.GetEnvironmentVariable("UNICOMP_ARDUINO_CLI") is { Length: > 0 } set && File.Exists(set)) return set;
            string ide = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Arduino IDE", "resources", "app", "lib", "backend", "resources", "arduino-cli.exe");
            return File.Exists(ide) ? ide : null;
        }
    }

    /// <summary>Compila el sketch para <paramref name="fqbn"/> y devuelve su HEX (sin cargador de arranque).</summary>
    public static string Hex(string name, string source, string fqbn = "arduino:avr:uno")
    {
        string print = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(fqbn + "\n" + source)))[..16];
        string root = Path.Combine(Path.GetTempPath(), "unicomp-pruebas", "avr", $"{name}-{print}");
        string hex = Path.Combine(root, "out", name + ".ino.hex");
        if (File.Exists(hex)) return File.ReadAllText(hex);
        string sketch = Path.Combine(root, name);
        Directory.CreateDirectory(sketch);
        File.WriteAllText(Path.Combine(sketch, name + ".ino"), source);
        var psi = new ProcessStartInfo(Cli!)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        psi.Environment["ARDUINO_BUILD_CACHE_PATH"] = Path.Combine(Path.GetTempPath(), "unicomp-pruebas", "avr", "cache");
        foreach (string a in new[] { "compile", "--jobs", "2", "--fqbn", fqbn, "--build-path", Path.Combine(root, "build"), "--output-dir", Path.Combine(root, "out"), sketch }) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var stderr = p.StandardError.ReadToEndAsync();
        string stdout = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        Assert.True(p.ExitCode == 0 && File.Exists(hex), $"No compiló {name}: {stdout}\n{stderr.Result}");
        return File.ReadAllText(hex);
    }

    /// <summary>El ELF de un sketch ya compilado con <see cref="Hex"/> (el mismo programa, con sus símbolos: para simavr).</summary>
    public static string ElfOf(string name, string source, string fqbn = "arduino:avr:uno")
    {
        string print = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(fqbn + "\n" + source)))[..16];
        return Path.Combine(Path.GetTempPath(), "unicomp-pruebas", "avr", $"{name}-{print}", "out", name + ".ino.elf");
    }

    /// <summary>El HEX de un ejemplo de la instalación de arduino:avr o de las bibliotecas que trae el IDE.</summary>
    public static string Example(string name, string source) => Hex(name, source);
}

/// <summary>Prueba con un programa compilado por arduino-cli: omitida si no está.</summary>
public sealed class AvrFactAttribute : FactAttribute
{
    public AvrFactAttribute()
    {
        if (AvrBench.Cli is null) Skip = "falta arduino-cli (el del Arduino IDE) con el núcleo arduino:avr";
    }
}

/// <summary>Teoría con un programa compilado por arduino-cli: omitida si no está.</summary>
public sealed class AvrTheoryAttribute : TheoryAttribute
{
    public AvrTheoryAttribute()
    {
        if (AvrBench.Cli is null) Skip = "falta arduino-cli (el del Arduino IDE) con el núcleo arduino:avr";
    }
}

/// <summary>Un anfitrión que apunta todo: los cambios de pin, los PWM, la serie y los avisos; la parte analógica y las llamadas son guionables.</summary>
internal sealed class TraceHost : IAvrHost
{
    public List<(ulong Cycle, PinState State)> Pins { get; } = [];

    public List<(ulong Cycle, PwmDescriptor Pwm)> Pwms { get; } = [];

    public List<(ulong Cycle, uint Baud, uint FrameNs, byte Value)> Uart { get; } = [];

    public List<string> Notices { get; } = [];

    public List<(ulong Cycle, uint Kind, uint A, uint B)> Calls { get; } = [];

    public Func<int, ulong, double> AnalogSource { get; set; } = (_, _) => double.NaN;

    public Func<uint, uint, uint, uint> CallHandler { get; set; } = (_, _, _) => 1;

    public double Vcc { get; set; } = 5.0;

    public string Serial => Encoding.ASCII.GetString([.. Uart.Select(u => u.Value)]);

    public void PinChanged(ulong cycle, PinState state) => Pins.Add((cycle, state));

    public void Pwm(ulong cycle, PwmDescriptor pwm) => Pwms.Add((cycle, pwm));

    public void UartByte(ulong cycle, int uart, uint baud, uint frameNs, byte value) => Uart.Add((cycle, baud, frameNs, value));

    public void Notice(ulong cycle, string text) => Notices.Add(text);

    public uint BusCall(ulong cycle, uint kind, uint a, uint b)
    {
        Calls.Add((cycle, kind, a, b));
        return CallHandler(kind, a, b);
    }

    public double Analog(int channel, ulong cycle) => AnalogSource(channel, cycle);

    /// <summary>Los cambios de nivel de salida de un pin (ciclo, nivel), sin repetir niveles.</summary>
    public List<(ulong Cycle, bool Level)> Edges(int gpio)
    {
        var list = new List<(ulong, bool)>();
        bool? last = null;
        foreach (var (c, s) in Pins)
        {
            if (s.Gpio != gpio || s.Mode is not (PinMode.GpioOutput or PinMode.PeripheralOutput)) continue;
            if (last == s.Level) continue;
            last = s.Level;
            list.Add((c, s.Level));
        }
        return list;
    }

    /// <summary>Un chip ATmega328P con el programa cargado y este anfitrión.</summary>
    public AvrChip Chip(string hex)
    {
        var chip = AvrChip.Atmega328P(this);
        chip.LoadHex(hex);
        return chip;
    }
}
