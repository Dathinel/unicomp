// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Runtime.Versioning;
using Unicomp.App.Services.Audio;
using Unicomp.Core.Audio;
using Xunit.Abstractions;

namespace Unicomp.App.Tests.Sound;

/// <summary>Prueba con el dispositivo de reproducción de verdad: omitida si el equipo no tiene salida de sonido. Solo entrega silencio.</summary>
[SupportedOSPlatform("windows")]
public sealed class WasapiFactAttribute : FactAttribute
{
    public WasapiFactAttribute()
    {
        using var probe = WasapiSink.TryOpen(out string? error);
        if (probe is null) Skip = "sin dispositivo de reproducción: " + error;
    }
}

/// <summary>F6: la salida WASAPI abre el dispositivo predeterminado a 48 kHz mono, consume lo que le entrega el motor y se cierra limpia (siempre en silencio).</summary>
[SupportedOSPlatform("windows")]
public sealed class WasapiTests(ITestOutputHelper output)
{
    [WasapiFact]
    public void La_salida_consume_el_silencio_del_motor_y_se_cierra_sin_colgarse()
    {
        using var sink = WasapiSink.TryOpen(out string? error);
        Assert.True(sink is not null, error);
        // El motor de audio sobre un sumidero real, sin ningún emisor: 0,3 s virtuales de silencio.
        var engine = new AudioEngine(sink!);
        for (double t = 1e-4; t < 0.3 + 1e-9; t += 1e-4) engine.Advance(t, []);
        engine.Flush();
        // Justo tras entregar los 0,3 s todavía hay cola: la salida los consume a su ritmo, no al instante.
        Assert.True(sink!.Queued > 1000, $"la cola quedó en {sink.Queued} muestras tras entregar 14 400");
        Assert.True(SpinWait.SpinUntil(() => sink.Queued < 2000, TimeSpan.FromSeconds(5)), $"la cola no se vacía: {sink.Queued} muestras");
        output.WriteLine($"cola vaciada; razón de consumo {sink.Rate:0.00}, vacíos {sink.Underruns}");
    }

    [WasapiFact]
    public void La_razon_de_consumo_baja_con_la_cola_para_seguir_a_una_simulacion_lenta()
    {
        using var sink = WasapiSink.TryOpen(out string? error);
        Assert.True(sink is not null, error);
        // Un productor a la mitad del tiempo real (24 000 muestras de silencio por segundo de pared, en trozos de 10 ms): la razón converge hacia 0,5.
        var chunk = new float[240];
        var clock = System.Diagnostics.Stopwatch.StartNew();
        long sent = 0;
        while (clock.Elapsed < TimeSpan.FromSeconds(4))
        {
            long due = (long)(clock.Elapsed.TotalSeconds * AudioFormat.SampleRate * 0.5);
            while (sent + chunk.Length <= due)
            {
                sink!.Write(chunk);
                sent += chunk.Length;
            }

            Thread.Sleep(5);
        }

        output.WriteLine($"productor a ×0,5: razón {sink!.Rate:0.00}");
        Assert.InRange(sink.Rate, 0.3, 0.7);
    }

    [WasapiFact]
    public void Hallazgo_7_por_debajo_de_x0_25_el_audio_se_calla_y_a_x0_5_sigue_sonando()
    {
        foreach (var (speed, muted) in new[] { (0.1, true), (0.5, false) })
        {
            using var sink = WasapiSink.TryOpen(out string? error);
            Assert.True(sink is not null, error);
            var chunk = new float[240];
            var clock = System.Diagnostics.Stopwatch.StartNew();
            long sent = 0;
            while (clock.Elapsed < TimeSpan.FromSeconds(4))
            {
                long due = (long)(clock.Elapsed.TotalSeconds * AudioFormat.SampleRate * speed);
                while (sent + chunk.Length <= due)
                {
                    sink!.Write(chunk);
                    sent += chunk.Length;
                }

                Thread.Sleep(5);
            }

            output.WriteLine($"productor a ×{speed}: razón {sink!.Rate:0.00}, callado {sink.Muted}");
            Assert.Equal(muted, sink.Muted);
        }
    }
}

[SupportedOSPlatform("windows")]
public sealed class AudioInputPolicyTests
{
    [Theory]
    [InlineData(1.0, false, true)]
    [InlineData(0.5, false, false)]
    [InlineData(1.0, true, false)]
    [InlineData(0.0, false, false)]
    public void Hallazgo_6_el_microfono_del_PC_solo_se_ofrece_a_x1_y_sin_micro_emulado(double speed, bool micro, bool allowed) =>
        Assert.Equal(allowed, AudioInputPolicy.RealMicrophoneBlockedBecause(speed, micro) is null);
}
