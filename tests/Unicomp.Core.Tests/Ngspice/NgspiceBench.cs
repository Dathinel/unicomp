// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Unicomp.Core.Simulation;

namespace Unicomp.Core.Tests.Ngspice;

/// <summary>
/// Acceso a ngspice en lote (docs/validacion-ngspice.md): la ruta viene de <c>UNICOMP_NGSPICE</c> y sin ella las
/// pruebas se omiten (<see cref="NgspiceFactAttribute"/>), nunca fallan. Salida parseada: <c>print</c> da «nombre = valor»
/// en .op y <c>wrdata</c> da filas con pares (escala, valor) por vector en .tran.
/// </summary>
internal static class NgspiceBench
{
    private static readonly Regex Assignment = new(@"^(?<n>\S+)\s*=\s*(?<v>\S+)\s*$", RegexOptions.Compiled);

    /// <summary>La ruta de la máquina de desarrollo, por si la variable no está puesta.</summary>
    private const string DefaultExe = @"D:\cosas uni\Micros\instalados\ngspice\Library\bin\ngspice_con.exe";

    public static string? ExePath =>
        (Environment.GetEnvironmentVariable("UNICOMP_NGSPICE") ?? DefaultExe) is { } p && File.Exists(p) ? p : null;

    public static bool Available => ExePath is not null;

    /// <summary>El motivo de la omisión si ngspice no está; null si está.</summary>
    public static string? Missing => Available ? null : "ngspice no está: pon la ruta de ngspice_con.exe en UNICOMP_NGSPICE";

    /// <summary>Carpeta de los macromodelos de los integrados (LM358_NS.lib, LM393_TI.lib).</summary>
    public static string Models => Environment.GetEnvironmentVariable("UNICOMP_SPICE_MODELOS") ?? @"D:\cosas uni\Sensores\estacion_meteorologica\simulacion\modelos";

    public static bool HasLm358 => Directory.Exists(Models) && Directory.EnumerateFiles(Models, "LM358*.lib").Any();

    private static string F(double v) => v.ToString("R", CultureInfo.InvariantCulture);

    /// <summary>Un circuito descrito una sola vez y montado en los dos motores, para que no diverjan por transcripción.</summary>
    internal sealed class Circuit
    {
        private readonly StringBuilder _deck = new();
        private readonly List<string> _models = [];
        private readonly List<(string Name, Element Element)> _probes = [];
        private int _r, _c, _l, _d, _q, _m, _v, _b;
        // Nodos internos del modelo ngspice (etapas de los behaviors) lejos de los externos del circuito.
        private int _sp = 89;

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
        public Zener AddZener(int k, int a, double volts)
        {
            var knee = Sim.Add(new Zener(k, a, volts));
            string ix = $"iz{++_d}";
            _deck.AppendLine(FormattableString.Invariant($"DK{ix} {k} {ix} DUNI"));
            _deck.AppendLine(FormattableString.Invariant($"DF{ix} {a} {k} DUNI"));
            string name = $"VZ{ix}";
            _probes.Add((name.ToLowerInvariant(), knee));
            _deck.AppendLine(FormattableString.Invariant($"{name} {ix} {a} dc {F(Math.Max(volts - 0.7, 0))}"));
            return knee;
        }

        /// <summary>El <see cref="Ldo"/> escrito en ngspice tal como lo estampa el motor: la corriente entregada a OUT es la
        /// misma función limitada (una fuente B), repetida como consumo por IN, más el reposo IN→GND.</summary>
        public Ldo AddLdo(int @in, int gnd, int @out, double drop = 2, double nominal = 5, double limitAmps = 1, double ohms = 0.2, double quiescentAmps = 5e-3)
        {
            var e = Sim.Add(new Ldo(@in, gnd, @out, drop, nominal, limitAmps, ohms, quiescentAmps));
            double g = 1 / ohms;
            string eReg = $"min(max(v({@in})-v({gnd})-{F(drop)},0),{F(nominal)})";
            string iDel = $"min(max({F(g)}*({eReg}-v({@out})+v({gnd})),-{F(limitAmps)}),{F(limitAmps)})";
            _deck.AppendLine(FormattableString.Invariant($"BD{++_b} {gnd} {@out} I = {iDel}"));
            _deck.AppendLine(FormattableString.Invariant($"BF{++_b} {@in} {gnd} I = {iDel}"));
            _deck.AppendLine(FormattableString.Invariant($"BQ{++_b} {@in} {gnd} I = {F(quiescentAmps)}*min(max(v({@in})-v({gnd}),0),0.5)/0.5"));
            return e;
        }

        /// <summary>El <see cref="Buck"/> en ngspice: misma fuente limitada hacia OUT+ y la carga de potencia Pout/(η·Vin) en IN.</summary>
        public Buck AddBuck(int nIn, int nInLow, int nOut, int nOutLow, double vset, double limitAmps, double drop = 1.2, double eff = 0.9, double ohms = 0.1)
        {
            var e = Sim.Add(new Buck(nIn, nInLow, nOut, nOutLow, vset, limitAmps, drop, eff, ohms));
            double g = 1 / ohms;
            string eReg = $"min(max(v({nIn})-v({nInLow})-{F(drop)},0),{F(vset)})";
            string iDel = $"min(max({F(g)}*({eReg}-v({nOut})+v({nOutLow})),-{F(limitAmps)}),{F(limitAmps)})";
            _deck.AppendLine(FormattableString.Invariant($"BD{++_b} {nOutLow} {nOut} I = {iDel}"));
            _deck.AppendLine(FormattableString.Invariant($"BI{++_b} {nIn} {nInLow} I = max({eReg}*({iDel}),0)/({F(eff)}*max(v({nIn})-v({nInLow}),1))"));
            return e;
        }

        /// <summary>Un <see cref="OpAmp"/> con el canal B a tierra en Unicomp: gm saturada (con su Vos) sobre R‖C, las dos uniones
        /// exponenciales que sujetan el nodo de ganancia a los rieles, etapa de salida que lo sigue detrás de su resistencia y
        /// consumo por VCC solo cuando excita. El canal en reposo también se escribe: su nodo de ganancia queda en el suelo y,
        /// con la salida a masa, sigue drenando corriente de VCC.</summary>
        public OpAmp AddOpAmp(int pos, int neg, int @out, int vcc, int gnd,
            double avol = 1e5, double poleHz = 10, double dropHi = 1.5, double dropLo = 0.01, double ohms = 50,
            double vos = 0, double knee = 1e-3, double inputRange = 0.1)
        {
            var e = Sim.Add(new OpAmp(pos, neg, @out, gnd, gnd, gnd, vcc, gnd, avol, poleHz, dropHi, dropLo, ohms, vos, 0, knee, inputRange));
            AddOpAmpChannel(pos, neg, @out, vcc, gnd, avol, poleHz, dropHi, dropLo, ohms, vos, knee, inputRange);
            AddOpAmpChannel(gnd, gnd, gnd, vcc, gnd, avol, poleHz, dropHi, dropLo, ohms, vos, knee, inputRange);
            return e;
        }

        private void AddOpAmpChannel(int pos, int neg, int @out, int vcc, int gnd,
            double avol, double poleHz, double dropHi, double dropLo, double ohms, double vos, double knee, double vSat)
        {
            int n0 = ++_sp, nOut = ++_sp;
            const double r = 1e8;
            double gm = avol / r, c = 1 / (2 * Math.PI * r * poleHz), g = 1 / ohms, iMax = gm * vSat;
            string vn = $"(v({n0})-v({gnd}))", top = $"max(v({vcc})-v({gnd})-{F(dropHi)},{F(dropLo)})";
            _deck.AppendLine(FormattableString.Invariant($"BG{++_b} {gnd} {n0} I = {F(gm)}*min(max(v({pos})+{F(vos)}-v({neg}),-{F(vSat)}),{F(vSat)})"));
            _deck.AppendLine(FormattableString.Invariant($"RG{++_b} {n0} {gnd} {F(r)}"));
            _deck.AppendLine(FormattableString.Invariant($"CG{++_b} {n0} {gnd} {F(c)}"));
            // Las sujeciones: exponenciales con el exponente acotado para que las vueltas de ngspice no desborden (en la solución queda por debajo de 0).
            _deck.AppendLine(FormattableString.Invariant($"BL{++_b} {gnd} {n0} I = {F(iMax)}*exp(min(({F(dropLo)}-{vn})/{F(knee)},40))"));
            _deck.AppendLine(FormattableString.Invariant($"BT{++_b} {n0} {gnd} I = {F(iMax)}*exp(min(({vn}-{top})/{F(knee)},40))"));
            _deck.AppendLine(FormattableString.Invariant($"BO{++_b} {nOut} {gnd} V = {vn}"));
            _deck.AppendLine(FormattableString.Invariant($"RO{++_b} {nOut} {@out} {F(ohms)}"));
            _deck.AppendLine(FormattableString.Invariant($"BH{++_b} {vcc} {gnd} I = max({F(g)}*({vn}-v({@out})+v({gnd})),0)"));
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

    /// <summary>Cita una ruta para la línea de órdenes del proceso (el argumento de -b).</summary>
    public static string QuotePath(string path) =>
        "\"" + path.Replace("\"", "\\\"") + "\"";

    /// <summary>
    /// La orden wrdata con solo el nombre del archivo: ngspice toma las comillas como parte del nombre y parte la ruta en
    /// los espacios, así que escribe relativo a su carpeta de trabajo (la temporal de <see cref="Run"/>).
    /// </summary>
    public static string WrdataCommand(string dataPath, params string[] vectors) =>
        WrdataCommand(dataPath, (IEnumerable<string>)vectors);

    public static string WrdataCommand(string dataPath, IEnumerable<string> vectors) =>
        $"wrdata {Path.GetFileName(dataPath)} {string.Join(' ', vectors)}";

    /// <summary>El deck corrido en lote y la salida estándar.</summary>
    internal static (string StdOut, string WorkDir) Run(string deck)
    {
        string dir = Path.Combine(Path.GetTempPath(), "unicomp-ngspice");
        Directory.CreateDirectory(dir);
        string file = Path.Combine(dir, $"val-{Guid.NewGuid():N}.cir");
        File.WriteAllText(file, deck, new UTF8Encoding(false));
        var psi = new ProcessStartInfo(ExePath ?? throw new InvalidOperationException(Missing), $"-b {QuotePath(file)}")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = dir,
        };
        using var p = Process.Start(psi)!;
        // Las dos tuberías se vacían a la vez: un deck que no converge llena la de errores y, leyendo una tras otra, se quedaba colgado para siempre.
        var reading = p.StandardOutput.ReadToEndAsync();
        var errors = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(30000))
        {
            p.Kill(true);
            Assert.Fail("ngspice no terminó en 30 s");
        }
        string stdout = reading.Result;
        _ = errors.Result;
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

        return Printed(Run(c.Deck($"op\nprint {string.Join(' ', vectors)}")).StdOut, vectors);
    }

    /// <summary>Los «nombre = valor» que deja <c>print</c> en la salida; exige que estén todos los vectores pedidos.</summary>
    internal static Dictionary<string, double> Printed(string stdout, IEnumerable<string> vectors)
    {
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

    /// <summary>El punto de trabajo de los dos motores cara a cara: tensiones de todos los nodos externos, corrientes de
    /// las fuentes y las sondas extra, con el criterio del documento (0,1 % o 1 µV / 1 nA).</summary>
    internal static void CompareOp(Circuit c, params (string Vector, Func<double> Unicomp)[] extras)
    {
        var refValues = OperatingPoint(c, extras.Select(e => e.Vector).ToArray());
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
    internal static void Close(double expected, double actual, string name, double abs = 1e-6) =>
        Assert.True(Math.Abs(expected - actual) <= Math.Max(1e-3 * Math.Abs(expected), abs),
            $"{name}: ngspice={expected:0.#########} Unicomp={actual:0.#########} (Δ {Math.Abs(expected - actual):0.#########})");

    /// <summary>El transitorio con paso fijo de los dos motores: (tiempo, valores) por cada vector pedido, leído del wrdata.</summary>
    public static Dictionary<string, List<(double Time, double Value)>> Transient(Circuit c, double dt, double stop, params string[] vectors)
    {
        string dir = Path.Combine(Path.GetTempPath(), "unicomp-ngspice");
        string data = Path.Combine(dir, $"tran-{Guid.NewGuid():N}.dat");
        var (stdout, _) = Run(c.Deck($"tran {F(dt)} {F(stop)} 0 {F(dt)} uic\n{WrdataCommand(data, vectors)}"));
        Assert.True(File.Exists(data), $"ngspice no escribió {data}:\n{stdout}");
        return Written(data, vectors);
    }

    /// <summary>Las series de un archivo de <c>wrdata</c>: pares (escala, valor) por vector en cada fila.</summary>
    internal static Dictionary<string, List<(double Time, double Value)>> Written(string data, string[] vectors)
    {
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
