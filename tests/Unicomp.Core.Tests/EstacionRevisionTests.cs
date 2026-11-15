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

    // ---------- Comparador ----------

    /// <summary>LM393 a 3,3 V con pull-up de 10 k, V− = 1,500 V y V+ desde una fuente detrás de 1 MΩ.</summary>
    private static (Simulator Sim, VoltageSource Vs) ComparadorConFuenteDeUnMega()
    {
        var sim = new Simulator(6);
        sim.Add(new VoltageSource(1, 0, new Dc(3.3)));
        sim.Add(new VoltageSource(2, 0, new Dc(1.5)));
        var vs = sim.Add(new VoltageSource(3, 0, new Dc(0)));
        sim.Add(new Resistor(3, 4, 1e6));
        sim.Add(new Resistor(1, 5, 10000));
        sim.Add(new Comparator(1, 0, [(4, 2, 5)], vos: 0.002, ohmsOn: 40, responseSeconds: 1.3e-6, biasAmps: 2.5e-8, quiescentAmps: 4.5e-4));
        return (sim, vs);
    }

    [Fact]
    public void El_comparador_con_una_fuente_de_alta_impedancia_tiene_un_solo_umbral_y_no_oscila()
    {
        // Con la cola entera cambiando de entrada según la salida, de 1,448 a 1,498 V ningún estado era estable: 5 kHz con continua.
        var (sim, vs) = ComparadorConFuenteDeUnMega();
        bool? previous = null;
        int flips = 0;
        double threshold = 0;
        for (double v = 1.40; v < 1.5501; v += 0.005)
        {
            vs.Waveform = new Dc(v);
            for (int i = 0; i < 20; i++) sim.Step(1e-4);
            bool high = sim.Voltage(5) > 1.65;
            for (int i = 0; i < 20; i++)
            {
                sim.Step(1e-4);
                Assert.True(sim.Voltage(5) > 1.65 == high, $"oscila con {v:0.000} V");
            }
            if (previous is { } p && p != high) { flips++; threshold = v; }
            previous = high;
        }
        Assert.Equal(1, flips);
        // LM393_TI en ngspice (sin Vos): bajo hasta 1,475 V y alto desde 1,480 V; los 2 mV de Vos lo bajan a 1,472 V.
        Assert.InRange(threshold, 1.469, 1.481);
    }

    [Fact]
    public void La_salida_del_LM393_no_hunde_mas_que_su_corriente_de_sumidero()
    {
        // 100 Ω a 5 V contra los 40 Ω de la salida eran 35,7 mA; el LM393 hunde 16 mA.
        var c = Montaje(
            [("U3", "ESP32_DevKit_38P", null), ("U2", "LM393", null), ("RP", "Resistencia_100", null)],
            ["U3.5V", "U2.8", "RP.1"], ["U3.GND", "U2.4", "U2.3"], ["U3.3V3", "U2.2"], ["RP.2", "U2.1"]);
        using var live = new LiveSimulation(Catalog);
        live.Set(c);
        var snap = live.Advance(0.01);
        Assert.True(snap.Converged);
        Assert.Equal(0.016, snap.Current("RP"), 1e-4);
        Assert.Equal(5 - 1.6, snap.Voltage(new PinRef("U2", "1"))!.Value, 0.01);
    }

    [Fact]
    public void El_punto_de_operacion_del_comparador_junto_al_umbral_es_el_mismo_que_el_de_la_marcha()
    {
        foreach (double v in new[] { 1.45, 1.46, 1.49, 1.495 })
        {
            var (sim, vs) = ComparadorConFuenteDeUnMega();
            vs.Waveform = new Dc(v);
            Assert.True(sim.OperatingPoint());
            double op = sim.Voltage(5);
            for (int i = 0; i < 10; i++) sim.Step(1e-4);
            Assert.Equal(op, sim.Voltage(5), 1e-3);
            Assert.Equal(v < 1.47, op < 0.1);
        }
    }
}
