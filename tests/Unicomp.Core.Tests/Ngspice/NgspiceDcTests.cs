using Unicomp.Core.Simulation;

namespace Unicomp.Core.Tests.Ngspice;

/// <summary>
/// Los 13 circuitos de continua de docs/validacion-ngspice.md: el mismo deck corre en ngspice y en el motor propio,
/// y se comparan TODAS las tensiones de nodo y las corrientes de las fuentes de tensión (0,1 % o 1 µV / 1 nA).
/// Sin UNICOMP_NGSPICE se omiten.
/// </summary>
public class NgspiceDcTests
{
    private static void Compare(NgspiceBench.Circuit c, params (string Vector, Func<double> Unicomp)[] extras)
    {
        if (!NgspiceBench.Available) return;
        c.Sim.Step(1e-3);
        Assert.True(c.Sim.Converged, $"Unicomp no converge en un circuito en el que ngspice sí (it={c.Sim.LastIterations})");

        var refValues = NgspiceBench.OperatingPoint(c, extras.Select(e => e.Vector).ToArray());
        for (int n = 1; n < c.Nodes; n++)
        {
            Close(refValues[$"v({n})"], c.Sim.Voltage(n), $"v({n})");
        }

        foreach (var (name, element) in c.SourceProbes)
        {
            Close(refValues[$"i({name})"], element.Current, $"i({name})", 1e-9);
        }

        foreach (var (vector, probe) in extras)
        {
            Close(refValues[vector], probe(), vector, 1e-9);
        }
    }

    /// <summary>Criterio del documento: relativa 0,1 % o absoluta (1 µV tensión / 1 nA corriente).</summary>
    private static void Close(double expected, double actual, string name, double abs = 1e-6) =>
        Assert.True(Math.Abs(expected - actual) <= Math.Max(1e-3 * Math.Abs(expected), abs),
            $"{name}: ngspice={expected:0.#########} Unicomp={actual:0.#########} (Δ {Math.Abs(expected - actual):0.#########})");

    [Fact]
    public void Divisor_9_V_con_1k_y_2k()
    {
        var c = new NgspiceBench.Circuit(3);
        c.AddDc(1, 0, 9);
        c.AddResistor(1, 2, 1000);
        c.AddResistor(2, 0, 2000);
        Compare(c);
    }

    [Fact]
    public void Red_serie_paralelo_de_cinco_resistencias()
    {
        // Puerta en malla con un puente diagonal entre sus nodos medios: no se reduce de un vistazo.
        var c = new NgspiceBench.Circuit(4);
        c.AddDc(1, 0, 12);
        c.AddResistor(1, 2, 1000);
        c.AddResistor(1, 3, 2200);
        c.AddResistor(2, 3, 3300);
        c.AddResistor(2, 0, 4700);
        c.AddResistor(3, 0, 5600);
        Compare(c);
    }

    [Theory]
    [InlineData(1.0)]
    [InlineData(1.01)]
    public void Puente_de_Wheatstone(double desequilibrio)
    {
        // 5 V entre dos ramas de 1 kΩ; con 1 % más abajo en la derecha el nodo medio baja a 5·1,01/2,01 ≈ 2,512 V.
        var c = new NgspiceBench.Circuit(4);
        c.AddDc(1, 0, 5);
        c.AddResistor(1, 2, 1000);
        c.AddResistor(2, 0, 1000);
        c.AddResistor(1, 3, 1000);
        c.AddResistor(3, 0, 1000 * desequilibrio);
        c.AddAmmeter(2, 3);
        Compare(c);
    }

    [Fact]
    public void Dos_fuentes_en_superposicion()
    {
        // (6 + 3)/3 = 3 V en el nodo medio (resistencias iguales).
        var c = new NgspiceBench.Circuit(4);
        c.AddDc(1, 0, 6);
        c.AddDc(3, 0, 3);
        c.AddResistor(1, 2, 1000);
        c.AddResistor(3, 2, 1000);
        c.AddResistor(2, 0, 1000);
        Compare(c);
    }

    [Fact]
    public void Carga_de_alta_impedancia_frente_a_gmin()
    {
        // 1 GΩ de carga: del mismo orden que la conductancia Gmin, en los dos motores por igual.
        var c = new NgspiceBench.Circuit(3);
        c.AddDc(1, 0, 5);
        c.AddResistor(1, 2, 1);
        c.AddResistor(2, 0, 1e9);
        Compare(c);
    }

    [Fact]
    public void Diodo_5_V_1k()
    {
        var c = new NgspiceBench.Circuit(3);
        c.AddDc(1, 0, 5);
        c.AddResistor(1, 2, 1000);
        var d = c.AddDiode(2, 0);
        Compare(c, ("@d1[id]", () => d.Current));
    }

    // El blanco NO se compara: con IS ≈ 3e-29 el modelo D de ngspice cae en un punto fijo espurio (da ~0 o ~3,07 V
    // según el IS, cuando la solución de Shockley es ≈3,13 V a 5,8 mA). Es una limitación de ngspice, documentada en
    // validacion-ngspice.md: el blanco queda cubierto por la prueba analítica de SemiconductorsTests.
    [Theory]
    [InlineData(LedColor.Red)]
    [InlineData(LedColor.Yellow)]
    [InlineData(LedColor.Green)]
    [InlineData(LedColor.Blue)]
    public void Cada_LED_5_V_330(LedColor color)
    {
        var c = new NgspiceBench.Circuit(3);
        c.AddDc(1, 0, 5);
        c.AddResistor(1, 2, 330);
        var led = c.AddLed(2, 0, color);
        Compare(c, ("@d1[id]", () => led.Current));
    }

    [Theory]
    [InlineData(10)] // por encima de Vz: fija el nodo en ≈5,1 V
    [InlineData(4)]  // por debajo: no conduce, el nodo sigue a la fuente
    public void Zener_en_inversa(double source)
    {
        var c = new NgspiceBench.Circuit(3);
        c.AddDc(1, 0, source);
        c.AddResistor(1, 2, 1000);
        c.AddZener(2, 0, 5.1);
        Compare(c);
    }

    [Theory]
    [InlineData(100e3, true)]  // activa: Ic ≈ β·Ib
    [InlineData(10e3, false)]  // saturación: Vce pequeño
    public void Bjt_npn_emisor_comun(double baseOhms, bool _)
    {
        var c = new NgspiceBench.Circuit(4);
        c.AddDc(3, 0, 5);
        c.AddResistor(3, 2, baseOhms);
        c.AddResistor(3, 1, 500);
        var q = c.AddBjt(1, 2, 0, pnp: false);
        Compare(c, ("@q1[ic]", () => q.Current), ("@q1[ib]", () => q.BaseCurrent));
    }

    [Fact]
    public void Bjt_pnp_con_polaridad_invertida()
    {
        var c = new NgspiceBench.Circuit(4);
        c.AddDc(0, 3, 5);
        c.AddResistor(3, 2, 100e3);
        c.AddResistor(3, 1, 500);
        var q = c.AddBjt(1, 2, 0, pnp: true);
        Compare(c, ("@q1[ic]", () => q.Current), ("@q1[ib]", () => q.BaseCurrent));
    }

    [Theory]
    [InlineData(1, 5, 1000)]   // puerta bajo el umbral: abierto
    [InlineData(5, 5, 1000)]   // sobre el umbral con carga grande: zona lineal
    [InlineData(5, 10, 10)]    // corriente alta con vds grande: saturación
    public void Mosfet_canal_n(double gate, double drain, double drainOhms)
    {
        var c = new NgspiceBench.Circuit(4);
        c.AddDc(1, 0, gate);
        c.AddDc(3, 0, drain);
        c.AddResistor(3, 2, drainOhms);
        var m = c.AddMosfet(2, 1, 0, pChannel: false);
        Compare(c, ("@m1[id]", () => m.Current));
    }

    [Theory]
    [InlineData(4, false)]   // puerta arriba: abierto
    [InlineData(0, true)]    // puerta abajo: conduce
    public void Mosfet_canal_p(double gate, bool _)
    {
        var c = new NgspiceBench.Circuit(4);
        c.AddDc(1, 0, gate);
        c.AddDc(3, 0, 5);
        c.AddResistor(3, 2, 1000);
        var m = c.AddMosfet(3, 1, 2, pChannel: true);
        Compare(c, ("@m1[id]", () => m.Current));
    }

    [Theory]
    [InlineData(0.25)]
    [InlineData(0.5)]
    [InlineData(0.75)]
    public void Potenciometro_como_dos_resistencias(double position)
    {
        // Cursor sin carga entre A (5 V) y B: V(W) = 5·(1−posición).
        var c = new NgspiceBench.Circuit(3);
        c.AddDc(1, 0, 5);
        c.AddPotentiometer(1, 2, 0, 10e3, position);
        Compare(c);
    }
}
