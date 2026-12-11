// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Unicomp.Core.Rp2040;
using Xunit.Abstractions;

namespace Unicomp.Core.Tests.Rp2040;

/// <summary>
/// rp2040js 1.4.2 (MIT, de Wokwi; solo en pruebas, en <c>.entorno\rp2040js</c>) como oráculo: la misma flash corre en los dos emuladores
/// y se comparan los cambios del pin y lo que sale por el USB. rp2040js no tiene bootrom (la oficial no está en el equipo): el arnés
/// <c>Datos\rp2040js\oraculo.mjs</c> le carga la tabla de nuestra <see cref="Rp2040Rom"/> con «BKPT #n» en cada trozo y atiende los
/// trozos en JS como Rp2040Rom.Call. Las funciones de la ROM son nuestras en los dos lados (el oráculo no las comprueba); la CPU, el
/// PIO, el GPIO, el temporizador, los relojes y el USB son de cada emulador.
/// </summary>
public sealed class Rp2040OraculoRp2040jsTests(ITestOutputHelper output)
{
    private const ulong Ms = 1_000_000_000;

    public const string Blink = """
        int n = 0;
        void setup() { Serial.begin(115200); pinMode(15, OUTPUT); }
        void loop() {
          digitalWrite(15, HIGH);
          Serial.printf("on %d\n", ++n);
          delay(100);
          digitalWrite(15, LOW);
          Serial.printf("off %d\n", ++n);
          delay(100);
        }
        """;

    internal sealed record Oracle(List<(ulong Ns, bool Level)> Edges, string Serial, string? Error, ulong EndNs, double? UsbNs, double ClkSys, string RomCalls, string Warnings);

    /// <summary>La ROM de Unicomp con «BKPT #n» en el trozo n (0x100 + 2·n), para rp2040js.</summary>
    internal static byte[] BreakpointRom()
    {
        var rom = Rp2040Rom.Build();
        for (int n = 0; n < 96; n++) BinaryPrimitives.WriteUInt16LittleEndian(rom.AsSpan(0x100 + 2 * n), (ushort)(0xBE00 | n));
        return rom;
    }

    internal static Oracle RunOracle(byte[] flash, double seconds, int gpio, (string Send, string Until)[]? script = null)
    {
        string dir = Path.Combine(Path.GetTempPath(), "unicomp-pruebas", "rp2040js", Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, "rom.bin"), BreakpointRom());
        File.WriteAllBytes(Path.Combine(dir, "flash.bin"), flash);
        string config = Path.Combine(dir, "config.json");
        File.WriteAllText(config, JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["rp2040js"] = Rp2040jsBench.Package!,
            ["rom"] = Path.Combine(dir, "rom.bin"),
            ["flash"] = Path.Combine(dir, "flash.bin"),
            ["seconds"] = seconds,
            ["pins"] = new[] { gpio },
            ["script"] = (script ?? []).Select(s => new Dictionary<string, string> { ["send"] = s.Send, ["until"] = s.Until }).ToArray(),
        }));
        var psi = new ProcessStartInfo(Rp2040jsBench.Node!) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        psi.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "Datos", "rp2040js", "oraculo.mjs"));
        psi.ArgumentList.Add(config);
        using var p = Process.Start(psi)!;
        var stderr = p.StandardError.ReadToEndAsync();
        string stdout = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        string last = stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? "";
        Assert.True(p.ExitCode == 0 && last.StartsWith('{'), $"node salió con {p.ExitCode}: {stdout} {stderr.Result}");
        using var json = JsonDocument.Parse(last);
        var root = json.RootElement;
        var edges = new List<(ulong, bool)>();
        bool? previous = null;
        foreach (var e in root.GetProperty("pins").EnumerateArray())
        {
            bool level = e[2].GetInt32() == 1;
            if (previous == level) continue;
            previous = level;
            edges.Add(((ulong)Math.Round(e[0].GetDouble()), level));
        }
        string? error = root.GetProperty("error").GetString();
        // Con un error se quedan la ROM, la flash y la configuración para repetirlo a mano con node.
        if (error is null) Directory.Delete(dir, true);
        return new Oracle(edges, root.GetProperty("serial").GetString()!, error is null ? null : $"{error} [en {dir}]", (ulong)root.GetProperty("endNs").GetDouble(),
            root.GetProperty("usbConnectedNs").ValueKind == JsonValueKind.Number ? root.GetProperty("usbConnectedNs").GetDouble() : null,
            root.GetProperty("clkSys").GetDouble(), root.GetProperty("romCalls").ToString(), string.Join(" | ", root.GetProperty("warnings").EnumerateArray().Select(w => w.GetString())));
    }

    private static string Show(IEnumerable<(ulong Ns, bool Level)> edges) => string.Join(" ", edges.Select(e => $"{e.Ns / 1e6:0.000}{(e.Level ? "↑" : "↓")}"));

    /// <summary>
    /// Corre el UF2 en los dos y compara los flancos de <paramref name="gpio"/> desde el primer ↑: los mismos niveles, cada intervalo entre
    /// <paramref name="halfNs"/> y <paramref name="halfNs"/> + <paramref name="slackNs"/> en los dos (lo que dice el programa) y la
    /// diferencia entre los intervalos de uno y otro dentro de <paramref name="toleranceNs"/>. El instante del primer ↑ solo se apunta:
    /// el arranque corre a ROSC desde la flash, y rp2040js no modela la XIP (cada lectura de flash, un ciclo).
    /// </summary>
    private (Oracle Js, RpTraceHost Ours) ComparePins(string uf2, double seconds, int gpio, ulong halfNs, ulong slackNs, ulong toleranceNs)
    {
        var host = new RpTraceHost();
        var chip = host.Chip(File.ReadAllBytes(uf2));
        var flash = chip.Flash.ToArray();
        double? cdcMs = null;
        for (ulong t = Ms; t <= (ulong)(seconds * 1000) * Ms; t += Ms)
        {
            chip.RunUntil(t);
            if (chip.Usb.CdcOpen) cdcMs ??= t / 1e9;
        }
        var js = RunOracle(flash, seconds, gpio);
        var ours = host.Edges(gpio).SkipWhile(e => !e.Level).ToList();
        var theirs = js.Edges.SkipWhile(e => !e.Level).ToList();
        output.WriteLine($"Unicomp:  {Show(ours)} (clk_sys {chip.Clocks.SysHz / 1e6:0.###} MHz)");
        output.WriteLine($"rp2040js: {Show(theirs)} (clk_sys {js.ClkSys / 1e6:0.###} MHz)");
        output.WriteLine($"rp2040js: error {js.Error ?? "ninguno"}; ROM {js.RomCalls}; avisos {js.Warnings}");
        output.WriteLine($"CDC abierto: Unicomp ≤ {cdcMs:0} ms, rp2040js {js.UsbNs / 1e6:0.000} ms");
        Assert.Null(js.Error);
        int n = Math.Min(ours.Count, theirs.Count);
        Assert.True(n >= 4 && Math.Abs(ours.Count - theirs.Count) <= 1, $"flancos: Unicomp {ours.Count}, rp2040js {theirs.Count}");
        long worst = 0;
        var gaps = new List<string>();
        for (int i = 0; i < n; i++)
        {
            Assert.Equal(ours[i].Level, theirs[i].Level);
            if (i == 0) continue;
            ulong a = ours[i].Ns - ours[i - 1].Ns, b = theirs[i].Ns - theirs[i - 1].Ns;
            gaps.Add($"{a / 1e3:0.000}/{b / 1e3:0.000}");
            Assert.InRange(a, halfNs, halfNs + slackNs);
            Assert.InRange(b, halfNs, halfNs + slackNs);
            long d = (long)a - (long)b;
            if (Math.Abs(d) > Math.Abs(worst)) worst = d;
        }
        output.WriteLine($"intervalos µs (Unicomp/rp2040js): {string.Join(" ", gaps)}");
        output.WriteLine($"primer ↑: Unicomp {ours[0].Ns / 1e6:0.000} ms, rp2040js {theirs[0].Ns / 1e6:0.000} ms; mayor diferencia entre intervalos {worst / 1e3:0.000} µs; " +
            $"deriva tras {n} flancos {((long)(ours[n - 1].Ns - ours[0].Ns) - (long)(theirs[n - 1].Ns - theirs[0].Ns)) / 1e3:0.000} µs");
        Assert.InRange(Math.Abs(worst), 0, (long)toleranceNs);
        return (js, host);
    }

    [Rp2040jsFact(Rp2040jsNeeds.ArduinoPico)]
    public void Blink_de_Arduino_da_los_mismos_flancos_y_la_misma_serie_que_rp2040js()
    {
        // delay(100) lo cuenta el temporizador de 1 µs en los dos: cada mitad es 100 ms más lo que tarda el cuerpo del bucle (digitalWrite y
        // el printf por el USB), que depende de los ciclos de cada CPU y de cuándo cada anfitrión USB completa el IN. Medido: 25-88 µs aquí
        // y 9-36 µs en rp2040js, que da por hecho el IN al armarlo y mete la interrupción del USB dentro del intervalo; los primeros
        // intervalos llevan además la enumeración (el CDC abre a ~20 y ~48 ms). Tolerancia: 0,2 ms sobre los 100 ms del programa y 0,1 ms
        // (0,1 %) entre los dos emuladores, con margen sobre los 79 µs medidos; sin el printf los dos difieren en menos de 1 µs.
        var (js, host) = ComparePins(Rp2040Bench.Uf2("OraculoBlink", Blink), 2.5, 15, 100_000_000, 200_000, 100_000);
        string ours = host.Serial(0);
        output.WriteLine($"serie Unicomp:  {ours.Replace("\n", " | ", StringComparison.Ordinal)}");
        output.WriteLine($"serie rp2040js: {js.Serial.Replace("\n", " | ", StringComparison.Ordinal)}");
        Assert.Equal(ours, js.Serial);
    }

    [Rp2040jsFact(Rp2040jsNeeds.ArduinoPico)]
    public void El_parpadeo_por_PIO_da_los_mismos_flancos_que_rp2040js()
    {
        // El PIO cuenta ciclos de clk_sys (200 MHz en los dos): cada mitad, clk_sys/4 ciclos exactos, 250 ms sin tolerancia.
        ComparePins(Rp2040Bench.Uf2("PioBlink", Rp2040SketchTests.PioBlink), 1.6, 25, 250_000_000, 0, 0);
    }

    [Rp2040jsFact(Rp2040jsNeeds.MicroPython)]
    public void El_print_de_MicroPython_sale_igual_por_el_USB_que_en_rp2040js()
    {
        var script = new[] { ("\r\n", ">>> "), ("print('hola', 6*7)\r\n", "\r\n>>> ") };
        var (chip, host) = Rp2040MicroPythonTests.Boot(output);
        var loaded = new RpTraceHost().Chip(File.ReadAllBytes(Rp2040Bench.MicroPython!)).Flash.ToArray();
        string ours = "";
        foreach (var (send, until) in script) ours += Rp2040MicroPythonTests.Send(chip, host, send, until);
        var js = RunOracle(loaded, 0, 25, script);
        output.WriteLine($"Unicomp:  {ours}");
        output.WriteLine($"rp2040js: {js.Serial}");
        output.WriteLine($"rp2040js: error {js.Error ?? "ninguno"}; ROM {js.RomCalls}; avisos {js.Warnings}");
        Assert.Null(js.Error);
        Assert.Contains("print('hola', 6*7)\r\nhola 42\r\n>>> ", ours);
        Assert.Contains("print('hola', 6*7)\r\nhola 42\r\n>>> ", js.Serial);
        Assert.Equal(ours[ours.IndexOf("MicroPython", StringComparison.Ordinal)..], js.Serial[js.Serial.IndexOf("MicroPython", StringComparison.Ordinal)..]);
    }
}

public enum Rp2040jsNeeds
{
    ArduinoPico,
    MicroPython,
}

/// <summary>Node y rp2040js: el oráculo de <see cref="Rp2040OraculoRp2040jsTests"/>.</summary>
internal static class Rp2040jsBench
{
    public static string? Node => (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
        .Select(d => Path.Combine(d.Trim('"'), OperatingSystem.IsWindows() ? "node.exe" : "node")).FirstOrDefault(File.Exists);

    /// <summary>La carpeta del paquete (la de package.json) en <c>.entorno\rp2040js\node_modules\rp2040js</c>, de UNICOMP_ENTORNO o del árbol.</summary>
    public static string? Package
    {
        get
        {
            var roots = new List<string>();
            if (Environment.GetEnvironmentVariable("UNICOMP_ENTORNO") is { Length: > 0 } e) roots.Add(e);
            for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent) roots.Add(Path.Combine(dir.FullName, ".entorno"));
            return roots.Select(r => Path.Combine(r, "rp2040js", "node_modules", "rp2040js")).FirstOrDefault(d => File.Exists(Path.Combine(d, "dist", "esm", "index.js")));
        }
    }
}

/// <summary>Prueba contra rp2040js: omitida si faltan Node o rp2040js, o el programa que corre.</summary>
public sealed class Rp2040jsFactAttribute : FactAttribute
{
    public Rp2040jsFactAttribute(Rp2040jsNeeds needs)
    {
        if (Rp2040jsBench.Node is null) Skip = "falta node en el PATH (el oráculo rp2040js corre en Node)";
        else if (Rp2040jsBench.Package is null) Skip = "falta rp2040js en .entorno\\rp2040js\\node_modules\\rp2040js";
        else if (needs == Rp2040jsNeeds.ArduinoPico && !Rp2040Bench.ArduinoPico) Skip = "falta arduino-cli (el del Arduino IDE) con el núcleo rp2040:rp2040";
        else if (needs == Rp2040jsNeeds.MicroPython && Rp2040Bench.MicroPython is null) Skip = $"falta {Rp2040Bench.MicroPythonFile} en .entorno\\micropython";
    }
}
