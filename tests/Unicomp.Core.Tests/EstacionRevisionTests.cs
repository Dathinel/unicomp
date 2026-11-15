using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Editor;
using Unicomp.Core.Guides;
using Unicomp.Core.Simulation;
using Unicomp.Core.Sync;

namespace Unicomp.Core.Tests;

/// <summary>Arreglos de la revisión de la rama de simulación de la estación: cada prueba fallaba antes de su arreglo.</summary>
public class EstacionRevisionTests
{
    private static readonly ComponentCatalog Catalog = CatalogJson.ReadFile(Path.Combine(AppContext.BaseDirectory, "Datos", "estacion", "catalogo.json"));

    private static Circuit.Circuit Montaje(IEnumerable<(string Reference, string Id, double? Value)> piezas, params string[][] redes)
    {
        var c = new Circuit.Circuit();
        foreach (var (reference, id, value) in piezas) c.Components.Add(new ComponentInstance(reference, id, value));
        foreach (var red in redes)
            foreach (string p in red.Skip(1)) c.Connect(GuideStep.ParsePin(red[0]), GuideStep.ParsePin(p));
        return c;
    }

    // ---------- Motor ----------

    [Fact]
    public void El_punto_de_operacion_de_un_motor_es_su_regimen_y_no_el_rotor_bloqueado()
    {
        var sim = new Simulator(2);
        var source = sim.Add(new VoltageSource(1, 0, new Dc(5)));
        var motor = sim.Add(new DcMotor(1, 0));
        Assert.True(sim.OperatingPoint());
        // 5 V / (2 Ω + ke²/B = 10 Ω) = 417 mA; bloqueado serían 2,5 A.
        Assert.Equal(5.0 / 12, -source.Current, 1e-4);
        Assert.Equal(0.01 * motor.Current / 1e-5, motor.Speed, 1e-3);
        // La marcha sigue desde ahí sin moverse.
        for (int i = 0; i < 20; i++) sim.Step(1e-4);
        Assert.Equal(5.0 / 12, motor.Current, 1e-3);
    }

    [Fact]
    public void El_ohmetro_no_ve_el_consumo_ni_la_polarizacion_de_un_integrado_sin_alimentar()
    {
        // Divisor de 10 k + 10 k entre 5 V y masa con un LM358 de seguidor colgado: la resistencia de arriba lee 10 k.
        var c = Montaje(
            [("U3", "ESP32_DevKit_38P", null), ("U1", "LM358", null), ("RA", "Resistencia_10k", null), ("RB", "Resistencia_10k", null)],
            ["U3.5V", "U1.8", "RA.1"], ["U3.GND", "U1.4", "RB.2"], ["RA.2", "RB.1", "U1.3"], ["U1.1", "U1.2"]);
        var sim = CircuitAnalysis.Simulation(c, Catalog);
        Assert.Equal(10000, sim.Simulator.MeasureResistance(sim.Nodes.Node(new("RA", "1")), sim.Nodes.Node(new("RA", "2"))), 1.0);
        // Con el comparador tirando de su salida al parar, tampoco queda un camino a masa.
        var comparator = new Simulator(4);
        comparator.Add(new VoltageSource(1, 0, new Dc(5)));
        comparator.Add(new VoltageSource(2, 0, new Dc(1)));
        comparator.Add(new Comparator(1, 0, [(0, 2, 3)], quiescentAmps: 4.5e-4, biasAmps: 2.5e-8));
        comparator.Add(new Resistor(1, 3, 10000));
        for (int i = 0; i < 5; i++) comparator.Step(1e-4);
        Assert.True(comparator.Voltage(3) < 0.1);
        Assert.True(comparator.MeasureResistance(3, 0) > 1e8);
        Assert.True(comparator.MeasureResistance(1, 0) > 1e8);
    }

    [Fact]
    public void Una_fuente_de_2500_V_con_un_LED_converge()
    {
        var sim = new Simulator(3);
        sim.Add(new VoltageSource(1, 0, new Dc(2500)));
        sim.Add(new Resistor(1, 2, 100000));
        sim.Add(Diode.Led(2, 0, LedColor.Blue));
        sim.Step(1e-4);
        sim.Step(1e-4);
        Assert.True(sim.Converged);
        Assert.Equal(2500, sim.Voltage(1), 1e-6);
        Assert.InRange(sim.Voltage(2), 2.5, 4.5);
    }

    [Fact]
    public void Un_paso_que_no_converge_no_gasta_mas_vueltas_que_su_presupuesto()
    {
        // 1 mA contra un diodo en inversa: no hay solución; con el paso partido en 127 tramos eran decenas de miles de vueltas.
        var sim = new Simulator(2);
        sim.Add(new CurrentSource(0, 1, new Dc(-1e-3)));
        sim.Add(new Diode(1, 0));
        sim.Step(1e-3);
        Assert.False(sim.Converged);
        Assert.Equal(0, sim.Voltage(1), 6);
        Assert.InRange(sim.StepIterations, 1, sim.MaxStepIterations + 4000);
    }
}
