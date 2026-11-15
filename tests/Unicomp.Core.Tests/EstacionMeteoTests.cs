using System.Diagnostics;
using System.Globalization;
using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Editor;
using Unicomp.Core.Guides;
using Unicomp.Core.Simulation;
using Unicomp.Core.Sync;
using Xunit.Abstractions;

namespace Unicomp.Core.Tests;

/// <summary>
/// Prueba de fuego: la estación meteorológica de Sensores (NTC + LM358, LDR + seguidor, KY-024 con 49E y comparador, monitor de
/// 3V3) armada con piezas del catálogo exportado (extracto en Datos/estacion/catalogo.json) y comparada con ngspice y Proteus
/// (simulacion/proteus/ESPERADO.md y PROTEUS.md del proyecto). La tolerancia es ±2 mV. Lo que hoy no llega va con Skip y su
/// motivo medido; <see cref="Tabla_esperado_frente_a_Unicomp"/> vuelca todas las cifras a la salida de la prueba.
/// </summary>
public class EstacionMeteoTests(ITestOutputHelper output)
{
    private const double Tol = 0.002;
    private const double Reposo = 0.05;
    private static readonly string Datos = Path.Combine(AppContext.BaseDirectory, "Datos", "estacion");
    internal static readonly ComponentCatalog Catalog = CatalogJson.ReadFile(Path.Combine(Datos, "catalogo.json"));

    /// <summary>El catálogo no trae LM393 ni comparador: Discreto es su esquema interno con BC557/BC547 (par PNP, espejo y salida
    /// de colector abierto, betas del macromodelo de TI); Lm358 es el 358 en lazo abierto más un BC547 que hace el colector abierto.</summary>
    public enum Comparador { Ninguno, Discreto, Lm358 }

    public static TheoryData<double, double, double, double> Temperatura => new()
    {
        // NTC (Ω), NIN, OUTA y GPIO32 de ngspice (ESPERADO.md)
        { 20170, 0.7172, 0.3082, 0.2055 },
        { 12540, 1.0192, 0.8166, 0.5444 },
        { 5301, 1.6954, 1.9548, 1.3032 },
        { 2486, 2.2855, 2.9483, 1.9656 },
    };

    public static TheoryData<double, double, double, double> Luz => new()
    {
        // LDR (Ω), LNOD, OUTB, GPIO33 de ngspice
        { 15000, 0.7526, 0.7546, 0.5030 },
        { 946.4, 2.3658, 2.3678, 1.5785 },
        { 237.7, 2.6524, 2.6544, 1.7696 },
        { 59.72, 2.7356, 2.7376, 1.8251 },
    };

    internal static Circuit.Circuit Estacion(double ntc = 12540, double ldr = 15000, Comparador comparador = Comparador.Discreto)
    {
        var c = new Circuit.Circuit();
        void Pieza(string reference, string id, double? value = null, double? position = null) =>
            c.Components.Add(new ComponentInstance(reference, id, value, Position: position));
        void R(string reference, double ohms) => Pieza(reference, "Resistencia_10k", ohms);
        void Red(params string[] pins) { foreach (string p in pins.Skip(1)) c.Connect(GuideStep.ParsePin(pins[0]), GuideStep.ParsePin(p)); }

        // El ESP32 hace de fuente de 5 V y 3V3 (D-003) y recibe los GPIO; U1 es el LM358 con sus dos mitades.
        Pieza("U3", "ESP32_DevKit_38P");
        Pieza("U1", "LM358");
        Pieza("NTC1", "Termistor_NTC_MF52", ntc);
        Pieza("LDR1", "LDR_GL5516", ldr);
        R("RT1", 5600); R("RT2", 30000); R("RT3", 20000); R("RT4", 8200);
        R("RD1", 10000); R("RD2", 20000); R("RD3", 10000); R("RD4", 20000);
        R("RL1", 4700); R("RL2", 910); R("RM1", 10000); R("RM2", 10000);
        Pieza("CF1", "Ceramico_100nF"); Pieza("CF2", "Ceramico_100nF"); Pieza("CD1", "Ceramico_100nF");
        // KY-024: el 49E es una fuente (1,65 V sin imán; las pruebas de pulsos le cambian la onda), R150 y RAO, trimmer de 100k
        // con el cursor a 51,44k de 3V3, RH1, pull-up y LED.
        Pieza("HALL", "Bateria_9V_clip", 1.65);
        R("R150", 150); R("RAO", 1000); R("RH1", 1e6); R("RPU", 10000); R("RLED", 1000);
        Pieza("RV1", "Trimmer_3296", 100000, 0.51442168682681964);
        Pieza("LED2", "LED_3mm_Rojo");

        Red("U3.5V", "U1.8", "CD1.1");
        Red("U3.3V3", "NTC1.1", "RT2.1", "RL2.1", "RM1.1", "RAO.1", "RV1.1", "RPU.1", "RLED.1");
        Red("U3.GND", "HALL.GND", "RT1.2", "RT3.2", "RD2.2", "RD4.2", "CF1.2", "CF2.2", "CD1.2", "RL1.2", "RM2.2", "RV1.3", "U1.4");
        Red("U1.3", "NTC1.2", "RT1.1");
        Red("U1.2", "RT2.2", "RT3.1", "RT4.1");
        Red("U1.1", "RT4.2", "RD1.1");
        Red("U3.G32", "RD1.2", "RD2.1", "CF1.1");
        Red("RL2.2", "LDR1.1");
        Red("U1.5", "LDR1.2", "RL1.1");
        Red("U1.7", "U1.6", "RD3.1");
        Red("U3.G33", "RD3.2", "RD4.1", "CF2.1");
        Red("U3.G35", "RM1.2", "RM2.1");
        Red("HALL.VCC", "R150.1");
        Red("U3.G34", "R150.2", "RAO.2");
        Red("RV1.2", "RH1.2");
        Red("U3.G27", "RPU.2", "LED2.K", "RH1.1");
        Red("RLED.2", "LED2.A");

        if (comparador == Comparador.Discreto)
        {
            // Q1/Q2 par PNP (IN+ = cursor, IN− = AO) con cola de ~100 µA, Q4/Q3 espejo, Q5 colector abierto en DO.
            R("RTAIL", 8200);
            Pieza("Q1", "Transistor_PNP_BC557", 2000); Pieza("Q2", "Transistor_PNP_BC557", 2000);
            Pieza("Q3", "Transistor_BC547", 1000); Pieza("Q4", "Transistor_BC547", 1000); Pieza("Q5", "Transistor_BC547", 20000);
            Red("U3.3V3", "RTAIL.1");
            Red("RTAIL.2", "Q1.E", "Q2.E");
            Red("RV1.2", "Q1.B");
            Red("U3.G34", "Q2.B");
            Red("Q2.C", "Q4.C", "Q4.B", "Q3.B");
            Red("Q1.C", "Q3.C", "Q5.B");
            Red("U3.G27", "Q5.C");
            Red("U3.GND", "Q3.E", "Q4.E", "Q5.E");
        }
        else if (comparador == Comparador.Lm358)
        {
            // 358 a 5 V en lazo abierto (+ = AO, − = cursor): alto con AO por encima → el BC547 tira de DO a masa, como el 393.
            Pieza("U2", "LM358"); R("RB", 10000); Pieza("Q5", "Transistor_BC547");
            Red("U3.5V", "U2.8");
            Red("U3.GND", "U2.4", "U2.5", "Q5.E");
            Red("U2.6", "U2.7");
            Red("U3.G34", "U2.3");
            Red("RV1.2", "U2.2");
            Red("U2.1", "RB.1");
            Red("RB.2", "Q5.B");
            Red("U3.G27", "Q5.C");
        }
        return c;
    }

    /// <summary>Punto de reposo como lo ve la app: LiveSimulation desde cero con su paso de fábrica, sin .op.</summary>
    private static Func<string, double> EnReposo(Circuit.Circuit circuit, double seconds = Reposo)
    {
        using var live = new LiveSimulation(Catalog);
        live.Set(circuit);
        // El arranque desde cero no converge en un paso (ver El_LM358_de_seguidor_converge_en_todos_los_pasos_del_arranque): se exige solo el tramo final.
        live.Advance(seconds);
        var snap = live.Advance(0.01);
        Assert.True(snap.Converged);
        return pin => snap.Voltage(GuideStep.ParsePin(pin))!.Value;
    }

    // ---------- a. Temperatura ----------

    /// <summary>GPIO32 con op-amp ideal: NIN·(1 + RT4/RT2 + RT4/RT3) − 3,3·RT4/RT2, por los 2/3 del divisor.</summary>
    private static double Gpio32Ideal(double ntc) => (3.3 * 5600 / (ntc + 5600) * (1 + 8200.0 / 30000 + 8200.0 / 20000) - 3.3 * 8200 / 30000) * 2 / 3;

    [Theory]
    [MemberData(nameof(Temperatura))]
    public void Temperatura_el_divisor_del_NTC_cae_en_NIN_y_la_cadena_sigue_al_op_amp_ideal(double ntc, double nin, double outA, double gpio32)
    {
        var v = EnReposo(Estacion(ntc: ntc));
        Assert.Equal(nin, v("U1.3"), Tol);
        // Unicomp no tiene Vos ni corrientes de entrada: da la cuenta ideal a 0,1 mV, no la de ngspice.
        Assert.Equal(Gpio32Ideal(ntc), v("U3.G32"), 1e-4);
        _ = (outA, gpio32);
    }

    [Theory(Skip = "PENDIENTE: OpAmp sin tensión de offset ni corriente de entrada (Behaviors.cs OpAmpGm). El LM358 de ngspice/Proteus lleva Vos = 1,94 mV por 1,683 de ganancia: OUTA sale 3,1 a 3,7 mV bajo y GPIO32 2,08 / 2,49 / 2,10 / 2,20 mV bajo, fuera de ±2 mV en los cuatro puntos.")]
    [MemberData(nameof(Temperatura))]
    public void Temperatura_GPIO32_y_OUTA_como_ngspice_a_2_mV(double ntc, double nin, double outA, double gpio32)
    {
        var v = EnReposo(Estacion(ntc: ntc));
        Assert.Equal(outA, v("U1.1"), Tol);
        Assert.Equal(gpio32, v("U3.G32"), Tol);
        _ = nin;
    }

    // ---------- b. Luz ----------

    [Theory]
    [MemberData(nameof(Luz))]
    public void Luz_GPIO33_como_ngspice_a_2_mV_con_luz(double ldr, double lnod, double outB, double gpio33)
    {
        var v = EnReposo(Estacion(ldr: ldr));
        Assert.Equal(lnod, v("U1.5"), Tol);
        // Pasa con 0,6 mV de margen: el error es de −1,31 a −1,43 mV, el Vos que falta (2 mV) por los 2/3 del divisor.
        Assert.Equal(gpio33, v("U3.G33"), Tol);
        _ = outB;
    }

    [Theory(Skip = "PENDIENTE: sin Vos, OUTB = LNOD y queda 2,04 a 2,20 mV bajo ngspice (LNOD + 2 mV), fuera de ±2 mV por décimas.")]
    [MemberData(nameof(Luz))]
    public void Luz_OUTB_como_ngspice_a_2_mV(double ldr, double lnod, double outB, double gpio33)
    {
        Assert.Equal(outB, EnReposo(Estacion(ldr: ldr))("U1.7"), Tol);
        _ = (lnod, gpio33);
    }

    [Fact(Skip = "PENDIENTE: el suelo de salida del LM358 es un recorte fijo dropLo = 10 mV (Behaviors.cs OpAmpFor/OpAmpOut). Con LDR = 1 MΩ Unicomp da OUTB = 15,4 mV y GPIO33 = 10,3 mV; ngspice y Proteus dan 31,0 y 20,7 mV (−15,6 y −10,4 mV). En el macromodelo no es un suelo fijo: OUTB = 21,0 mV con 0 V de entrada y 56,9 mV con 50 mV.")]
    public void Luz_en_oscuridad_el_seguidor_no_baja_de_31_mV()
    {
        var v = EnReposo(Estacion(ldr: 1e6));
        Assert.Equal(0.0310, v("U1.7"), Tol);
        Assert.Equal(0.0207, v("U3.G33"), Tol);
    }

    [Fact(Skip = "PENDIENTE: la saturación alta es VCC − 1,5 V fija (hoja de datos); el macromodelo de National que usan ngspice y Proteus llega a 3,988 V con la carga de 30k. Unicomp da 3,494 V (−0,49 V).")]
    public void El_seguidor_satura_arriba_como_el_macromodelo()
    {
        // LDR en corto: LNOD = 3,3·4,7k/(4,7k+910) = 2,765 V, dentro del rango; se fuerza la saturación quitando RL2.
        var c = Estacion(ldr: 1e-3);
        c.Remove("RL2");
        c.Connect(new("U3", "5V"), new("LDR1", "1"));
        Assert.Equal(3.988, EnReposo(c)("U1.7"), Tol);
    }

    // ---------- d. Monitor de 3V3 ----------

    [Fact]
    public void Monitor_de_3V3_a_la_mitad_en_GPIO35()
    {
        Assert.Equal(1.650, EnReposo(Estacion())("U3.G35"), Tol);
    }

    // ---------- c. KY-024 ----------

    [Fact(Skip = "PENDIENTE: el catálogo no tiene KY-024, 49E ni LM393, y ModuleBehaviors no tiene comparador ni salida de colector abierto (Behaviors.cs, switch de Create). Las pruebas Ky024_* usan un 393 discreto con BC557/BC547 como sustituto.")]
    public void Ky024_con_las_piezas_del_catalogo()
    {
        Assert.NotNull(Catalog.Find("KY-024"));
        Assert.NotNull(Catalog.Find("LM393"));
    }

    [Fact]
    public void Ky024_en_reposo_AO_cursor_y_DO_bajo_con_el_393_discreto()
    {
        var v = EnReposo(Estacion());
        Assert.Equal(1.865, v("U3.G34"), Tol);
        Assert.Equal(1.566, v("RV1.2"), Tol);
        // DO en bajo con el LED encendido: 0,076 V en ngspice y 0,071 V en Proteus; aquí lo fija el BC547 del sustituto.
        Assert.InRange(v("U3.G27"), 0.065, 0.080);
    }

    private sealed record Pulsos(double Hz, double AnchoMs, int Bajadas, int Subidas, double DoAlto, double DoBajo, double AoMin, double WipBajo, double WipAlto,
        int SinConverger, double MicrosPorPaso, double Iteraciones, double? ScopeHz);

    private static (double Time, double Value)[] Onda(string archivo, double desde) =>
        File.ReadLines(Path.Combine(Datos, archivo)).Where(l => l.Length > 0)
            .Select(l => l.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .Select(p => (desde + double.Parse(p[0], CultureInfo.InvariantCulture), double.Parse(p[1], CultureInfo.InvariantCulture))).ToArray();

    /// <summary>Reposo con el 49E en su primer valor y luego la onda; se mide solo desde que empieza. DO y AO se graban en un
    /// ScopeBuffer como hace LiveSimulation y la frecuencia se lee también con ScopeTrace.</summary>
    private static Pulsos Transitorio((double Time, double Value)[] onda, double dt, Comparador comparador)
    {
        var sim = CircuitAnalysis.Simulation(Estacion(comparador: comparador), Catalog);
        // shortcut: la onda entra cambiando a mano la Waveform de la fuente ya montada; el Circuit y el catálogo no tienen generador de señal.
        ((VoltageSource)sim.Elements["HALL"]).Waveform = new Piecewise(onda);
        int ao = sim.Nodes.Node(new("U3", "G34")), wip = sim.Nodes.Node(new("RV1", "2")), dout = sim.Nodes.Node(new("U3", "G27"));
        double start = onda[0].Time, end = onda[^1].Time;
        var s = sim.Simulator;
        var scope = new ScopeBuffer(2, 20_000);
        var rises = new List<double>();
        var falls = new List<double>();
        double doHi = double.MinValue, doLo = double.MaxValue, aoMin = double.MaxValue, wipLo = double.NaN, wipHi = double.NaN;
        bool high = false;
        int failed = 0;
        long iterations = 0, steps = 0, ticks = 0;
        while (s.Time < end)
        {
            long t0 = Stopwatch.GetTimestamp();
            s.Step(dt);
            if (s.Time < start) continue;
            ticks += Stopwatch.GetTimestamp() - t0; steps++; iterations += s.LastIterations;
            if (!s.Converged) failed++;
            double d = s.Voltage(dout);
            scope.Push([d, s.Voltage(ao)]);
            doHi = Math.Max(doHi, d); doLo = Math.Min(doLo, d); aoMin = Math.Min(aoMin, s.Voltage(ao));
            if (!high && d > 1.65) { high = true; rises.Add(s.Time); }
            else if (high && d < 1.65) { high = false; falls.Add(s.Time); }
            if (d > 3.0) wipHi = s.Voltage(wip); else if (d < 0.3) wipLo = s.Voltage(wip);
        }
        double hz = falls.Count > 1 ? (falls.Count - 1) / (falls[^1] - falls[0]) : double.NaN;
        double width = rises.Count > 0 && falls.Count > 0 ? rises.Zip(falls, (r, f) => f - r).Average() * 1000 : double.NaN;
        return new Pulsos(hz, width, falls.Count, rises.Count, doHi, doLo, aoMin, wipLo, wipHi, failed,
            ticks * 1e6 / Stopwatch.Frequency / Math.Max(steps, 1), (double)iterations / Math.Max(steps, 1), ScopeTrace.FrequencyHz(scope, 0, dt));
    }

    [Theory]
    [InlineData("hall_20kmh.txt", 15.16, 5.41)]
    [InlineData("hall_150kmh.txt", 113.7, 0.72)]
    public void Ky024_pulsos_con_el_paso_de_fabrica_de_la_simulacion_en_vivo(string archivo, double hz, double anchoMs)
    {
        var p = Transitorio(Onda(archivo, Reposo), LiveSimulation.StepSeconds, Comparador.Discreto);
        Assert.Equal(4, p.Bajadas);
        Assert.Equal(hz, p.Hz, hz * 0.002);
        // Con 100 µs de paso el ancho solo se resuelve a un paso: 0,72 ms se lee 0,70 (−3 %) y 5,41 se lee 5,40.
        Assert.Equal(anchoMs, p.AnchoMs, LiveSimulation.StepSeconds * 1000);
        Assert.Equal(3.284, p.DoAlto, Tol);
        Assert.InRange(p.WipAlto - p.WipBajo, 0.075, 0.078);
        // ScopeTrace mide la frecuencia sobre el búfer entero; no mide ancho de pulso ni ciclo de trabajo.
        Assert.Equal(hz, p.ScopeHz!.Value, hz * 0.002);
    }

    [Theory(Skip = "PENDIENTE: con paso de 10 µs el 393 discreto (regenerativo y sin capacidades: Bjt no tiene Cje/Cjc) no converge al conmutar (7 pasos a 20 km/h, 24 a 150) y el paso sin converger se acepta igual (Simulator.cs:129-131). 150 km/h: DO llega a 8,29 V en un circuito de 3,3 V, f = 114,46 Hz (+0,67 %), ancho 0,77 ms y 6,5 ms de reloj por paso; 20 km/h: pico de 3,45 V, f y ancho bien (15,155 Hz, 5,42 ms).")]
    [InlineData("hall_20kmh.txt", 15.16, 5.41)]
    [InlineData("hall_150kmh.txt", 113.7, 0.72)]
    public void Ky024_pulsos_con_paso_de_10_microsegundos_sin_picos_ni_pasos_sin_converger(string archivo, double hz, double anchoMs)
    {
        var p = Transitorio(Onda(archivo, Reposo), 1e-5, Comparador.Discreto);
        Assert.Equal(0, p.SinConverger);
        Assert.Equal(4, p.Bajadas);
        Assert.Equal(hz, p.Hz, hz * 0.002);
        Assert.Equal(anchoMs, p.AnchoMs, 0.02);
        Assert.InRange(p.DoAlto, 3.27, 3.37);
    }

    [Fact(Skip = "PENDIENTE: a 20 km/h con el paso de fábrica 5 pasos no convergen en los flancos (ninguno a 150 km/h); los valores salen bien, pero la instantánea queda marcada como no convergida.")]
    public void Ky024_a_20_kmh_convergen_todos_los_pasos_con_el_paso_de_fabrica()
    {
        Assert.Equal(0, Transitorio(Onda("hall_20kmh.txt", Reposo), LiveSimulation.StepSeconds, Comparador.Discreto).SinConverger);
    }

    [Fact]
    public void Ky024_histeresis_con_RH1_medida_con_un_triangulo_lento()
    {
        var (disparo, retorno) = Umbrales(Comparador.Discreto);
        // La histéresis externa por resistencia sale bien: 1,5691 y 1,6442 V, 75,2 mV (ngspice 75, Proteus 78).
        Assert.Equal(1.569, disparo, Tol);
        Assert.Equal(1.644, retorno, Tol);
        Assert.InRange(retorno - disparo, 0.075, 0.078);
    }

    /// <summary>AO en el instante en que DO sube (disparo) y en el que vuelve a bajar (retorno) con HALL 1,65 → 1,0 → 1,65 V en 40 ms.</summary>
    private static (double Disparo, double Retorno) Umbrales(Comparador comparador)
    {
        var sim = CircuitAnalysis.Simulation(Estacion(comparador: comparador), Catalog);
        ((VoltageSource)sim.Elements["HALL"]).Waveform = new Piecewise([(Reposo, 1.65), (Reposo + 0.02, 1.0), (Reposo + 0.04, 1.65)]);
        int ao = sim.Nodes.Node(new("U3", "G34")), dout = sim.Nodes.Node(new("U3", "G27"));
        double disparo = double.NaN, retorno = double.NaN;
        bool high = false;
        while (sim.Simulator.Time < Reposo + 0.045)
        {
            sim.Simulator.Step(1e-5);
            if (sim.Simulator.Time < Reposo) continue;
            double d = sim.Simulator.Voltage(dout);
            if (!high && d > 1.65) { high = true; disparo = sim.Simulator.Voltage(ao); }
            else if (high && d < 1.65) { high = false; retorno = sim.Simulator.Voltage(ao); }
        }
        return (disparo, retorno);
    }

    [Theory(Skip = "PENDIENTE: el LM358 en lazo abierto no sirve de comparador: el nodo de ganancia se va a ±40 V (gm·Vsat·R, Behaviors.cs OpAmp.CreateParts) y tarda unos 10 ms (0,65·τ, τ = 15,9 ms del polo de 10 Hz) en volver a cruzar el riel. DO no conmuta ni una vez a 20 ni a 150 km/h (0 flancos de 4) y con el triángulo de 40 ms dispara en 1,335 V y vuelve en 1,829 V (histéresis aparente 494 mV en vez de 75).")]
    [InlineData("hall_20kmh.txt", 15.16, 5.41)]
    [InlineData("hall_150kmh.txt", 113.7, 0.72)]
    public void Ky024_pulsos_con_el_LM358_de_comparador(string archivo, double hz, double anchoMs)
    {
        var p = Transitorio(Onda(archivo, Reposo), 1e-5, Comparador.Lm358);
        Assert.Equal(4, p.Bajadas);
        Assert.Equal(hz, p.Hz, hz * 0.002);
        Assert.Equal(anchoMs, p.AnchoMs, 0.05);
    }

    // ---------- Estímulo en caliente, micro y avisos ----------

    [Fact]
    public void El_motor_admite_cambiar_la_resistencia_del_NTC_en_caliente_pero_LiveSimulation_no_lo_ofrece()
    {
        var sim = CircuitAnalysis.Simulation(Estacion(ntc: 20170), Catalog);
        int g32 = sim.Nodes.Node(new("U3", "G32"));
        for (int i = 0; i < 500; i++) sim.Simulator.Step(LiveSimulation.StepSeconds);
        Assert.Equal(Gpio32Ideal(20170), sim.Simulator.Voltage(g32), 1e-4);
        // Resistor.Ohms tiene setter con Invalidate(): 10 °C → 40 °C sin rearmar ni volver a t = 0.
        ((Resistor)sim.Elements["NTC1"]).Ohms = 5301;
        for (int i = 0; i < 500; i++) sim.Simulator.Step(LiveSimulation.StepSeconds);
        Assert.Equal(Gpio32Ideal(5301), sim.Simulator.Voltage(g32), 1e-4);
        Assert.InRange(sim.Simulator.Time, 0.0999, 0.1001);
    }

    [Fact]
    public void Un_GPIO_del_ESP32_es_un_nodo_al_aire_sin_impedancia_de_entrada_ni_ADC()
    {
        // El micro no aporta elemento (CircuitAnalysis.cs:141): sus GPIO solo dan nombre a la red; GPIO36 sin cablear queda a 0 V.
        var sim = CircuitAnalysis.Simulation(Estacion(), Catalog);
        Assert.False(sim.Elements.ContainsKey("U3"));
        for (int i = 0; i < 100; i++) sim.Simulator.Step(LiveSimulation.StepSeconds);
        Assert.Equal(0, sim.Simulator.Voltage(sim.Nodes.Node(new("U3", "G36"))), 1e-9);
    }

    [Fact(Skip = "PENDIENTE: con cualquier pieza no lineal en el circuito el óhmetro no pasa de 2 MΩ: la corriente de prueba es 1 mA (Simulator.cs:144) y Newton recorta 10 V por vuelta con 200 vueltas de tope (Simulator.cs:232-243). Un GPIO al aire, 4,7 MΩ y 10 MΩ leen 2,00 MΩ; en un circuito lineal lee bien.")]
    public void El_ohmetro_lee_un_GPIO_al_aire_como_abierto()
    {
        var sim = CircuitAnalysis.Simulation(Estacion(), Catalog);
        Assert.True(sim.Simulator.MeasureResistance(sim.Nodes.Node(new("U3", "G36")), 0) > 1e9);
    }

    [Fact(Skip = "PENDIENTE: al pasar de la rampa (slew) a la zona lineal, OpAmpGm salta en Newton de una saturación a la otra sin pisar la lineal (Behaviors.cs:565-570) y el paso agota las 100 vueltas. Con las subdivisiones de fábrica falla 1 paso del arranque (t = 0,4 ms) y luego se asienta; con MaxSubdivisions = 0 no se asienta nunca (la salida oscila entre 0,47 y 0,74 V para 0,7526 V).")]
    public void El_LM358_de_seguidor_converge_en_todos_los_pasos_del_arranque()
    {
        var s = new Simulator(4);
        s.Add(new VoltageSource(1, 0, new Dc(5)));
        s.Add(new VoltageSource(2, 0, new Dc(0.7526)));
        s.Add(new OpAmp(2, 3, 3, 0, 0, 0, 1, 0));
        s.Add(new Resistor(3, 0, 30000));
        int failed = 0;
        for (int i = 0; i < 100; i++) { s.Step(LiveSimulation.StepSeconds); if (!s.Converged) failed++; }
        Assert.Equal(0, failed);
        Assert.Equal(0.7526, s.Voltage(3), 1e-4);
    }

    [Fact(Skip = "PENDIENTE: los tres GND del ESP32_DevKit_38P no están unidos por dentro (el catálogo no trae bonds): cablear la masa a GND_2 o GND_3 deja el circuito sin referencia. Falta bonds [GND, GND_2, GND_3] en build/electrico.json.")]
    public void Los_tres_GND_del_ESP32_son_el_mismo_nodo()
    {
        var nodes = CircuitAnalysis.Nodes(Estacion(), Catalog);
        Assert.Equal(nodes.Node(new("U3", "GND")), nodes.Node(new("U3", "GND_2")));
        Assert.Equal(nodes.Node(new("U3", "GND")), nodes.Node(new("U3", "GND_3")));
    }

    [Fact]
    public void Cinco_voltios_directos_a_un_GPIO_dan_aviso_de_sobretension()
    {
        var c = Estacion();
        c.Connect(new("U3", "5V"), new("U3", "G36"));
        Assert.Contains(CircuitAnalysis.Warnings(c, Catalog), w => w.Code == "SOBRETENSION_PIN");
    }

    [Fact(Skip = "PENDIENTE: SOBRETENSION_PIN es estático (WarningRules.cs:159, solo mira si el pin comparte red de 0 Ω con un PowerOut). La salida del LM358 saturada a 3,5 V directa a un GPIO de 3,3 V no avisa: falta una regla sobre la tensión simulada.")]
    public void La_salida_del_LM358_saturada_directa_a_un_GPIO_avisa()
    {
        // Sin RD1/RD2 y con el NTC en corto: OUTA sube al riel (3,5 V) y va directa a GPIO32.
        var c = Estacion(ntc: 1e-3);
        c.Remove("RD1"); c.Remove("RD2");
        c.Connect(new("U1", "1"), new("U3", "G32"));
        Assert.True(EnReposo(c)("U3.G32") > 3.4);
        Assert.Contains(CircuitAnalysis.Warnings(c, Catalog), w => w.Code == "SOBRETENSION_PIN");
    }


    // ---------- Tabla ----------

    [Fact]
    public void Tabla_esperado_frente_a_Unicomp()
    {
        void Fila(string punto, double esperado, double medido, string unidad = "V") =>
            output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{punto,-34} esperado {esperado,9:0.0000} {unidad}  Unicomp {medido,9:0.0000} {unidad}  Δ {(medido - esperado) * (unidad == "V" ? 1000 : 1),8:0.00} {(unidad == "V" ? "mV" : unidad)}"));

        var sim0 = CircuitAnalysis.Simulation(Estacion(), Catalog);
        output.WriteLine($"Estación completa: {Estacion().Components.Count} piezas, {sim0.Nodes.Count} nodos, {sim0.Simulator.Elements.Count} elementos; paso {LiveSimulation.StepSeconds} s");
        foreach (var w in CircuitAnalysis.Warnings(Estacion(), Catalog)) output.WriteLine($"aviso {w.Code}: {w.Message}");

        foreach (var row in Temperatura)
        {
            var v = EnReposo(Estacion(ntc: (double)row[0]));
            Fila($"NTC {row[0]} Ω  NIN", (double)row[1], v("U1.3"));
            Fila($"NTC {row[0]} Ω  OUTA", (double)row[2], v("U1.1"));
            Fila($"NTC {row[0]} Ω  GPIO32", (double)row[3], v("U3.G32"));
        }
        foreach (var row in Luz.Append(new object[] { 1e6, 0.0158, 0.0310, 0.0207 }))
        {
            var v = EnReposo(Estacion(ldr: (double)row[0]));
            Fila($"LDR {row[0]} Ω  LNOD", (double)row[1], v("U1.5"));
            Fila($"LDR {row[0]} Ω  OUTB", (double)row[2], v("U1.7"));
            Fila($"LDR {row[0]} Ω  GPIO33", (double)row[3], v("U3.G33"));
        }
        // Barrido del seguidor B contra el LM358_NS en ngspice (misma carga RD3+RD4): suelo, modo común y saturación alta.
        foreach (var (vin, ng) in new[] { (0.0, 0.02103), (0.05, 0.05689), (0.1, 0.10273), (3.3, 3.30204), (3.8, 3.80199), (4.0, 3.96580), (5.0, 3.98829) })
        {
            var c = Estacion();
            c.Remove("RL2"); c.Remove("LDR1"); c.Remove("RL1");
            c.Components.Add(new ComponentInstance("VIN", "Bateria_9V_clip", vin));
            c.Connect(new("VIN", "VCC"), new("U1", "5"));
            c.Connect(new("VIN", "GND"), new("U3", "GND"));
            Fila($"Seguidor Vin = {vin} V  OUTB", ng, EnReposo(c)("U1.7"));
        }
        // Coste por paso en reposo (sin la onda): LiveSimulation necesita 100 µs/paso o menos para ir a tiempo real y 32 o menos para no marcarse lenta.
        foreach (var cmp in new[] { Comparador.Ninguno, Comparador.Discreto, Comparador.Lm358 })
        {
            var sim = CircuitAnalysis.Simulation(Estacion(comparador: cmp), Catalog);
            for (int i = 0; i < 500; i++) sim.Simulator.Step(LiveSimulation.StepSeconds);
            long t0 = Stopwatch.GetTimestamp(), its = 0;
            for (int i = 0; i < 2000; i++) { sim.Simulator.Step(LiveSimulation.StepSeconds); its += sim.Simulator.LastIterations; }
            output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Reposo {cmp}: {sim.Nodes.Count} nodos, {Stopwatch.GetElapsedTime(t0).TotalMilliseconds * 1000 / 2000:0.0} µs/paso, {its / 2000.0:0.00} iteraciones/paso"));
        }
        var rest = EnReposo(Estacion());
        Fila("GPIO35", 1.650, rest("U3.G35"));
        Fila("KY reposo AO", 1.865, rest("U3.G34"));
        Fila("KY reposo cursor", 1.566, rest("RV1.2"));
        Fila("KY reposo DO", 0.076, rest("U3.G27"));

        foreach (var cmp in new[] { Comparador.Discreto, Comparador.Lm358 })
        {
            var (disparo, retorno) = Umbrales(cmp);
            Fila($"{cmp} disparo (AO)", 1.569, disparo);
            Fila($"{cmp} retorno (AO)", 1.644, retorno);
            Fila($"{cmp} histéresis", 0.075, retorno - disparo);
            foreach (var (archivo, hz, ancho) in new[] { ("hall_20kmh.txt", 15.16, 5.41), ("hall_150kmh.txt", 113.7, 0.72) })
                foreach (double dt in new[] { LiveSimulation.StepSeconds, 1e-5 })
                {
                    var p = Transitorio(Onda(archivo, Reposo), dt, cmp);
                    string caso = $"{cmp} {archivo[5..^4]} dt={dt * 1e6:0}µs";
                    Fila($"{caso} f", hz, p.Hz, "Hz");
                    Fila($"{caso} ancho", ancho, p.AnchoMs, "ms");
                    Fila($"{caso} AO mín", 1.498, p.AoMin);
                    Fila($"{caso} DO alto", 3.284, p.DoAlto);
                    Fila($"{caso} DO bajo", 0.077, p.DoBajo);
                    Fila($"{caso} histéresis WIP", 0.078, p.WipAlto - p.WipBajo);
                    output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{caso}: bajadas {p.Bajadas} (4), subidas {p.Subidas}, pasos sin converger {p.SinConverger}, {p.MicrosPorPaso:0.0} µs/paso, {p.Iteraciones:0.00} iteraciones/paso, ScopeTrace.FrequencyHz {p.ScopeHz:0.00} Hz"));
                }
        }
    }
}
