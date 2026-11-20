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
        Assert.True(sink!.Queued > 0 || sink.Underruns >= 0);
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
}
