using Unicomp.Core.Avr;
using Xunit.Abstractions;

namespace Unicomp.Core.Tests.Avr;

/// <summary>
/// Los ejemplos de Arduino compilados con arduino-cli para el Uno y corridos en el ATmega328P propio. Sin simavr en el equipo, la traza
/// esperada sale de los registros y los tiempos calculados a mano (diseno-micros-fisica.md, «Resultado de F9»).
/// </summary>
public sealed class AvrSketchTests(ITestOutputHelper output)
{
    private const ulong Second = 16_000_000;

    public const string Blink = """
        void setup() { pinMode(LED_BUILTIN, OUTPUT); }
        void loop() {
          digitalWrite(LED_BUILTIN, HIGH);
          delay(1000);
          digitalWrite(LED_BUILTIN, LOW);
          delay(1000);
        }
        """;

    [AvrFact]
    public void Blink_cambia_D13_cada_segundo_con_el_retraso_de_delay()
    {
        var host = new TraceHost();
        var chip = host.Chip(AvrBench.Hex("Blink", Blink));
        var clock = System.Diagnostics.Stopwatch.StartNew();
        chip.Run(5 * Second + 1000);
        double wall = clock.Elapsed.TotalSeconds;
        output.WriteLine($"5 s simulados en {wall:0.000} s de pared: ×{5 / wall:0.0} del tiempo real, {chip.Core.Instructions / wall / 1e6:0.0} M instrucciones/s; eventos {chip.Core.EventRuns}, tramos {chip.Core.Slices}");
        // pinMode(OUTPUT) saca primero un nivel bajo; la traza que cuenta empieza en el primer HIGH.
        var edges = host.Edges(13).SkipWhile(e => !e.Level).ToList();
        Assert.Equal(0, chip.Core.IllegalCount);
        Assert.True(edges.Count >= 5, $"D13 cambió {edges.Count} veces");
        Assert.True(edges[0].Level);
        // init() del núcleo tarda unos µs; el primer flanco va antes de 1 ms.
        Assert.InRange(edges[0].Cycle, 1ul, Second / 1000);
        for (int i = 1; i < edges.Count; i++)
        {
            ulong gap = edges[i].Cycle - edges[i - 1].Cycle;
            Assert.Equal(i % 2 == 0, edges[i].Level);
            // delay(1000) vuelve cuando micros() (resolución 4 µs) ha contado 10⁶ µs: entre 1000,000 y 1000,020 ms.
            Assert.InRange(gap, Second, Second + Second / 50_000);
        }
    }
}
