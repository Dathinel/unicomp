using System.Globalization;
using Unicomp.Core.Circuit;
using Unicomp.Core.Editor;
using Unicomp.Core.Serialization;
using Xunit.Abstractions;

namespace Unicomp.Core.Tests.Ngspice;

/// <summary>
/// «Unicomp vs ngspice» sin transcribir nada a mano: el montaje se exporta con <see cref="SpiceExporter"/>, ngspice corre ese deck
/// tal cual (<c>run</c>) y sus tensiones se comparan nodo a nodo con las de la simulación en vivo. La referencia del LM358 es su
/// macromodelo (carpeta de <c>UNICOMP_SPICE_MODELOS</c>), no la curva propia. Sin ngspice (<c>UNICOMP_NGSPICE</c>) las pruebas
/// vuelven vacías y lo dicen en su salida.
/// </summary>
public class SpiceCompareTests(ITestOutputHelper output)
{
    private static readonly string Modelos =
        Environment.GetEnvironmentVariable("UNICOMP_SPICE_MODELOS") ?? @"D:\cosas uni\Sensores\estacion_meteorologica\simulacion\modelos";

    private static readonly string[] RedesDelLm358 = ["INAN", "OUTA", "GPIO32", "OUTB", "GPIO33"];

    internal sealed record Fila(string Nodo, double Ngspice, double Unicomp)
    {
        public double Delta => Unicomp - Ngspice;
    }

    private bool SinNgspice()
    {
        if (NgspiceBench.Available) return false;
        output.WriteLine("OMITIDA: ngspice no está. Pon su ruta en UNICOMP_NGSPICE (ngspice_con.exe) para comparar.");
        return true;
    }

    /// <summary>El deck exportado con un bloque .control delante de .end: corre los análisis del propio deck y saca lo pedido.</summary>
    private static string WithControl(string deck, string control)
    {
        int end = deck.LastIndexOf(".end", StringComparison.Ordinal);
        return deck[..end] + ".control\nrun\n" + control + "\n.endc\n.end\n";
    }

    /// <summary>Punto de reposo de los dos motores, nodo a nodo: ngspice con el .op del deck y Unicomp como lo ve la app (LiveSimulation desde cero).</summary>
    private List<Fila> Reposo(Circuit.Circuit circuit, SpiceOptions options, string? guardar = null)
    {
        var deck = SpiceExporter.Export(circuit, SpiceExportTests.Catalog, options);
        if (guardar is not null) File.WriteAllText(guardar, deck.Text);
        var nodes = deck.NodeNames.Select((name, node) => (name, node)).Where(x => x.node > 0 && x.name is not null).ToList();
        var vectors = nodes.Select(x => $"v({x.name!.ToLowerInvariant()})").ToList();
        var ngspice = NgspiceBench.Printed(NgspiceBench.Run(WithControl(deck.Text, "print " + string.Join(' ', vectors))).StdOut, vectors);

        using var live = new LiveSimulation(SpiceExportTests.Catalog);
        live.Set(circuit);
        live.Advance(0.05);
        var snap = live.Advance(0.01);
        Assert.True(snap.Converged, "Unicomp no converge en un circuito en el que ngspice sí");
        var rows = nodes.Select((x, i) => new Fila(x.name!, ngspice[vectors[i]], snap.Voltage(x.node))).ToList();
        foreach (var r in rows)
            output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{r.Nodo,-10} ngspice {r.Ngspice,10:0.000000} V  Unicomp {r.Unicomp,10:0.000000} V  Δ {r.Delta * 1000,8:0.000} mV"));
        return rows;
    }

    private static void Exigir(IEnumerable<Fila> rows, double volts) =>
        Assert.All(rows, r => Assert.True(Math.Abs(r.Delta) <= volts, string.Create(CultureInfo.InvariantCulture, $"{r.Nodo}: ngspice {r.Ngspice:0.000000} V, Unicomp {r.Unicomp:0.000000} V (Δ {r.Delta * 1000:0.000} mV, tolerancia {volts * 1000:0.###} mV)")));

    // ---------- La estación ----------

    private static SpiceOptions OpcionesEstacion => new()
    {
        Title = "Estación meteorológica (EstacionMeteoTests)",
        NetNames = SpiceExportTests.RedesEstacion,
        ModelsDirectory = Modelos,
    };

    [Theory]
    [InlineData(12540, 15000)]
    [InlineData(20170, 946.4)]
    [InlineData(2486, 59.72)]
    public void Estacion_nodo_a_nodo_a_medio_mV_salvo_las_redes_que_fija_el_LM358(double ntc, double ldr)
    {
        if (SinNgspice()) return;
        var rows = Reposo(EstacionMeteoTests.Estacion(ntc, ldr), OpcionesEstacion,
            ntc == 12540 ? Path.Combine(AppContext.BaseDirectory, "estacion.cir") : null);
        // Lo peor medido es NIN, −0,23 mV: la corriente de entrada del macromodelo (45 nA) por el divisor del NTC, que el OpAmp propio no tiene.
        Exigir(rows.Where(r => !RedesDelLm358.Contains(r.Nodo)), 0.0005);
    }

    [Theory(Skip = "PENDIENTE (rama estacion/simulacion): el OpAmp no tiene tensión de offset (Vos = 1,94 mV en LM358_NS). Δ medido Unicomp − ngspice en los tres puntos: INAN −2,10 a −2,15 mV, OUTA −3,23 a −3,31 mV, GPIO32 −2,15 a −2,21 mV, OUTB −2,08 a −2,12 mV, GPIO33 −1,39 a −1,41 mV; fuera de ±1 mV las cinco.")]
    [InlineData(12540, 15000)]
    [InlineData(20170, 946.4)]
    [InlineData(2486, 59.72)]
    public void Estacion_las_redes_del_LM358_como_su_macromodelo_a_1_mV(double ntc, double ldr)
    {
        if (SinNgspice()) return;
        Exigir(Reposo(EstacionMeteoTests.Estacion(ntc, ldr), OpcionesEstacion).Where(r => RedesDelLm358.Contains(r.Nodo)), 0.001);
    }

    [Fact]
    public void Estacion_con_el_equivalente_de_fuentes_B_todas_las_redes_a_1_mV()
    {
        // Sin carpeta de modelos el LM358 sale con la curva del motor: aquí sí deben coincidir también sus redes.
        if (SinNgspice()) return;
        Exigir(Reposo(EstacionMeteoTests.Estacion(), OpcionesEstacion with { ModelsDirectory = null }), 0.001);
    }

    // ---------- Los circuitos de NgspiceBench que caben en un Circuit ----------

    private static readonly Dictionary<string, Func<Circuit.Circuit>> Bench = new()
    {
        ["divisor 9 V 1k+2k"] = () => SpiceExportTests.Montar(["V1 Bateria_9V_clip 9", "R1 Resistencia_1k 1000", "R2 Resistencia_1k 2000"],
            "V1.VCC R1.1", "R1.2 R2.1", "R2.2 V1.GND"),
        ["red de cinco resistencias"] = () => SpiceExportTests.Montar(
            ["V1 Bateria_9V_clip 12", "R1 Resistencia_1k 1000", "R2 Resistencia_1k 2200", "R3 Resistencia_1k 3300", "R4 Resistencia_1k 4700", "R5 Resistencia_1k 5600"],
            "V1.VCC R1.1 R2.1", "R1.2 R3.1 R4.1", "R2.2 R3.2 R5.1", "V1.GND R4.2 R5.2"),
        ["Wheatstone desequilibrado"] = () => SpiceExportTests.Montar(
            ["V1 Bateria_9V_clip 5", "R1 Resistencia_1k", "R2 Resistencia_1k", "R3 Resistencia_1k", "R4 Resistencia_1k 1010", "R5 Resistencia_1k 4700"],
            "V1.VCC R1.1 R3.1", "R1.2 R2.1 R5.1", "R3.2 R4.1 R5.2", "V1.GND R2.2 R4.2"),
        ["dos fuentes"] = () => SpiceExportTests.Montar(["V1 Bateria_9V_clip 5", "V2 Bateria_9V_clip 1", "R1 Resistencia_1k", "R2 Resistencia_1k"],
            "V1.VCC R1.1", "R1.2 R2.1", "R2.2 V2.VCC", "V1.GND V2.GND"),
        ["LED rojo 5 V 330"] = () => SpiceExportTests.Montar(["V1 Bateria_9V_clip 5", "R1 Resistencia_1k 330", "LED1 LED_3mm_Rojo"],
            "V1.VCC R1.1", "R1.2 LED1.A", "LED1.K V1.GND"),
        ["diodo 5 V 1k"] = () => SpiceExportTests.Montar(["V1 Bateria_9V_clip 5", "R1 Resistencia_1k", "D1 diodo"],
            "V1.VCC R1.1", "R1.2 D1.A", "D1.K V1.GND"),
        ["zener en inversa 10 V"] = () => SpiceExportTests.Montar(["V1 Bateria_9V_clip 10", "R1 Resistencia_1k", "DZ1 zener_5v1"],
            "V1.VCC R1.1", "R1.2 DZ1.K", "DZ1.A V1.GND"),
        ["BJT NPN activa"] = () => SpiceExportTests.Montar(["V1 Bateria_9V_clip 5", "RB Resistencia_1k 100000", "RC Resistencia_1k 500", "Q1 Transistor_BC547 100"],
            "V1.VCC RB.1 RC.1", "RB.2 Q1.B", "RC.2 Q1.C", "Q1.E V1.GND"),
        ["BJT NPN saturado"] = () => SpiceExportTests.Montar(["V1 Bateria_9V_clip 5", "RB Resistencia_1k 10000", "RC Resistencia_1k 1000", "Q1 Transistor_BC547 100"],
            "V1.VCC RB.1 RC.1", "RB.2 Q1.B", "RC.2 Q1.C", "Q1.E V1.GND"),
        ["BJT PNP activa"] = () => SpiceExportTests.Montar(["V1 Bateria_9V_clip -5", "RB Resistencia_1k 100000", "RC Resistencia_1k 500", "Q1 Transistor_PNP_BC557 100"],
            "V1.VCC RB.1 RC.1", "RB.2 Q1.B", "RC.2 Q1.C", "Q1.E V1.GND"),
        ["NMOS lineal"] = () => SpiceExportTests.Montar(["V1 Bateria_9V_clip 5", "RD Resistencia_1k", "M1 nmos"],
            "V1.VCC RD.1 M1.G", "RD.2 M1.D", "M1.S V1.GND"),
        ["NMOS saturado"] = () => SpiceExportTests.Montar(["V1 Bateria_9V_clip 5", "RD Resistencia_1k 10", "M1 nmos"],
            "V1.VCC RD.1 M1.G", "RD.2 M1.D", "M1.S V1.GND"),
        ["potenciómetro al 25 %"] = () =>
        {
            var c = SpiceExportTests.Montar(["V1 Bateria_9V_clip 5", "RV1 Trimmer_3296", "R1 Resistencia_1M"], "V1.VCC RV1.1", "RV1.2 R1.1", "V1.GND RV1.3 R1.2");
            c.Components[1] = c.Components[1] with { Position = 0.25 };
            return c;
        },
        ["LDO 12 V 1k"] = () => SpiceExportTests.Montar(["V1 Bateria_9V_clip 12", "U1 ldo_7805", "R1 Resistencia_1k"], "V1.VCC U1.IN", "U1.OUT R1.1", "V1.GND U1.GND R1.2"),
        ["LDO 6 V 1k (dropout)"] = () => SpiceExportTests.Montar(["V1 Bateria_9V_clip 6", "U1 ldo_7805", "R1 Resistencia_1k"], "V1.VCC U1.IN", "U1.OUT R1.1", "V1.GND U1.GND R1.2"),
        ["buck 12 V 10 ohm"] = () => SpiceExportTests.Montar(["V1 Bateria_9V_clip 12", "U1 buck", "R1 Resistencia_1k 10"], "V1.VCC U1.IN+", "U1.OUT+ R1.1", "V1.GND U1.IN- U1.OUT- R1.2"),
        ["op-amp seguidor (fuentes B)"] = () => SpiceExportTests.Montar(["V1 Bateria_9V_clip 5", "V2 Bateria_9V_clip 2.5", "U1 LM358", "R1 Resistencia_10k"],
            "V1.VCC U1.8", "V2.VCC U1.3", "U1.2 U1.1 R1.1", "V1.GND V2.GND U1.4 U1.5 U1.6 R1.2"),
        // Pin 8 al aire: el motor deja la salida en alta impedancia y la carga la tiene a 0 V.
        ["op-amp sin alimentar (fuentes B)"] = () => SpiceExportTests.Montar(["V2 Bateria_9V_clip 2.5", "U1 LM358", "R1 Resistencia_10k"],
            "V2.VCC U1.3", "U1.2 U1.1 R1.1", "V2.GND U1.4 U1.5 U1.6 R1.2"),
        ["op-amp inversor ×(−2) (fuentes B)"] = () => SpiceExportTests.Montar(
            ["V1 Bateria_9V_clip 5", "V2 Bateria_9V_clip 1", "V3 Bateria_9V_clip 1.5", "U1 LM358", "R1 Resistencia_10k", "R2 Resistencia_10k 20000"],
            "V1.VCC U1.8", "V3.VCC U1.3", "V2.VCC R1.1", "R1.2 R2.1 U1.2", "R2.2 U1.1", "V1.GND V2.GND V3.GND U1.4 U1.5 U1.6"),
    };

    public static TheoryData<string> Casos => [.. Bench.Keys];

    /// <summary>Criterio de docs/validacion-ngspice.md en continua: 0,1 % o 1 µV en cada nodo.</summary>
    [Theory]
    [MemberData(nameof(Casos))]
    public void Los_circuitos_de_NgspiceBench_exportados_dan_lo_mismo_en_los_dos_motores(string caso)
    {
        if (SinNgspice()) return;
        foreach (var r in Reposo(Bench[caso](), new SpiceOptions { Title = caso })) NgspiceBench.Close(r.Ngspice, r.Unicomp, r.Nodo);
    }

    // ---------- Transitorio ----------

    /// <summary>El .tran del deck en ngspice y la simulación en vivo con el mismo paso; devuelve (ngspice, Unicomp) del nodo en cada instante pedido.</summary>
    private List<(double Time, double Ngspice, double Unicomp)> Transitorio(Circuit.Circuit circuit, PinRef pin, double step, double stop, double[] instants)
    {
        var deck = SpiceExporter.Export(circuit, SpiceExportTests.Catalog, new SpiceOptions { TranStep = step, TranStop = stop, FromZero = true });
        using var live = new LiveSimulation(SpiceExportTests.Catalog) { Step = step };
        live.Set(circuit);
        string vector = $"v({deck.NodeOf(live.Snapshot?.Nodes ?? Sync.CircuitAnalysis.Nodes(circuit, SpiceExportTests.Catalog), pin)!.ToLowerInvariant()})";
        string data = Path.Combine(Path.GetTempPath(), "unicomp-ngspice", $"tran-{Guid.NewGuid():N}.dat");
        NgspiceBench.Run(WithControl(deck.Text, NgspiceBench.WrdataCommand(data, vector)));
        var series = NgspiceBench.Written(data, [vector])[vector];
        var rows = new List<(double, double, double)>();
        double t = 0;
        foreach (double instant in instants)
        {
            var snap = live.Advance(instant - t);
            t = instant;
            rows.Add((instant, NgspiceBench.At(series, instant), snap.Voltage(pin)!.Value));
            output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"t = {instant * 1000:0.###} ms  ngspice {rows[^1].Item2:0.00000} V  Unicomp {rows[^1].Item3:0.00000} V"));
        }
        return rows;
    }

    [Fact(Skip = "PENDIENTE (rama estacion/simulacion): ngspice no cruza el flanco del 393 discreto, que es regenerativo (RH1) y no tiene carga almacenada porque Bjt no modela Cje/Cjc: «Timestep too small; time = 0.0541139, trouble with node do». Con CJE=5p CJC=3p TF=0.5n TR=50n añadidos a mano a las tarjetas el mismo deck corre (11,6 s) y DO mide 113,68 Hz, 0,735 ms en alto y de 0,0712 a 3,2844 V; Unicomp, 113,7 Hz y 0,70 ms (un paso de 100 µs).")]
    public void Estacion_a_150_kmh_el_pulso_de_DO_mide_lo_mismo_en_los_dos_motores()
    {
        if (SinNgspice()) return;
        // La onda del 49E (generador de archivo) entra por el deck como PWL: 50 ms de reposo y cuatro imanes. ngspice con paso de 10 µs
        // y la simulación en vivo con el suyo de 100 µs; a los dos los mide el mismo osciloscopio.
        var circuit = InstrumentsTests.EstacionConOnda("hall_150kmh.txt");
        const double stop = 0.05 + 0.0352, fine = 1e-5;
        var deck = SpiceExporter.Export(circuit, SpiceExportTests.Catalog, OpcionesEstacion with { TranStep = fine, TranStop = stop });
        string data = Path.Combine(Path.GetTempPath(), "unicomp-ngspice", $"tran-{Guid.NewGuid():N}.dat");
        NgspiceBench.Run(WithControl(deck.Text, "linearize v(do)\n" + NgspiceBench.WrdataCommand(data, "v(do)")));
        var ngspice = ScopeTrace.Measure([.. NgspiceBench.Written(data, ["v(do)"])["v(do)"].Select(p => p.Value)], fine)!;

        using var live = new LiveSimulation(SpiceExportTests.Catalog);
        live.Set(circuit);
        live.SetScopeNodes(live.Node(new("U3", "G27")));
        live.Advance(stop);
        var unicomp = ScopeTrace.Measure(live.Scope, 0, live.Step)!;
        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"DO a 150 km/h   ngspice: {ngspice.FrequencyHz:0.000} Hz, alto {ngspice.HighSeconds * 1000:0.000} ms, {ngspice.Vmin:0.0000} a {ngspice.Vmax:0.0000} V"));
        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"                Unicomp: {unicomp.FrequencyHz:0.000} Hz, alto {unicomp.HighSeconds * 1000:0.000} ms, {unicomp.Vmin:0.0000} a {unicomp.Vmax:0.0000} V"));
        Assert.Equal(ngspice.FrequencyHz!.Value, unicomp.FrequencyHz!.Value, ngspice.FrequencyHz.Value * 0.005);
        Assert.Equal(ngspice.HighSeconds!.Value, unicomp.HighSeconds!.Value, live.Step);
        Assert.Equal(ngspice.Vmax, unicomp.Vmax, 0.002);
        Assert.Equal(ngspice.Vmin, unicomp.Vmin, 0.002);
    }

    [Fact]
    public void RC_desde_cero_dentro_del_1_por_ciento_en_cada_instante()
    {
        if (SinNgspice()) return;
        // 1 kΩ · 100 nF: τ = 0,1 ms; se compara en 0,5τ, τ, 3τ y 5τ con paso τ/200.
        var c = SpiceExportTests.Montar(["V1 Bateria_9V_clip 5", "R1 Resistencia_1k", "C1 Ceramico_100nF"], "V1.VCC R1.1", "R1.2 C1.1", "C1.2 V1.GND");
        foreach (var (time, ngspice, unicomp) in Transitorio(c, new("C1", "1"), 5e-7, 6e-4, [5e-5, 1e-4, 3e-4, 5e-4]))
            Assert.True(Math.Abs(unicomp - ngspice) <= 0.01 * Math.Abs(ngspice), $"t = {time}: ngspice {ngspice}, Unicomp {unicomp}");
    }

    [Fact]
    public void Generador_triangular_exportado_es_un_triangulo_tambien_en_ngspice()
    {
        if (SinNgspice()) return;
        // ±1 V a 100 Hz sobre una resistencia: cero a T/4 y 3T/4, cresta a T/2 y valle a T.
        var c = SpiceExportTests.Montar(["V1 Bateria_9V_clip 5", "R1 Resistencia_1k"], "V1.VCC R1.1", "R1.2 V1.GND");
        c.Components[0] = c.Components[0] with { Signal = new SignalSpec(SignalShape.Triangle, 1, 0, 100) };
        foreach (var (time, ngspice, unicomp) in Transitorio(c, new("R1", "1"), 1e-5, 2e-2, [2.5e-3, 5e-3, 7.5e-3, 1e-2, 1.75e-2]))
            Assert.True(Math.Abs(unicomp - ngspice) <= 0.02, $"t = {time}: ngspice {ngspice}, Unicomp {unicomp}");
    }

    [Fact]
    public void Generador_senoidal_sobre_RC_dentro_del_1_por_ciento_de_la_amplitud()
    {
        if (SinNgspice()) return;
        // Seno de 2 V sobre 2,5 V a 1 kHz por el mismo paso bajo (corte a 1,6 kHz): atenúa y desfasa, así que mide el integrador con una fuente que no es continua.
        var c = SpiceExportTests.Montar(["V1 Bateria_9V_clip 5", "R1 Resistencia_1k", "C1 Ceramico_100nF"], "V1.VCC R1.1", "R1.2 C1.1", "C1.2 V1.GND");
        c.Components[0] = c.Components[0] with { Signal = new SignalSpec(SignalShape.Sine, 2, 2.5, 1000) };
        foreach (var (time, ngspice, unicomp) in Transitorio(c, new("C1", "1"), 1e-6, 3.1e-3, [2.1e-3, 2.25e-3, 2.4e-3, 2.6e-3, 2.75e-3, 2.9e-3, 3e-3]))
            Assert.True(Math.Abs(unicomp - ngspice) <= 0.02, $"t = {time}: ngspice {ngspice}, Unicomp {unicomp}");
    }
}
