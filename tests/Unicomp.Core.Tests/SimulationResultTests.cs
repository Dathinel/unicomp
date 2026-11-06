using Unicomp.Core.Simulation;

namespace Unicomp.Core.Tests;

/// <summary>El resultado de un paso del análisis: lleva el instante simulado y el simulador lo avanza paso a paso.</summary>
public class SimulationResultTests
{
    [Fact]
    public void El_resultado_lleva_el_instante()
    {
        var r = new SimulationResult(1.5);
        Assert.Equal(1.5, r.TimeSeconds);
        Assert.Equal(new SimulationResult(1.5), r);
        Assert.NotEqual(new SimulationResult(1.6), r);
    }

    [Fact]
    public void El_tiempo_del_simulador_es_la_suma_de_los_pasos()
    {
        var sim = new Simulator(2);
        sim.Add(new VoltageSource(1, 0, new Dc(5)));
        sim.Add(new Resistor(1, 0, 1000));
        for (int i = 0; i < 7; i++) sim.Step(2e-3);

        // 7 pasos de 2 ms = 14 ms simulados.
        Assert.Equal(14e-3, sim.Time, 15);
    }
}
