// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Runtime.Versioning;
using Unicomp.App.Services.Micros;
using Unicomp.App.Tests.Theme;
using Unicomp.Core.Audio;
using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Editor;
using Xunit.Abstractions;

namespace Unicomp.App.Tests.Micros;

/// <summary>Lo que necesitan las pruebas de F6 con el ESP32 de verdad: el módulo de QEMU y <c>arduino-cli</c> (no hace falta el sketch de la estación).</summary>
[SupportedOSPlatform("windows")]
internal static class F6Bench
{
    public static string? Missing =>
        QemuBench.Module is null ? "falta el módulo del ESP32 (build\\compilar-qemu-esp32.ps1 lo deja en .entorno\\qemu-esp32\\modulo)"
        : QemuBench.Cli is null ? "falta arduino-cli (el del Arduino IDE)"
        : null;

    /// <summary>El catálogo de las pruebas con las piezas de F4 (zumbadores) y de F6 (micrófono y webcams).</summary>
    public static readonly Lazy<ComponentCatalog> Catalog = new(() =>
    {
        ComponentCatalog Read(string file) => CatalogJson.ReadFile(Path.Combine(AppContext.BaseDirectory, "Datos", file));
        var extra = Read("catalogo-f4.json").Components.Concat(Read("catalogo-f6.json").Components).ToList();
        var ids = extra.Select(c => c.Id).ToHashSet();
        return QemuBench.Catalog with { Components = [.. QemuBench.Catalog.Components.Where(c => !ids.Contains(c.Id)), .. extra] };
    });

    /// <summary>Compila un sketch de <c>guias\firmware</c> para la NodeMCU-32S (la que arranca en QEMU) y da la imagen.</summary>
    public static string Build(string sketch)
    {
        var toolchain = ArduinoToolchain.Detect();
        var cli = new ArduinoCli(QemuBench.Cli!, Path.Combine(Path.GetTempPath(), "unicomp-pruebas", "arduino")) { ConfigFile = toolchain?.ConfigFile };
        var build = cli.BuildAsync(Path.Combine(NoLooseColorsTest.RepositoryRoot(), "guias", "firmware", sketch), "esp32:esp32:nodemcu-32s").GetAwaiter().GetResult();
        Assert.True(build.Ok, $"No compiló {sketch}: {build.Message}\n{build.Log}");
        return build.Image!;
    }
}

/// <summary>Prueba con el ESP32 de verdad para F6: omitida si falta el módulo de QEMU o arduino-cli.</summary>
[SupportedOSPlatform("windows")]
public sealed class F6QemuFactAttribute : FactAttribute
{
    public F6QemuFactAttribute() => Skip = F6Bench.Missing;
}

/// <summary>
/// F6, audio con el firmware de verdad compilado con arduino-cli y corrido en QEMU: <c>tone(G25, 440)</c> suena a 440 Hz medidos con
/// FFT en el búfer que recibe el <see cref="IAudioSink"/> (sin altavoz), y un aplauso inyectado por la <see cref="IAudioSource"/> del
/// micrófono enciende un LED por umbral en el firmware.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class CamaraAudioQemuTests(ITestOutputHelper output)
{
    private static Circuit Tone()
    {
        var c = new Circuit();
        c.Components.Add(new ComponentInstance("U1", "NodeMCU_32S"));
        c.Components.Add(new ComponentInstance("BZ1", "Buzzer_pasivo_9mm"));
        c.Connect(new("U1", "G25"), new("BZ1", "+"));
        c.Connect(new("BZ1", "-"), new("U1", "GND"));
        return c;
    }

    [F6QemuFact]
    public void tone_G25_440_suena_a_440_Hz_medidos_con_FFT_en_el_sumidero()
    {
        string image = F6Bench.Build("f6_tono");
        using var host = new ModuleMcuHost(() => QemuBench.Module);
        host.Load("U1", image, Path.Combine(Path.GetTempPath(), "unicomp-pruebas", "flash-f6-tono"));
        var sink = new MemoryAudioSink();
        using var live = new LiveSimulation(F6Bench.Catalog.Value) { Micros = host, Audio = new AudioEngine(sink) };
        live.Set(Tone());
        while ((live.Snapshot?.Time ?? 0) < 2.5) live.Advance(0.05);
        live.Audio!.Flush();
        Assert.Null(host.Micro("U1")!.Fault);
        var samples = sink.ToArray();
        // El firmware arranca y llama a tone() en el primer segundo: se mide el último segundo entero, ya sonando.
        var tail = samples.AsSpan(samples.Length - AudioFormat.SampleRate).ToArray();
        double f = Fft.PeakFrequency(tail);
        double peak = tail.Max();
        output.WriteLine($"tone(25, 440) en QEMU: {f:0.000} Hz medidos en {tail.Length} muestras (pico {peak:0.00}); serie: «{live.Serial("U1").Trim()}»");
        Assert.True(peak > 0.3, $"no suena nada (pico {peak}); serie: «{live.Serial("U1")}»");
        Assert.Equal(440, f, 1.0);
    }

    private static Circuit Clap()
    {
        var c = new Circuit();
        c.Components.Add(new ComponentInstance("U1", "NodeMCU_32S"));
        c.Components.Add(new ComponentInstance("MK1", "Microfono_MAX4466"));
        c.Components.Add(new ComponentInstance("R1", "Resistencia_330"));
        c.Components.Add(new ComponentInstance("D1", "LED_5mm_Rojo"));
        c.Connect(new("MK1", "VCC"), new("U1", "3V3"));
        c.Connect(new("MK1", "GND"), new("U1", "GND"));
        c.Connect(new("MK1", "OUT"), new("U1", "G34"));
        c.Connect(new("U1", "G2"), new("R1", "1"));
        c.Connect(new("R1", "2"), new("D1", "A"));
        c.Connect(new("D1", "K"), new("U1", "GND"));
        return c;
    }

    [F6QemuFact]
    public void Un_aplauso_inyectado_en_el_microfono_enciende_el_LED_por_umbral_en_el_firmware()
    {
        string image = F6Bench.Build("f6_aplauso");
        using var host = new ModuleMcuHost(() => QemuBench.Module);
        host.Load("U1", image, Path.Combine(Path.GetTempPath(), "unicomp-pruebas", "flash-f6-aplauso"));
        using var live = new LiveSimulation(F6Bench.Catalog.Value) { Micros = host };
        live.Set(Clap());
        // El sonido llega desde fuera, como llegaría del micrófono del PC: un aplauso a los 2,5 s del tiempo virtual (el micro ya escucha).
        const double clapAt = 2.5;
        live.SetAudioSource("MK1", new ClapSource(clapAt));
        double? onAt = null, offAt = null;
        bool earlyOn = false;
        while ((live.Snapshot?.Time ?? 0) < 4.2)
        {
            var snap = live.Advance(0.01);
            bool on = snap.Leds.TryGetValue("D1", out var led) && led.State == LedState.On;
            if (on && snap.Time < clapAt) earlyOn = true;
            if (on && snap.Time >= clapAt) onAt ??= snap.Time;
            if (!on && onAt is not null) offAt ??= snap.Time;
        }

        Assert.Null(host.Micro("U1")!.Fault);
        output.WriteLine($"aplauso a los {clapAt:0.000} s: LED encendido a los {onAt:0.000} s, apagado a los {offAt:0.000} s; serie: «{live.Serial("U1").Trim()}»");
        Assert.False(earlyOn, "el LED se encendió antes del aplauso (ruido o polarización mal leídos)");
        Assert.True(onAt is not null, $"el LED no se encendió con el aplauso; serie: «{live.Serial("U1")}»");
        Assert.InRange(onAt!.Value - clapAt, 0, 0.1);
        Assert.True(offAt is not null && offAt.Value - onAt.Value is > 0.2 and < 0.8, $"el LED debería quedarse unos 300 ms (apagado a {offAt})");
    }
}
