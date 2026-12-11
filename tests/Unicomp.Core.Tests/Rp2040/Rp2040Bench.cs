// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Unicomp.Core.Cosim;
using Unicomp.Core.Rp2040;

namespace Unicomp.Core.Tests.Rp2040;

/// <summary>
/// Lo que necesitan las pruebas del RP2040 con programas de verdad: el UF2 de MicroPython de <c>.entorno\micropython</c> (de
/// <c>UNICOMP_ENTORNO</c> o del árbol) y un anfitrión que apunta todo.
/// </summary>
internal static class Rp2040Bench
{
    public const string MicroPythonFile = "RPI_PICO-20260824-v1.29.0.uf2";

    /// <summary>El núcleo rp2040:rp2040 (Arduino-Pico) instalado junto al arduino-cli del Arduino IDE.</summary>
    public static bool ArduinoPico => Avr.AvrBench.Cli is not null && Directory.Exists(Path.Combine(
        Environment.GetEnvironmentVariable("UNICOMP_ARDUINO15") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Arduino15"),
        "packages", "rp2040", "hardware", "rp2040"));

    /// <summary>Compila el sketch para la Pico y devuelve la ruta de su UF2 (con su ELF al lado); se compila una vez por huella.</summary>
    public static string Uf2(string name, string source, string fqbn = "rp2040:rp2040:rpipico")
    {
        string print = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(fqbn + "|" + source)))[..16];
        string root = Path.Combine(Path.GetTempPath(), "unicomp-pruebas", "rp2040", $"{name}-{print}");
        string uf2 = Path.Combine(root, "out", name + ".ino.uf2");
        if (File.Exists(uf2)) return uf2;
        string sketch = Path.Combine(root, name);
        Directory.CreateDirectory(sketch);
        File.WriteAllText(Path.Combine(sketch, name + ".ino"), source);
        var psi = new ProcessStartInfo(Avr.AvrBench.Cli!)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        psi.Environment["ARDUINO_BUILD_CACHE_PATH"] = Path.Combine(Path.GetTempPath(), "unicomp-pruebas", "rp2040", "cache");
        foreach (string a in new[] { "compile", "--jobs", "2", "--fqbn", fqbn, "--build-path", Path.Combine(root, "build"), "--output-dir", Path.Combine(root, "out"), sketch }) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var stderr = p.StandardError.ReadToEndAsync();
        string stdout = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        Assert.True(p.ExitCode == 0 && File.Exists(uf2), $"No compiló {name}: {stdout} {stderr.Result}");
        return uf2;
    }

    public static string? MicroPython => Unicomp.Core.Code.MicroPython.FirmwareStore.DevelopmentFolder() is { } dir && File.Exists(Path.Combine(dir, MicroPythonFile))
        ? Path.Combine(dir, MicroPythonFile)
        : null;
}

/// <summary>Prueba con el UF2 de MicroPython para la Pico: omitida si no está.</summary>
public sealed class MicroPythonPicoFactAttribute : FactAttribute
{
    public MicroPythonPicoFactAttribute()
    {
        if (Rp2040Bench.MicroPython is null) Skip = $"falta {Rp2040Bench.MicroPythonFile} en .entorno\\micropython";
    }
}

/// <summary>Prueba con un sketch compilado por arduino-cli con el núcleo rp2040:rp2040: omitida si no está.</summary>
public sealed class ArduinoPicoFactAttribute : FactAttribute
{
    public ArduinoPicoFactAttribute()
    {
        if (!Rp2040Bench.ArduinoPico) Skip = "falta arduino-cli (el del Arduino IDE) con el núcleo rp2040:rp2040";
    }
}

/// <summary>Un anfitrión que apunta los pines, los PWM, la serie y los avisos; la parte analógica y las llamadas son guionables.</summary>
internal sealed class RpTraceHost : IRp2040Host
{
    public List<(ulong Ns, PinState State)> Pins { get; } = [];

    public List<(ulong Ns, PwmDescriptor Pwm)> Pwms { get; } = [];

    public List<(ulong Ns, int Uart, byte Value)> Uart { get; } = [];

    public List<string> Notices { get; } = [];

    public List<(ulong Ns, uint Kind, uint A, uint B)> Calls { get; } = [];

    public Func<int, ulong, double> AnalogSource { get; set; } = (row, _) => row == 4 ? 3.3 : double.NaN;

    public Func<uint, uint, uint, uint> CallHandler { get; set; } = (kind, _, _) => kind == CosimRecords.CallI2c ? 1u : 0xFFu;

    public double TemperatureC { get; set; } = 27;

    public string Serial(int uart = 0) => Encoding.UTF8.GetString([.. Uart.Where(u => u.Uart == uart).Select(u => u.Value)]);

    public void PinChanged(ulong ns, PinState state) => Pins.Add((ns, state));

    public void Pwm(ulong ns, PwmDescriptor pwm) => Pwms.Add((ns, pwm));

    public void UartByte(ulong ns, int uart, uint baud, uint frameNs, byte value) => Uart.Add((ns, uart, value));

    public void Notice(ulong ns, string text) => Notices.Add(text);

    public uint BusCall(ulong ns, uint kind, uint a, uint b)
    {
        Calls.Add((ns, kind, a, b));
        return CallHandler(kind, a, b);
    }

    public double Analog(int row, ulong ns) => AnalogSource(row, ns);

    /// <summary>Los cambios de nivel de salida de un pin (ns, nivel), sin repetir niveles.</summary>
    public List<(ulong Ns, bool Level)> Edges(int gpio)
    {
        var list = new List<(ulong, bool)>();
        bool? last = null;
        foreach (var (t, s) in Pins)
        {
            if (s.Gpio != gpio || s.Mode is not (PinMode.GpioOutput or PinMode.PeripheralOutput)) continue;
            if (last == s.Level) continue;
            last = s.Level;
            list.Add((t, s.Level));
        }
        return list;
    }

    /// <summary>Un RP2040 con la imagen cargada y arrancado.</summary>
    public Rp2040Chip Chip(byte[] image)
    {
        var chip = new Rp2040Chip(this);
        chip.Load(image);
        chip.Reset();
        return chip;
    }
}
