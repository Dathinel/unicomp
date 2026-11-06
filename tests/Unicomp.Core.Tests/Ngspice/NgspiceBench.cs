using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Unicomp.Core.Simulation;

namespace Unicomp.Core.Tests.Ngspice;

/// <summary>
/// Acceso a ngspice en lote (docs/validacion-ngspice.md): la ruta viene de <c>UNICOMP_NGSPICE</c> y sin ella las
/// pruebas se omiten (<see cref="SkipIfMissing"/>), nunca fallan. Salida parseada: <c>print</c> da «nombre = valor»
/// en .op y <c>wrdata</c> da filas con pares (escala, valor) por vector en .tran.
/// </summary>
internal static class NgspiceBench
{
    private static readonly Regex Assignment = new(@"^(?<n>\S+)\s*=\s*(?<v>\S+)\s*$", RegexOptions.Compiled);

    public static string? ExePath =>
        Environment.GetEnvironmentVariable("UNICOMP_NGSPICE") is { } p && File.Exists(p) ? p : null;

    /// <summary>Sin ngspice la prueba no se omite con Skip (xUnit 2 no lo permite en caliente): vuelve vacía, como hacen ya las pruebas largas de SimulationTests con su variable de entorno.</summary>
    public static bool Available => ExePath is not null;

    private static string F(double v) => v.ToString("R", CultureInfo.InvariantCulture);

    /// <summary>Un circuito descrito una sola vez y montado en los dos motores, para que no diverjan por transcripción.</summary>
    internal sealed class Circuit
    {
        private readonly StringBuilder _deck = new();
        private readonly List<string> _models = [];
        private readonly List<(string Name, Element Element)> _probes = [];
        private int _r, _c, _l, _d, _q, _m, _v;

        public int Nodes { get; }
        public Simulator Sim { get; }
        /// <summary>Fuentes de tensión ngspice (v1, v2, vz…, también las internas del zener) con su elemento Unicomp, para comparar i(vN).</summary>
        public IReadOnlyList<(string Name, Element Element)> SourceProbes => _probes;

        public Circuit(int nodes)
        {
            Nodes = nodes;
            Sim = new Simulator(nodes) { Method = IntegrationMethod.Trapezoidal };
            _deck.AppendLine("* validacion Unicomp/ngspice");
            _deck.AppendLine(".options temp=26.85 tnom=26.85 gmin=1e-12 reltol=1e-6 abstol=1e-12 vntol=1e-9");
        }

        public Resistor AddResistor(int a, int b, double ohms)
        {
            var e = Sim.Add(new Resistor(a, b, ohms));
            _deck.AppendLine(FormattableString.Invariant($"R{++_r} {a} {b} {F(ohms)}"));
            return e;
        }

        public Capacitor AddCapacitor(int a, int b, double farads)
        {
            var e = Sim.Add(new Capacitor(a, b, farads));
            _deck.AppendLine(FormattableString.Invariant($"C{++_c} {a} {b} {F(farads)}"));
            return e;
        }

        public Inductor AddInductor(int a, int b, double henries)
        {
            var e = Sim.Add(new Inductor(a, b, henries));
            _deck.AppendLine(FormattableString.Invariant($"L{++_l} {a} {b} {F(henries)}"));
            return e;
        }

        private void VoltageLine(int a, int b, string value, Element element)
        {
            string name = $"V{++_v}";
            _probes.Add((name.ToLowerInvariant(), element));
            _deck.AppendLine(FormattableString.Invariant($"{name} {a} {b} {value}"));
        }

        public VoltageSource AddDc(int a, int b, double volts)
        {
            var e = Sim.Add(new VoltageSource(a, b, new Dc(volts)));
            VoltageLine(a, b, $"dc {F(volts)}", e);
            return e;
        }

        public Ammeter AddAmmeter(int a, int b)
        {
            var e = Sim.Add(new Ammeter(a, b));
            VoltageLine(a, b, "dc 0", e);
            return e;
        }

        public VoltageSource AddSine(int a, int b, double amplitude, double frequency)
        {
            var e = Sim.Add(new VoltageSource(a, b, new Sine(amplitude, frequency)));
            VoltageLine(a, b, $"sin(0 {F(amplitude)} {F(frequency)})", e);
            return e;
        }

        public Diode AddDiode(int a, int b)
        {
            var e = Sim.Add(new Diode(a, b));
            _deck.AppendLine(FormattableString.Invariant($"D{++_d} {a} {b} DUNI"));
            return e;
        }

        /// <summary>El IS y la N salen del propio elemento creado: si cambia la fórmula de <c>Diode.Led</c>, la validación la sigue.</summary>
        public Diode AddLed(int a, int b, LedColor color)
        {
            var led = Diode.Led(a, b, color);
            Sim.Add(led);
            string model = $"LED{color.ToString().ToUpperInvariant()}";
            _models.Add(FormattableString.Invariant($".model {model} D(IS={F(led.SaturationAmps)} N={F(led.Emission)} RS=0 CJO=0 TT=0)"));
            _deck.AppendLine(FormattableString.Invariant($"D{++_d} {a} {b} {model}"));
            return led;
        }

        public Bjt AddBjt(int c, int b, int e, bool pnp, double beta = 100)
        {
            var q = Sim.Add(new Bjt(c, b, e, pnp, beta));
            string model = $"{(pnp ? "PNP" : "NPN")}UNI{(beta == 100 ? "" : "B")}";
            if (beta != 100)
            {
                _models.Add($".model {model} {(pnp ? "PNP" : "NPN")}(IS=1e-14 BF={F(beta)} BR=1 VAF=0 RB=0 RC=0 RE=0 CJE=0 CJC=0 TF=0 TR=0)");
            }

            _deck.AppendLine(FormattableString.Invariant($"Q{++_q} {c} {b} {e} {model}"));
            return q;
        }

        public Mosfet AddMosfet(int d, int g, int s, bool pChannel, double threshold = 2)
        {
            var m = Sim.Add(new Mosfet(d, g, s, pChannel, threshold));
            string model = $"{(pChannel ? "PMOS" : "NMOS")}UNI{(threshold == 2 ? "" : "T")}";
            if (threshold != 2)
            {
                _models.Add($".model {model} {(pChannel ? "PMOS" : "NMOS")}(LEVEL=1 VTO={(pChannel ? "-" : "")}{F(threshold)} KP=0.1 LAMBDA=0.01 CGSO=0 CGDO=0 CBD=0 CBS=0)");
            }

            _deck.AppendLine(FormattableString.Invariant($"M{++_m} {d} {g} {s} {s} {model} W=1 L=1"));
            return m;
        }

        /// <summary>La misma partición que <see cref="Potentiometer"/> (con su mínimo de 1 mΩ por tramo).</summary>
        public Potentiometer AddPotentiometer(int a, int wiper, int b, double ohms, double position)
        {
            var e = Sim.Add(new Potentiometer(a, wiper, b, ohms, position));
            _deck.AppendLine(FormattableString.Invariant($"RP{++_r}A {a} {wiper} {F(Math.Max(ohms * position, 1e-3))}"));
            _deck.AppendLine(FormattableString.Invariant($"RP{_r}B {wiper} {b} {F(Math.Max(ohms * (1 - position), 1e-3))}"));
            return e;
        }

        /// <summary>El zener tal como lo cablea <c>CircuitAnalysis</c>: diodo normal A→K + rodilla K→interno con fuente Vz−0,7.</summary>
        public (Diode Forward, Zener Knee) AddZener(int k, int a, double volts)
        {
            var forward = Sim.Add(new Diode(a, k));
            var knee = Sim.Add(new Zener(k, a, volts));
            string ix = $"iz{++_d}";
            _deck.AppendLine(FormattableString.Invariant($"DK{ix} {k} {ix} DUNI"));
            _deck.AppendLine(FormattableString.Invariant($"DF{ix} {a} {k} DUNI"));
            string name = $"VZ{ix}";
            _probes.Add((name.ToLowerInvariant(), knee));
            _deck.AppendLine(FormattableString.Invariant($"{name} {ix} {a} dc {F(Math.Max(volts - 0.7, 0))}"));
            return (forward, knee);
        }

        /// <summary>El deck completo con las tarjetas de modelo del documento y el análisis pedido en .control.</summary>
        public string Deck(string control)
        {
            var sb = new StringBuilder(_deck.ToString());
            sb.AppendLine(".model DUNI D(IS=1e-14 N=1 RS=0 CJO=0 TT=0 BV=1e12 IBV=1e-3 EG=1.11 XTI=3)");
            sb.AppendLine(".model NPNUNI NPN(IS=1e-14 BF=100 BR=1 VAF=0 RB=0 RC=0 RE=0 CJE=0 CJC=0 TF=0 TR=0)");
            sb.AppendLine(".model PNPUNI PNP(IS=1e-14 BF=100 BR=1 VAF=0 RB=0 RC=0 RE=0 CJE=0 CJC=0 TF=0 TR=0)");
            sb.AppendLine(".model NMOSUNI NMOS(LEVEL=1 VTO=2 KP=0.1 LAMBDA=0.01 CGSO=0 CGDO=0 CBD=0 CBS=0)");
            sb.AppendLine(".model PMOSUNI PMOS(LEVEL=1 VTO=-2 KP=0.1 LAMBDA=0.01 CGSO=0 CGDO=0 CBD=0 CBS=0)");
            foreach (string m in _models) sb.AppendLine(m);
            sb.AppendLine(".control");
            sb.AppendLine(control);
            sb.AppendLine(".endc");
            sb.AppendLine(".end");
            return sb.ToString();
        }
    }

    /// <summary>El deck corrido en lote y la salida estándar; la carpeta temporal es la del usuario (sin espacios en esta máquina).</summary>
    private static (string StdOut, string WorkDir) Run(string deck)
    {
        string dir = Path.Combine(Path.GetTempPath(), "unicomp-ngspice");
        Directory.CreateDirectory(dir);
        string file = Path.Combine(dir, $"val-{Guid.NewGuid():N}.cir");
        File.WriteAllText(file, deck, new UTF8Encoding(false));
        var psi = new ProcessStartInfo(ExePath!, $"-b \"{file}\"")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = dir,
        };
        using var p = Process.Start(psi)!;
        string stdout = p.StandardOutput.ReadToEnd();
        p.StandardError.ReadToEnd();
        Assert.True(p.WaitForExit(30000), "ngspice no terminó en 30 s");
        // ngspice sale con código 1 aunque el análisis vaya bien; el resultado válido se comprueba al parsear la salida.
        Assert.Contains("No. of Data Rows", stdout, StringComparison.Ordinal);
        return (stdout, dir);
    }

    /// <summary>Resuelve el .op de los dos motores y devuelve lo pedido: tensiones de nodo, i(vN) y corrientes de dispositivo (@q1[ic]…).</summary>
    public static Dictionary<string, double> OperatingPoint(Circuit c, params string[] deviceVectors)
    {
        var vectors = new List<string>();
        for (int n = 1; n < c.Nodes; n++) vectors.Add($"v({n})");
        vectors.AddRange(c.SourceProbes.Select(p => $"i({p.Name})"));
        vectors.AddRange(deviceVectors);

        var (stdout, _) = Run(c.Deck($"op\nprint {string.Join(' ', vectors)}"));
        var values = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (string line in stdout.Split('\n'))
        {
            var m = Assignment.Match(line.Trim());
            if (m.Success && double.TryParse(m.Groups["v"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double v))
            {
                values[m.Groups["n"].Value] = v;
            }
        }

        foreach (string v in vectors)
        {
            Assert.True(values.ContainsKey(v), $"ngspice no devolvió {v}:\n{stdout}");
        }

        return values;
    }

    /// <summary>El transitorio con paso fijo de los dos motores: (tiempo, valores) por cada vector pedido, leído del wrdata.</summary>
    public static Dictionary<string, List<(double Time, double Value)>> Transient(Circuit c, double dt, double stop, params string[] vectors)
    {
        string dir = Path.Combine(Path.GetTempPath(), "unicomp-ngspice");
        string data = Path.Combine(dir, $"tran-{Guid.NewGuid():N}.dat");
        var (stdout, _) = Run(c.Deck($"tran {F(dt)} {F(stop)} 0 {F(dt)} uic\nwrdata {data} {string.Join(' ', vectors)}"));
        Assert.True(File.Exists(data), $"ngspice no escribió {data}:\n{stdout}");

        var series = vectors.ToDictionary(v => v, _ => new List<(double, double)>(), StringComparer.OrdinalIgnoreCase);
        foreach (string line in File.ReadLines(data))
        {
            string[] tokens = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length < vectors.Length * 2) continue;
            for (int k = 0; k < vectors.Length; k++)
            {
                if (double.TryParse(tokens[k * 2], NumberStyles.Float, CultureInfo.InvariantCulture, out double t)
                    && double.TryParse(tokens[k * 2 + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out double v))
                {
                    series[vectors[k]].Add((t, v));
                }
            }
        }

        return series;
    }

    /// <summary>El valor de una serie en el instante más cercano al pedido (ngspice adapta el paso por debajo del tope).</summary>
    public static double At(List<(double Time, double Value)> series, double time) =>
        series.MinBy(p => Math.Abs(p.Time - time)).Value;
}
