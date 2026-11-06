using Unicomp.Core.Editor;
using Unicomp.Core.Simulation;

namespace Unicomp.Core.Tests;

/// <summary>Osciloscopio (D2): lectura de frecuencia, autoescala y CSV sobre ScopeBuffer.</summary>
public class ScopeTraceTests
{
    private const double Dt = 1e-4; // LiveSimulation.StepSeconds

    private static ScopeBuffer SineBuffer(double freqHz, double amplitude, double offset, int samples)
    {
        var buffer = new ScopeBuffer(2, samples);
        for (int i = 0; i < samples; i++)
        {
            buffer.Push([offset + amplitude * Math.Sin(2 * Math.PI * freqHz * i * Dt), 0]);
        }

        return buffer;
    }

    [Fact]
    public void Frecuencia_Seno_1kHz_Dentro_Del_5_Porciento()
    {
        var buffer = SineBuffer(1000, 2.5, 0, 2_000); // 200 ms → 200 ciclos
        double? hz = ScopeTrace.FrequencyHz(buffer, 0, Dt);
        Assert.NotNull(hz);
        Assert.InRange(hz.Value, 950, 1050);
    }

    [Fact]
    public void Frecuencia_Seno_250Hz_Con_Offset()
    {
        var buffer = SineBuffer(250, 1.0, 12, 4_000); // DC 12 V con ripple de 250 Hz
        double? hz = ScopeTrace.FrequencyHz(buffer, 0, Dt);
        Assert.NotNull(hz);
        Assert.InRange(hz.Value, 237.5, 262.5);
    }

    [Fact]
    public void Frecuencia_Senal_Plana_Es_Nula()
    {
        var buffer = SineBuffer(0, 0, 5, 1_000);
        Assert.Null(ScopeTrace.FrequencyHz(buffer, 0, Dt));
    }

    [Fact]
    public void Autoescala_Devuelve_Voltios_Bonitos()
    {
        Assert.Equal(1.0, ScopeTrace.VoltsPerDivision(0, 7.9));
        Assert.Equal(0.2, ScopeTrace.VoltsPerDivision(-0.7, 0.7));
        Assert.Equal(5.0, ScopeTrace.VoltsPerDivision(0, 39));
        var range = ScopeTrace.Range(SineBuffer(1000, 3, 0, 100), 0, 100);
        Assert.NotNull(range);
        Assert.InRange(range.Value.Min, -3, -2.8);
        Assert.InRange(range.Value.Max, 2.8, 3);
    }

    [Fact]
    public void Csv_Tiene_Tres_Columnas()
    {
        var buffer = new ScopeBuffer(2, 10);
        buffer.Push([1.5, -2.25]);
        buffer.Push([3.0, 0.5]);
        string csv = ScopeTrace.Csv(buffer, Dt);
        var lines = csv.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.TrimEnd('\r')).ToArray();
        Assert.Equal("t (s);Canal 1 (V);Canal 2 (V)", lines[0]);
        Assert.Equal("0;1.5;-2.25", lines[1]);
        Assert.Equal("0.0001;3;0.5", lines[2]);
    }
}
