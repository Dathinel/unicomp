using System.Diagnostics;
using Unicomp.Core.Simulation;

namespace Unicomp.Core.Tests;

/// <summary>Arreglos del motor que destapó la estación meteorológica: punto de operación, continuación cuando Newton no llega, óhmetro sin tope y onda de archivo con búsqueda binaria.</summary>
public class EstacionMotorTests
{
    [Fact]
    public void Punto_de_operacion_deja_el_condensador_cargado_y_la_bobina_con_su_corriente()
    {
        // 5 V − 1 kΩ − nodo 2 con 100 µF y 1 kΩ a masa; y 5 V − 100 Ω − 1 H a masa.
        var sim = new Simulator(4);
        sim.Add(new VoltageSource(1, 0, new Dc(5)));
        sim.Add(new Resistor(1, 2, 1000));
        var c = sim.Add(new Capacitor(2, 0, 100e-6));
        sim.Add(new Resistor(2, 0, 1000));
        sim.Add(new Resistor(1, 3, 100));
        var l = sim.Add(new Inductor(3, 0, 1));

        Assert.True(sim.OperatingPoint());
        Assert.Equal(0, sim.Time);
        Assert.Equal(2.5, sim.Voltage(2), 6);
        Assert.Equal(0, c.Current, 9);
        Assert.Equal(0.05, l.Current, 6);
        // El transitorio sigue desde ahí: nada se mueve.
        for (int i = 0; i < 10; i++) sim.Step(1e-3);
        Assert.Equal(2.5, sim.Voltage(2), 6);
        Assert.Equal(0.05, l.Current, 6);
    }

    [Fact]
    public void Sin_punto_de_operacion_el_transitorio_sigue_arrancando_de_cero()
    {
        var sim = new Simulator(3);
        sim.Add(new VoltageSource(1, 0, new Dc(5)));
        sim.Add(new Resistor(1, 2, 1000));
        sim.Add(new Capacitor(2, 0, 100e-6));
        sim.Step(1e-3);
        Assert.InRange(sim.Voltage(2), 0.01, 0.1);
    }

    [Fact]
    public void Punto_de_operacion_fija_el_estado_de_lo_que_conmuta_al_aceptar_el_paso()
    {
        // Relé con la bobina alimentada: en continua ya está atraído y su contacto cerrado enciende la carga.
        var sim = new Simulator(4);
        sim.Add(new VoltageSource(1, 0, new Dc(5)));
        var relay = sim.Add(new Relay(1, 0, 1, 2));
        sim.Add(new Resistor(2, 0, 100));
        Assert.True(sim.OperatingPoint());
        Assert.True(relay.Energized);
        Assert.Equal(5, sim.Voltage(2), 2);
    }

    [Fact]
    public void Un_paso_que_no_converge_conserva_la_solucion_anterior()
    {
        // 1 mA contra un diodo en inversa: la solución está a millones de voltios y Newton avanza 10 V por vuelta.
        var sim = new Simulator(2) { MaxSubdivisions = 0 };
        sim.Add(new CurrentSource(0, 1, new Dc(-1e-3)));
        sim.Add(new Diode(1, 0));
        sim.Step(1e-3);
        Assert.False(sim.Converged);
        // Antes quedaba el último iterado (cientos de voltios); ahora la tensión del paso anterior.
        Assert.Equal(0, sim.Voltage(1), 6);
    }

    [Fact]
    public void El_ohmetro_lee_10_megaohmios_aunque_haya_una_pieza_no_lineal()
    {
        var sim = new Simulator(4);
        sim.Add(new VoltageSource(1, 0, new Dc(5)));
        sim.Add(new Resistor(1, 2, 330));
        sim.Add(Diode.Led(2, 0, LedColor.Red));
        sim.Add(new Resistor(3, 0, 10e6));
        // Con 1 mA de prueba y el recorte de 10 V por vuelta no pasaba de 2 MΩ.
        Assert.InRange(sim.MeasureResistance(3, 0), 9.99e6, 10.01e6);
        // Un LED sin polarizar no conduce: el óhmetro ve solo la resistencia de al lado, no el diodo.
        Assert.True(sim.MeasureResistance(2, 0) > 1e9);
        Assert.Equal(330, sim.MeasureResistance(1, 2), 3);
    }

    [Fact]
    public void Onda_a_trozos_de_un_millon_de_puntos_se_consulta_sin_recorrerla()
    {
        var points = new (double Time, double Value)[1_000_000];
        for (int i = 0; i < points.Length; i++) points[i] = (i * 1e-6, i % 2);
        var wave = new Piecewise(points);
        var clock = Stopwatch.StartNew();
        double sum = 0;
        for (int i = 0; i < 100_000; i++) sum += wave.Value(0.9 + i * 1e-6 + 0.25e-6);
        // Recorrer desde el principio en cada consulta eran 1e11 comparaciones (minutos).
        Assert.True(clock.Elapsed.TotalSeconds < 2, $"tardó {clock.Elapsed.TotalSeconds:0.0} s");
        Assert.Equal(50_000, sum, 0);
    }

    [Theory]
    [InlineData(-1, 1)]
    [InlineData(0, 1)]
    [InlineData(0.5, 1.5)]
    [InlineData(1, 2)]
    [InlineData(1.5, 3.5)]
    [InlineData(2, 5)]
    [InlineData(2.5, 7)]
    [InlineData(3, 7)]
    [InlineData(9, 7)]
    public void Onda_a_trozos_interpola_y_un_tiempo_repetido_es_un_escalon(double t, double expected)
    {
        var wave = new Piecewise([(0, 1), (1, 2), (2, 5), (2, 7), (3, 7)]);
        Assert.Equal(expected, wave.Value(t), 9);
    }
}
