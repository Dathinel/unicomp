// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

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
/// 3V3) armada con piezas del catálogo exportado (extracto en Datos/catalogo.json) y comparada con ngspice y Proteus
/// (simulacion/proteus/ESPERADO.md y PROTEUS.md del proyecto). La tolerancia es ±2 mV.
/// <see cref="Tabla_esperado_frente_a_Unicomp"/> vuelca todas las cifras a la salida de la prueba.
/// </summary>
public class EstacionMeteoTests(ITestOutputHelper output)
{
    private const double Tol = 0.002;
    private const double Reposo = 0.05;
    private static readonly string Datos = Path.Combine(AppContext.BaseDirectory, "Datos", "estacion");
    internal static readonly ComponentCatalog Catalog = CatalogJson.ReadFile(Path.Combine(AppContext.BaseDirectory, "Datos", "catalogo.json"));

    /// <summary>Discreto es el esquema interno del 393 con BC557/BC547 (par PNP, espejo y salida de colector abierto, betas del
    /// macromodelo de TI); Lm358 es el 358 en lazo abierto más un BC547 que hace el colector abierto; Lm393 es la pieza del catálogo.</summary>
    public enum Comparador { Ninguno, Discreto, Lm358, Lm393 }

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
        else if (comparador == Comparador.Lm393)
        {
            // Mitad A: IN+ = cursor, IN− = AO, salida a DO; la mitad B sin usar, con la pata 5 a masa y la 6 a 3V3 (ESPERADO.md).
            Pieza("U2", "LM393");
            Red("U3.3V3", "U2.8", "U2.6");
            Red("U3.GND", "U2.4", "U2.5");
            Red("RV1.2", "U2.3");
            Red("U3.G34", "U2.2");
            Red("U3.G27", "U2.1");
        }
        return c;
    }

    /// <summary>La estación con el módulo KY-024 del catálogo en lugar de sus piezas sueltas: solo queda fuera RH1, entre DO y el pad CURSOR.</summary>
    /// <summary>Lo propio de esta estación, no del KY-024: K = 2,5 y tres imanes, 150 km/h = 113,7 pasos por segundo.</summary>
    internal const double HzPorKmh = 0.75788;

    internal static Circuit.Circuit EstacionConKy024(double kmh, string supply = "U3.3V3")
    {
        var c = Estacion(comparador: Comparador.Ninguno);
        foreach (string r in new[] { "HALL", "R150", "RAO", "RV1", "RPU", "RLED", "LED2" }) c.Remove(r);
        // El trimmer ajustado como en ESPERADO.md: umbral 0,3 V bajo el reposo de AO con RH1 = 1 MΩ a 3,3 V.
        c.Components.Add(new ComponentInstance("KY1", "KY-024", Position: 0.5144, Stimulus: kmh * HzPorKmh));
        foreach (var (a, b) in new[] { (supply, "KY1.+"), ("U3.GND", "KY1.G"), ("U3.G34", "KY1.AO"), ("U3.G27", "KY1.DO"), ("RH1.2", "KY1.CURSOR") })
            c.Connect(GuideStep.ParsePin(a), GuideStep.ParsePin(b));
        return c;
    }

    private static Circuit.Circuit Con(Circuit.Circuit c, string reference, Func<ComponentInstance, ComponentInstance> change)
    {
        int i = c.Components.FindIndex(x => x.Reference == reference);
        c.Components[i] = change(c.Components[i]);
        return c;
    }

    /// <summary>Punto de reposo como lo ve la app: LiveSimulation desde cero con su paso de fábrica, sin .op (StartAtOperatingPoint queda apagado de fábrica).</summary>
    private static Func<string, double> EnReposo(Circuit.Circuit circuit, double seconds = Reposo)
    {
        using var live = new LiveSimulation(Catalog);
        live.Set(circuit);
        // El arranque desde cero también converge en todos sus pasos.
        Assert.True(live.Advance(seconds).Converged);
        var snap = live.Advance(0.01);
        Assert.True(snap.Converged);
        return pin => snap.Voltage(GuideStep.ParsePin(pin))!.Value;
    }

    // ---------- a. Temperatura ----------

    /// <summary>GPIO32 con op-amp ideal: NIN·(1 + RT4/RT2 + RT4/RT3) − 3,3·RT4/RT2, por los 2/3 del divisor.</summary>
    private static double Gpio32Ideal(double ntc) => (3.3 * 5600 / (ntc + 5600) * (1 + 8200.0 / 30000 + 8200.0 / 20000) - 3.3 * 8200 / 30000) * 2 / 3;

    [Theory]
    [MemberData(nameof(Temperatura))]
    public void Temperatura_el_divisor_del_NTC_cae_en_NIN_y_la_cadena_queda_sobre_el_op_amp_ideal_en_su_Vos(double ntc, double nin, double outA, double gpio32)
    {
        var v = EnReposo(Estacion(ntc: ntc));
        Assert.Equal(nin, v("U1.3"), Tol);
        // Sobre la cuenta ideal quedan los 2 mV de Vos por la ganancia 1,683 y los 2/3 del divisor (2,2 mV); las corrientes de entrada mueven décimas.
        Assert.Equal(Gpio32Ideal(ntc) + 0.002 * (1 + 8200.0 / 30000 + 8200.0 / 20000) * 2 / 3, v("U3.G32"), 5e-4);
        _ = (outA, gpio32);
    }

    [Theory]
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
        Assert.Equal(gpio33, v("U3.G33"), Tol);
        _ = outB;
    }

    [Theory]
    [MemberData(nameof(Luz))]
    public void Luz_OUTB_como_ngspice_a_2_mV(double ldr, double lnod, double outB, double gpio33)
    {
        Assert.Equal(outB, EnReposo(Estacion(ldr: ldr))("U1.7"), Tol);
        _ = (lnod, gpio33);
    }

    [Fact]
    public void Luz_en_oscuridad_el_seguidor_no_baja_de_31_mV()
    {
        var v = EnReposo(Estacion(ldr: 1e6));
        Assert.Equal(0.0310, v("U1.7"), Tol);
        Assert.Equal(0.0207, v("U3.G33"), Tol);
    }

    [Fact]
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

    [Fact]
    public void Ky024_con_las_piezas_del_catalogo()
    {
        Assert.NotNull(Catalog.Find("KY-024"));
        Assert.NotNull(Catalog.Find("LM393"));
        // Sin viento no hay imán: el módulo da lo mismo que sus piezas sueltas con el 49E en 1,65 V.
        var v = EnReposo(EstacionConKy024(0));
        Assert.Equal(1.865, v("KY1.AO"), Tol);
        Assert.Equal(1.566, v("KY1.CURSOR"), Tol);
        // DO en bajo de las piezas de catálogo: 0,076 V en ngspice (ESPERADO.md).
        Assert.Equal(0.076, v("KY1.DO"), Tol);
        var u2 = EnReposo(Estacion(comparador: Comparador.Lm393));
        Assert.Equal(1.566, u2("RV1.2"), Tol);
        Assert.Equal(0.076, u2("U3.G27"), Tol);
    }

    /// <summary>El viento del estímulo hace pasar los imanes (150 km/h = 113,7 Hz): cuatro pasos desde el punto de operación.</summary>
    private static Pulsos ConModulo(double kmh, double dt)
    {
        var sim = CircuitAnalysis.Simulation(EstacionConKy024(kmh), Catalog);
        Assert.True(sim.Simulator.OperatingPoint());
        return Medir(sim, "KY1.CURSOR", 0, 4 / (kmh * HzPorKmh), dt);
    }

    [Theory]
    [InlineData(20, 15.16, 5.41, 1e-4)]
    [InlineData(150, 113.7, 0.72, 1e-4)]
    [InlineData(20, 15.16, 5.41, 1e-5)]
    [InlineData(150, 113.7, 0.72, 1e-5)]
    public void Ky024_de_catalogo_da_un_pulso_limpio_por_iman(double kmh, double hz, double anchoMs, double dt)
    {
        var p = ConModulo(kmh, dt);
        Assert.Equal(0, p.SinConverger);
        Assert.Equal(4, p.Bajadas);
        Assert.Equal(4, p.Subidas);
        Assert.Equal(hz, p.Hz, hz * 0.002);
        // El comparador conmuta al aceptar el paso: el ancho se resuelve a un paso (más los 0,02 ms de las pruebas del 393 discreto).
        Assert.Equal(anchoMs, p.AnchoMs, dt * 1000 + 0.02);
        // DO alto es el pull-up de 10k cargado por RH1 (3,284 V en ngspice; los 3,34–3,37 V de Proteus quedan por encima de su propia alimentación).
        Assert.Equal(3.284, p.DoAlto, Tol);
        Assert.Equal(0.076, p.DoBajo, Tol);
        Assert.InRange(p.WipAlto - p.WipBajo, 0.075, 0.078);
        // Mínimo de AO: el módulo no tiene ruido y su referencia es la onda sin ruido (1,502 V); el 1,498 de Proteus y el 1,500
        // de ngspice llevan los 2 mV rms del archivo, y se comparan en Lm393_de_catalogo_con_las_ondas_de_Proteus.
        Assert.Equal(1.502, p.AoMin, Tol);
    }

    [Fact]
    public void La_estacion_con_el_KY024_a_150_kmh_va_a_tiempo_real_con_el_paso_de_fabrica()
    {
        var c = EstacionConKy024(150);
        var sim = CircuitAnalysis.Simulation(c, Catalog);
        Assert.True(sim.Simulator.OperatingPoint());
        double best = double.MaxValue;
        long iterations = 0;
        // Diez tramos de 1000 pasos (100 ms simulados cada uno, unos 11 imanes); cuenta el mejor para que la carga del equipo no decida.
        for (int chunk = 0; chunk < 10; chunk++)
        {
            long t0 = Stopwatch.GetTimestamp();
            for (int i = 0; i < 1000; i++)
            {
                sim.Simulator.Step(LiveSimulation.StepSeconds);
                Assert.True(sim.Simulator.Converged, $"No converge en t = {sim.Simulator.Time}");
                iterations += sim.Simulator.LastIterations;
            }
            best = Math.Min(best, Stopwatch.GetElapsedTime(t0).TotalMilliseconds);
        }
        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Estación con KY-024 a 150 km/h: {c.Components.Count} piezas, {sim.Nodes.Count} nodos, {best * 1000 / 1000:0.0} µs/paso en el mejor tramo, {iterations / 10000.0:0.00} iteraciones/paso"));
        Assert.True(best < 100, $"1000 pasos (100 ms simulados) tardan {best:0.0} ms");
    }

    [Theory]
    [InlineData("hall_20kmh.txt", 15.16, 5.41, 1e-4)]
    [InlineData("hall_150kmh.txt", 113.7, 0.72, 1e-4)]
    [InlineData("hall_20kmh.txt", 15.16, 5.41, 1e-5)]
    [InlineData("hall_150kmh.txt", 113.7, 0.72, 1e-5)]
    public void Lm393_de_catalogo_con_las_ondas_de_Proteus(string archivo, double hz, double anchoMs, double dt)
    {
        var p = Transitorio(Onda(archivo, Reposo), dt, Comparador.Lm393);
        Assert.Equal(0, p.SinConverger);
        Assert.Equal(4, p.Bajadas);
        Assert.Equal(hz, p.Hz, hz * 0.002);
        Assert.Equal(anchoMs, p.AnchoMs, dt * 1000 + 0.02);
        Assert.Equal(3.284, p.DoAlto, Tol);
        Assert.Equal(0.076, p.DoBajo, Tol);
        Assert.InRange(p.WipAlto - p.WipBajo, 0.075, 0.078);
        Assert.Equal(1.500, p.AoMin, Tol);
    }

    [Fact]
    public void Lm393_de_catalogo_histeresis_con_RH1()
    {
        var (disparo, retorno) = Umbrales(Comparador.Lm393);
        Assert.Equal(1.569, disparo, Tol);
        // El comparador de catálogo es ideal: su histéresis es la de la realimentación por RH1 (78,2 mV, los 78 de Proteus) y no
        // los 75 mV de ngspice, donde la ganancia finita del macromodelo adelanta los dos disparos; el retorno queda 2,5 mV alto.
        Assert.Equal(1.644, retorno, 0.003);
        Assert.InRange(retorno - disparo, 0.075, 0.080);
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
        return Medir(sim, "RV1.2", onda[0].Time, onda[^1].Time, dt);
    }

    private static Pulsos Medir(CircuitSimulation sim, string cursor, double start, double end, double dt)
    {
        int ao = sim.Nodes.Node(new("U3", "G34")), wip = sim.Nodes.Node(GuideStep.ParsePin(cursor)), dout = sim.Nodes.Node(new("U3", "G27"));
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

    [Theory]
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

    [Fact]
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

    [Theory]
    // Los anchos no son los del LM393 (5,41 y 0,72 ms): son los que da ngspice con el LM358_NS en este mismo montaje (358 a 5 V,
    // 10k y BC547), 5,22 y 0,667 ms. El 358 dispara 5 mV más abajo (su Vos va al otro lado) y tarda más en bajar 3,4 V que en subir 0,6.
    [InlineData("hall_20kmh.txt", 15.16, 5.22)]
    [InlineData("hall_150kmh.txt", 113.7, 0.667)]
    public void Ky024_pulsos_con_el_LM358_de_comparador(string archivo, double hz, double anchoMs)
    {
        var p = Transitorio(Onda(archivo, Reposo), 1e-5, Comparador.Lm358);
        Assert.Equal(4, p.Bajadas);
        Assert.Equal(hz, p.Hz, hz * 0.002);
        Assert.Equal(anchoMs, p.AnchoMs, 0.05);
    }

    // ---------- Estímulo en caliente, micro y avisos ----------

    [Fact]
    public void El_estimulo_del_NTC_pasa_de_10_a_40_grados_en_caliente_sin_rearmar()
    {
        using var live = new LiveSimulation(Catalog);
        live.Set(Con(Estacion(), "NTC1", c => c with { Value = null, Stimulus = 10 }));
        var snap = live.Advance(Reposo);
        Assert.Equal(0.2055, snap.Voltage(new PinRef("U3", "G32"))!.Value, Tol);
        int rebuilds = live.Rebuilds;
        live.SetStimulus("NTC1", 40);
        snap = live.Advance(Reposo);
        Assert.True(snap.Converged);
        Assert.Equal(1.3032, snap.Voltage(new PinRef("U3", "G32"))!.Value, Tol);
        // Ni rearma ni vuelve a t = 0 (D-008), y el circuito guardado se queda con el estímulo para el próximo rearmado.
        Assert.Equal(rebuilds, live.Rebuilds);
        Assert.InRange(snap.Time, 2 * Reposo - 1e-4, 2 * Reposo + 1e-4);
        live.Reset();
        Assert.Equal(1.3032, live.Advance(Reposo).Voltage(new PinRef("U3", "G32"))!.Value, Tol);
    }

    [Theory]
    [InlineData(10, 0.5030)]
    [InlineData(1000, 1.5785)]
    [InlineData(100000, 1.8251)]
    [InlineData(0, 0.0207)]
    public void La_luz_de_la_GL5528_lleva_GPIO33_a_lo_de_ngspice(double lux, double gpio33)
    {
        var c = Estacion();
        c.Remove("LDR1");
        c.Components.Add(new ComponentInstance("LDR1", "LDR_GL5528", Stimulus: lux));
        c.Connect(new("RL2", "2"), new("LDR1", "1"));
        c.Connect(new("U1", "5"), new("LDR1", "2"));
        Assert.Equal(gpio33, EnReposo(c)("U3.G33"), Tol);
    }

    [Fact]
    public void El_estimulo_del_KY024_se_cambia_en_caliente_y_su_trimmer_tambien()
    {
        using var live = new LiveSimulation(Catalog);
        live.Set(EstacionConKy024(0));
        var snap = live.Advance(Reposo);
        int rebuilds = live.Rebuilds;
        Assert.Equal(LedState.On, snap.Leds["KY1"].State);
        // 150 km/h: en 50 ms pasan cinco o seis imanes y el LED del módulo parpadea con DO.
        live.SetScopeNodes(live.Node(new("U3", "G27")), null);
        live.SetStimulus("KY1", 150 * HzPorKmh);
        live.Advance(Reposo);
        Assert.Equal(113.7, ScopeTrace.FrequencyHz(live.Scope, 0, live.Step)!.Value, 1.5);
        // Con el cursor al 80 % del recorrido el umbral baja a 0,66 V: el imán ya no lo alcanza y DO se queda en bajo.
        live.SetPosition("KY1", 0.8);
        live.SetScopeNodes(live.Node(new("U3", "G27")), null);
        snap = live.Advance(Reposo);
        Assert.Null(ScopeTrace.FrequencyHz(live.Scope, 0, live.Step));
        Assert.InRange(snap.Voltage(new PinRef("KY1", "DO"))!.Value, 0.065, 0.080);
        Assert.Equal(rebuilds, live.Rebuilds);
    }

    [Fact]
    public void Un_GPIO_del_ESP32_carga_con_su_resistencia_de_entrada_y_se_lee_con_el_ADC()
    {
        var sim = CircuitAnalysis.Simulation(Estacion(), Catalog);
        Assert.IsType<McuInputs>(sim.Elements["U3"]);
        // GPIO36 sin cablear ya no es un nodo al aire: 10 GΩ de fuga a masa.
        Assert.InRange(sim.Simulator.MeasureResistance(sim.Nodes.Node(new("U3", "G36")), 0), 9e9, 1.1e10);

        using var live = new LiveSimulation(Catalog);
        live.Set(Estacion());
        Assert.Null(live.Adc(new("U3", "G32")));
        live.Advance(Reposo);
        // NTC a 20 °C: 0,5444 V en GPIO32 = 544 mV y 0,5444/3,3·4095 = 676 cuentas, dentro de la zona útil del ADC.
        var adc = live.Adc(new("U3", "G32"))!.Value;
        Assert.InRange(adc.Millivolts, 542, 546);
        Assert.InRange(adc.Counts, 673, 678);
        Assert.True(adc.InRange);
        var alAire = live.Adc(new("U3", "G36"))!.Value;
        Assert.Equal(0, alAire.Counts);
        Assert.False(alAire.InRange);
        // GPIO23 no tiene ADC, y una resistencia no es un micro.
        Assert.Null(live.Adc(new("U3", "G23")));
        Assert.Null(live.Adc(new("RT1", "1")));
    }

    [Fact]
    public void Pedir_al_3V3_del_ESP32_mas_corriente_de_la_que_da_avisa()
    {
        var c = Estacion();
        Assert.DoesNotContain(CircuitAnalysis.Warnings(c, Catalog), w => w.Code == "SOBRECORRIENTE_SALIDA");
        // 3,3 V sobre 5 Ω son 0,66 A; el pin da 0,5 A.
        c.Components.Add(new ComponentInstance("RC", "Resistencia_10k", 5));
        c.Connect(new("U3", "3V3"), new("RC", "1"));
        c.Connect(new("U3", "GND"), new("RC", "2"));
        var warning = Assert.Single(CircuitAnalysis.Warnings(c, Catalog), w => w.Code == "SOBRECORRIENTE_SALIDA");
        Assert.Equal("U3", warning.ComponentId);
        Assert.Equal("3V3", warning.PinId);
    }

    [Fact]
    public void Los_modulos_sin_bus_consumen_por_su_alimentacion_y_traen_sus_pullups()
    {
        var c = Estacion();
        c.Components.Add(new ComponentInstance("U4", "AHT20_BMP280"));
        c.Components.Add(new ComponentInstance("U5", "E01-ML01DP5"));
        foreach (var (a, b) in new[] { ("U3.3V3", "U4.VDD"), ("U3.GND", "U4.GND"), ("U3.G21", "U4.SDA"), ("U3.G22", "U4.SCL"), ("U3.3V3", "U5.VCC"), ("U3.GND", "U5.GND") })
            c.Connect(GuideStep.ParsePin(a), GuideStep.ParsePin(b));
        using var live = new LiveSimulation(Catalog);
        live.Set(c);
        var snap = live.Advance(0.01);
        // AHT20 midiendo ≈ 1 mA y el E01 a la escucha 20 mA; SDA y SCL quedan en alto por los pull-ups del módulo.
        Assert.Equal(0.001, snap.Current("U4"), 1e-4);
        Assert.Equal(0.020, snap.Current("U5"), 1e-4);
        Assert.Equal(3.3, snap.Voltage(new PinRef("U3", "G21"))!.Value, 0.01);
        Assert.Equal(3.3, snap.Voltage(new PinRef("U3", "G22"))!.Value, 0.01);
        // Sin bus simulado no hay lecturas que enseñar: no es un sensor con estímulo (nada de cifras fijas con aspecto de medida).
        Assert.Null(Catalog.Get("AHT20_BMP280").Electrical.Sensor);
    }

    [Fact]
    public void Un_transistor_conectado_como_diodo_no_es_una_pieza_puenteada()
    {
        // Q4 del 393 discreto lleva base y colector unidos (el espejo de corriente).
        Assert.DoesNotContain(CircuitAnalysis.Warnings(Estacion(), Catalog), w => w.Code == "PIEZA_PUENTEADA");
        // Colector y emisor unidos sí lo es.
        var c = Estacion();
        c.Connect(new("Q5", "C"), new("Q5", "E"));
        Assert.Contains(CircuitAnalysis.Warnings(c, Catalog), w => w is { Code: "PIEZA_PUENTEADA", ComponentId: "Q5" });
    }

    [Fact]
    public void El_ohmetro_lee_un_GPIO_al_aire_como_abierto()
    {
        var sim = CircuitAnalysis.Simulation(Estacion(), Catalog);
        Assert.True(sim.Simulator.MeasureResistance(sim.Nodes.Node(new("U3", "G36")), 0) > 1e9);
    }

    [Fact]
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

    [Fact]
    public void Los_tres_GND_del_ESP32_son_el_mismo_nodo()
    {
        var nodes = CircuitAnalysis.Nodes(Estacion(), Catalog);
        Assert.Equal(nodes.Node(new("U3", "GND")), nodes.Node(new("U3", "GND_2")));
        Assert.Equal(nodes.Node(new("U3", "GND")), nodes.Node(new("U3", "GND_3")));
    }

    [Fact]
    public void El_KY024_a_5V_con_DO_a_un_GPIO_avisa_en_marcha_aunque_en_reposo_no()
    {
        // En reposo DO está bajo; con viento sube a 5 V por el pull-up del módulo en cada imán.
        var c = EstacionConKy024(20, "U3.5V");
        Assert.DoesNotContain(CircuitAnalysis.Warnings(c, Catalog), w => w.Code == "SOBRETENSION_PIN");
        using var live = new LiveSimulation(Catalog);
        live.Set(c);
        var warning = Assert.Single(live.Advance(0.2).Warnings);
        Assert.Equal(("SOBRETENSION_PIN", "U3", "G27"), (warning.Code, warning.ComponentId, warning.PinId));
        // Retenido: sin viento sigue ahí hasta Reiniciar.
        live.SetStimulus("KY1", 0);
        Assert.Single(live.Advance(0.1).Warnings);
        live.Reset();
        Assert.Empty(live.Advance(0.1).Warnings);
        // A 3V3, como en la estación, no avisa.
        live.Set(EstacionConKy024(150));
        Assert.Empty(live.Advance(0.2).Warnings);
    }

    [Fact]
    public void La_salida_del_LM358_en_corto_avisa_de_su_limite_de_corriente()
    {
        var c = Estacion(ntc: 1e-3);
        Assert.DoesNotContain(CircuitAnalysis.Warnings(c, Catalog), w => w.Code == "SOBRECORRIENTE_SALIDA");
        c.Components.Add(new ComponentInstance("RC", "Resistencia_10k", 10));
        c.Connect(new("U1", "1"), new("RC", "1"));
        c.Connect(new("U3", "GND"), new("RC", "2"));
        var warning = Assert.Single(CircuitAnalysis.Warnings(c, Catalog), w => w.Code == "SOBRECORRIENTE_SALIDA");
        Assert.Equal(("U1", "1"), (warning.ComponentId, warning.PinId));
    }

    [Fact]
    public void Cinco_voltios_directos_a_un_GPIO_dan_aviso_de_sobretension()
    {
        var c = Estacion();
        c.Connect(new("U3", "5V"), new("U3", "G36"));
        Assert.Contains(CircuitAnalysis.Warnings(c, Catalog), w => w.Code == "SOBRETENSION_PIN");
    }

    [Fact]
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
        foreach (var cmp in new[] { Comparador.Ninguno, Comparador.Discreto, Comparador.Lm358, Comparador.Lm393 })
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

        foreach (var (kmh, hz, ancho) in new[] { (20.0, 15.16, 5.41), (150.0, 113.7, 0.72) })
            foreach (double dt in new[] { LiveSimulation.StepSeconds, 1e-5 })
            {
                var p = ConModulo(kmh, dt);
                string caso = $"KY-024 {kmh:0} km/h dt={dt * 1e6:0}µs";
                Fila($"{caso} f", hz, p.Hz, "Hz");
                Fila($"{caso} ancho", ancho, p.AnchoMs, "ms");
                Fila($"{caso} AO mín", 1.498, p.AoMin);
                Fila($"{caso} DO alto", 3.284, p.DoAlto);
                Fila($"{caso} DO bajo", 0.077, p.DoBajo);
                Fila($"{caso} histéresis WIP", 0.078, p.WipAlto - p.WipBajo);
                output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{caso}: bajadas {p.Bajadas} (4), subidas {p.Subidas}, pasos sin converger {p.SinConverger}, {p.MicrosPorPaso:0.0} µs/paso, {p.Iteraciones:0.00} iteraciones/paso"));
            }
        foreach (var cmp in new[] { Comparador.Discreto, Comparador.Lm358, Comparador.Lm393 })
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
