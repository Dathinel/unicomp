// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Catalog;

namespace Unicomp.Core.Simulation;

/// <summary>Etapa de salida Thevenin: V(Out)−V(Low) = E detrás de la conductancia G. E = c0 + m·(V(p)−V(q)): la parte afín se
/// sella como transconductancia en la matriz y la constante c0 como fuente de corriente (Norton) en el vector. Con c0 = 0 y
/// m = 1 equivale a una resistencia al riel (p,q); con m = 0 es una fuente detrás de una resistencia.</summary>
internal sealed class Driver(int @out, int low)
{
    public readonly int Out = @out, Low = low;
    private double _g, _c0, _m;
    private int _p, _q;
    private double _ieq;
    // Consumo reinyectado por StampFeed: el a→b queda guardado para sellar la parte constante en StampRhs.
    private int _feedA, _feedB;
    private bool _feed;

    /// <summary>E fectiva vista en el último sello (V); para corriente y avisos.</summary>
    public double Level { get; private set; }

    public void Stamp(Stamper s, double g, double c0 = 0, int p = 0, int q = 0, double m = 0)
    {
        _g = g; _c0 = c0; _m = m; _p = p; _q = q; _feed = false;
        s.Conductance(Out, Low, g);
        if (m != 0) s.Transconductance(Out, Low, p, q, -g * m);
        Level = c0 + m * (s.V(p) - s.V(q));
        _ieq = g * c0;
    }

    /// <summary>Alta impedancia: solo la conductancia de abierto.</summary>
    public void StampOff(Stamper s) => Stamp(s, Switch.OpenConductance);

    public void StampRhs(Stamper s)
    {
        // Con el circuito apagado (óhmetro) la etapa es solo su resistencia: la fuente interna no cuenta, como las de tensión.
        if (s.Mode == AnalysisMode.Resistance) return;
        if (_ieq != 0) s.CurrentFlow(Low, Out, _ieq);
        if (_feed) s.CurrentFlow(_feedA, _feedB, _ieq);
    }

    /// <summary>Sella en a→b la misma corriente que el driver entrega a Out: el elemento real toma ese consumo del nodo a
    /// (VCC, VS, IN…), no del plano de masa por el que vuelve el driver. Sin este sello los pines de alimentación solo
    /// verían la corriente de reposo. La parte constante la emite <see cref="StampRhs"/>.</summary>
    public void StampFeed(Stamper s, int a, int b)
    {
        _feedA = a; _feedB = b; _feed = true;
        if (_m != 0) s.Transconductance(a, b, _p, _q, _g * _m);
        s.Transconductance(a, b, Out, Low, -_g);
    }

    /// <summary>Corriente que entrega el driver al nodo Out en la solución (positiva sale del driver).</summary>
    public double Delivered(Stamper s) => _g * (_c0 + _m * (s.V(_p) - s.V(_q)) - (s.V(Out) - s.V(Low)));

    /// <summary>Suma a <paramref name="amps"/> (un valor por terminal del elemento) lo que este driver hace entrar por cada uno: lo
    /// entregado sale por <paramref name="out"/> y entra por <paramref name="low"/> o, con el consumo reinyectado, por <paramref name="feed"/>.</summary>
    public void Terminals(Stamper s, double[] amps, int @out, int low, int feed)
    {
        double d = Delivered(s);
        amps[@out] -= d;
        amps[_feed ? feed : low] += d;
    }
}

/// <summary>Registro de los behaviors del catálogo (electrical.behavior): cada uno estampa los elementos del modelo real
/// del módulo, con los pines pedidos por NOMBRE (los DIP llevan "1".."16"). Un behavior desconocido o un pin que falta deja
/// el módulo inerte, como antes, en vez de romper la simulación.</summary>
public static class ModuleBehaviors
{
    /// <summary>instance es la pieza colocada: su cursor (Position) y su estímulo (Stimulus) entran al modelo; con null, los del catálogo.</summary>
    public static Element? Create(ComponentDefinition def, Func<string, int> pin, double value, Circuit.ComponentInstance? instance = null)
    {
        try
        {
            var e = def.Electrical;
            int ByRole(PinRole role) => pin(def.Pins.First(p => p.Role == role).Name);
            return e.Behavior switch
            {
                "rgb-led" => new RgbLed(pin("R"), pin("G"), pin("B"), pin("C"), Amps(def)),
                "seven-segment" => new SevenSegment(pin("3"), pin("1"), pin("2"), pin("4"), pin("5"), pin("6"), pin("7"), pin("9"), pin("10"), Amps(def)),
                "ldo" => new Ldo(pin("IN"), pin("GND"), pin("OUT"), nominal: def.Electrical.Value > 0 ? def.Electrical.Value : 5,
                    limitAmps: def.Electrical.MaxCurrent > 0 ? def.Electrical.MaxCurrent : 1),
                "buck" => new Buck(pin("IN+"), pin("IN-"), pin("OUT+"), pin("OUT-"), value > 0 ? value : 5, def.Electrical.MaxCurrent),
                "schmitt-inverter" => new SchmittInverters(pin("14"), pin("7"),
                    [pin("1"), pin("3"), pin("5"), pin("9"), pin("11"), pin("13")], [pin("2"), pin("4"), pin("6"), pin("8"), pin("10"), pin("12")]),
                "xor-gate" => new XorGates(pin("14"), pin("7"),
                    [(pin("1"), pin("2"), pin("3")), (pin("4"), pin("5"), pin("6")), (pin("9"), pin("10"), pin("8")), (pin("12"), pin("13"), pin("11"))]),
                "optocoupler" => new Optocouplers(pin("GND"), [(pin("IN1"), pin("OUT1")), (pin("IN2"), pin("OUT2"))]),
                "level-shifter" => new LevelShifter(pin("LV"), pin("HV"), [.. Enumerable.Range(1, 4).Select(k => (pin($"LV{k}"), pin($"HV{k}")))]),
                "hbridge" => HBridgeFor(def, pin),
                "timer555" => new Timer555(pin("8"), pin("1"), pin("2"), pin("3"), pin("4"), pin("5"), pin("6"), pin("7")),
                "opamp" => OpAmpFor(def, pin),
                // DIP8 de dos canales como el op-amp: A = 3+/2−/1out, B = 5+/6−/7out; 8 = VCC, 4 = GND.
                "comparator" => new Comparator(pin("8"), pin("4"), [(pin("3"), pin("2"), pin("1")), (pin("5"), pin("6"), pin("7"))],
                    e.Param("vos", 0), e.Param("ron", 40), e.Param("response", 0), e.Param("ib", 0), e.Param("iq", 0), sinkAmps: e.Param("isink", 0)),
                "hall-module" => new HallModule(pin("AO"), pin("G"), pin("+"), pin("DO"), pin("CURSOR"), e,
                    instance?.Position, SensorModels.Stimulus(def, instance)),
                // El 49E suelto (SS49E): el mismo sensor que el del KY-024, sin comparador ni trimmer.
                "hall-linear" => new HallSensor(pin("OUT"), ByRole(PinRole.Ground), pin("VCC"), e.Param("rout", 150), e.Param("null", 0.5),
                    e.Param("dip", 0.1266), e.Param("width", 0.1203), e.Param("swing", 0.21)) { Stimulus = SensorModels.Stimulus(def, instance) },
                // Micrófono analógico (F6): sensibilidad de la cápsula (V/Pa), ganancia del módulo y polarización a VCC/2.
                "microphone" => new Microphone(pin("OUT"), ByRole(PinRole.Ground), pin("VCC"), e.Param("sens", 0.0063), e.Param("gain", 25),
                    e.Param("rout", 100), e.Param("bias", 0.5), e.Param("margin", 0.1)) { Stimulus = SensorModels.Stimulus(def, instance) },
                "hall-switch-module" => new HallSwitchModule(pin("S"), ByRole(PinRole.Ground), pin("+"), e, SensorModels.Stimulus(def, instance)),
                "module-load" => new ModuleLoad(ByRole(PinRole.PowerIn), ByRole(PinRole.Ground),
                    [.. def.Pins.Where(p => p.Role == PinRole.Bidirectional).Select(p => pin(p.Name))], e.Param("iq", 0), e.Param("pullup", 0)),
                _ => null,
            };
        }
        // Un pin que falta (por nombre o por papel) deja el módulo inerte.
        catch (Exception x) when (x is KeyNotFoundException or InvalidOperationException) { return null; }
    }

    private static double Amps(ComponentDefinition def) => def.Electrical.MaxCurrent > 0 ? def.Electrical.MaxCurrent : 0.02;

    private static HBridge HBridgeFor(ComponentDefinition def, Func<string, int> pin) => (def.Source?.Component ?? def.Id) switch
    {
        // L298N: VS en "12V", salidas bipolares (caída ~1,35/1,2 V), entradas TTL (~2 V) y regulador auxiliar de 5 V.
        "L298N" => new HBridge(pin("12V"), pin("GND"), vcc: -1, stby: -1, aux: pin("5V"),
            [new(pin("ENA"), -1, pin("IN1"), pin("IN2"), pin("OUT1"), pin("OUT2")), new(pin("ENB"), -1, pin("IN3"), pin("IN4"), pin("OUT3"), pin("OUT4"))],
            satHi: 1.35, satLo: 1.2, ohms: 0.5, limitAmps: def.Electrical.MaxCurrent, inputVolts: 2.0, HBridgeStyle.Bipolar),
        // L293D (DIP16): VM en el pin 8, VCC lógica en el 16, EN en 1 y 9; GND unido por bonds (4,5,12,13).
        "L293D" => new HBridge(pin("8"), pin("4"), vcc: pin("16"), stby: -1, aux: -1,
            [new(pin("1"), -1, pin("2"), pin("7"), pin("3"), pin("6")), new(pin("9"), -1, pin("10"), pin("15"), pin("11"), pin("14"))],
            satHi: 1.3, satLo: 1.5, ohms: 0.5, limitAmps: def.Electrical.MaxCurrent, inputVolts: 2.0, HBridgeStyle.Bipolar, logicMinVolts: 4.5),
        // TB6612FNG: MOSFET (rdsOn ~0,5 Ω, sin caída fija), STBY y un PWM por canal; umbral CMOS 0,5·VCC.
        "TB6612FNG" => new HBridge(pin("VM"), pin("GND_L"), vcc: pin("VCC"), stby: pin("STBY"), aux: -1,
            [new(-1, pin("PWMA"), pin("AIN1"), pin("AIN2"), pin("AO1"), pin("AO2")), new(-1, pin("PWMB"), pin("BIN1"), pin("BIN2"), pin("BO1"), pin("BO2"))],
            satHi: 0, satLo: 0, ohms: 0.5, limitAmps: def.Electrical.MaxCurrent, inputVolts: -1, HBridgeStyle.Tb6612),
        _ => throw new KeyNotFoundException($"hbridge sin mapa de pines para {def.Id}"),
    };

    /// <summary>DIP8 de dos canales: A = 3+/2−/1out, B = 5+/6−/7out; 8 = VCC, 4 = GND. Lo que separa un LM358 de un MCP6002
    /// (excursión, offset, polarización, slew, consumo) viene en <c>electrical.params</c>; sin ellos queda el op-amp genérico.</summary>
    private static OpAmp OpAmpFor(ComponentDefinition def, Func<string, int> pin)
    {
        var e = def.Electrical;
        double avol = e.Param("avol", 1e5), gbw = e.Param("gbw", 1e6);
        return new OpAmp(pin("3"), pin("2"), pin("1"), pin("5"), pin("6"), pin("7"), pin("8"), pin("4"),
            avol, gbw / avol, e.Param("dropHi", 1.5), e.Param("dropLo", 0.01), e.Param("rout", 50), e.Param("vos", 0), e.Param("ib", 0),
            e.Param("knee", 1e-3), e.Param("slew", 2 * Math.PI * gbw * 0.1) / (2 * Math.PI * gbw), e.Param("iq", 0),
            e.Param("iab", 0), e.Param("isc", 0), e.Param("isink", 0), e.Param("iclamp", 0), e.Param("vpair", 0));
    }
}

/// <summary>LED RGB de cátodo común: un LED real por canal (Vf rojo 2,0 / verde 2,1 / azul 3,0 V) con quemado por corriente.</summary>
public sealed class RgbLed : Composite
{
    private readonly double _maxAmps;

    public RgbLed(int r, int g, int b, int cathode, double maxAmps = 0.02) : base(r, g, b, cathode) => _maxAmps = maxAmps;

    /// <summary>Partes en el orden R, G, B.</summary>
    protected override Element[] CreateParts(int internalStart) =>
    [
        Diode.Led(Nodes[0], Nodes[3], 2.0, _maxAmps),
        Diode.Led(Nodes[1], Nodes[3], 2.1, _maxAmps),
        Diode.Led(Nodes[2], Nodes[3], 3.0, _maxAmps),
    ];

    internal override double?[] TerminalCurrents() => [.. Parts.Select(p => (double?)p.Current), -Current];

    internal override void Accept(Stamper s)
    {
        base.Accept(s);
        Current = 0;
        Power = 0;
        foreach (var p in Parts) { Current += p.Current; Power += p.Power; }
    }
}

/// <summary>Display de 7 segmentos + punto de ánodo común (pins 3 y 8 puenteados por bonds): un LED de 2,0 V por segmento.</summary>
public sealed class SevenSegment : Composite
{
    private readonly double _maxAmps;

    /// <summary>Nodos: com, y los cátodos en el orden E, D, C, DP, B, A, F, G (pinout real del 5611).</summary>
    public SevenSegment(int com, int e, int d, int c, int dp, int b, int a, int f, int g, double maxAmps = 0.02)
        : base(com, e, d, c, dp, b, a, f, g) => _maxAmps = maxAmps;

    /// <summary>Partes en el orden E, D, C, DP, B, A, F, G.</summary>
    protected override Element[] CreateParts(int internalStart) =>
    [
        Diode.Led(Nodes[0], Nodes[1], 2.0, _maxAmps), Diode.Led(Nodes[0], Nodes[2], 2.0, _maxAmps),
        Diode.Led(Nodes[0], Nodes[3], 2.0, _maxAmps), Diode.Led(Nodes[0], Nodes[4], 2.0, _maxAmps),
        Diode.Led(Nodes[0], Nodes[5], 2.0, _maxAmps), Diode.Led(Nodes[0], Nodes[6], 2.0, _maxAmps),
        Diode.Led(Nodes[0], Nodes[7], 2.0, _maxAmps), Diode.Led(Nodes[0], Nodes[8], 2.0, _maxAmps),
    ];

    internal override double?[] TerminalCurrents() => [Current, .. Parts.Select(p => (double?)-p.Current)];

    internal override void Accept(Stamper s)
    {
        base.Accept(s);
        Current = 0;
        Power = 0;
        foreach (var p in Parts) { Current += p.Current; Power += p.Power; }
    }
}

/// <summary>Regulador lineal tipo 7805: OUT = clamp(V(IN)−caída, 0, nominal) detrás de la resistencia de regulación, con
/// límite de corriente y consumo en vacío desde IN. La curva de tensión se decide por iteración (rodilla continua); el límite
/// se decide al aceptar el paso y se sella como fuente de corriente pura: una fuente conmutable dentro de Newton oscilaría.
/// Simplificación: con OUT por encima de la curva el driver la hunde con la misma resistencia (el 7805 real apenas hunde).
/// Nodos: IN, GND, OUT.</summary>
public sealed class Ldo(int @in, int gnd, int @out, double drop = 2, double nominal = 5, double limitAmps = 1, double ohms = 0.2, double quiescentAmps = 5e-3)
    : Element(@in, gnd, @out)
{
    private readonly Driver _out = new(@out, gnd);
    private readonly double[] _amps = new double[3];
    private double _ieqQ;
    private const double QuiescentVolts = 0.5;
    // Recorte: 0 normal, ±1 entregando/absorbiendo limitAmps como fuente pura.
    private int _limited;
    /// <summary>La salida está en su corriente máxima (entregando o absorbiendo): la vigila el detector de cortos.</summary>
    public bool AtLimit => _limited != 0;

    internal override bool IsNonlinear => true;

    internal override void StampMatrix(Stamper s)
    {
        double vIn = s.V(Nodes[0]) - s.V(Nodes[1]), g = 1 / ohms;
        // En vacío drena Iq desde IN; por debajo de Vq se comporta como la resistencia equivalente (continuo en Vq).
        if (vIn >= QuiescentVolts) _ieqQ = quiescentAmps;
        else { _ieqQ = 0; s.Conductance(Nodes[0], Nodes[1], quiescentAmps / QuiescentVolts); }
        if (_limited != 0) { _out.StampOff(s); return; }
        double e = Math.Clamp(vIn - drop, 0, nominal);
        if (e == vIn - drop) _out.Stamp(s, g, -drop, Nodes[0], Nodes[1], 1); // zona dropout: sigue a IN
        else _out.Stamp(s, g, e);                                           // regulando o apagado
        _out.StampFeed(s, Nodes[0], Nodes[1]); // la corriente de carga entra por IN, no por GND
    }

    internal override void StampRhs(Stamper s)
    {
        if (s.Mode == AnalysisMode.Resistance) return;
        _out.StampRhs(s);
        if (_ieqQ != 0) s.CurrentFlow(Nodes[0], Nodes[1], _ieqQ);
        if (_limited > 0) s.CurrentFlow(Nodes[0], Nodes[2], limitAmps);      // IN → OUT, como el paso real
        else if (_limited < 0) s.CurrentFlow(Nodes[2], Nodes[1], limitAmps); // OUT → GND
    }

    internal override void Accept(Stamper s)
    {
        double vIn = s.V(Nodes[0]) - s.V(Nodes[1]), vOut = s.V(Nodes[2]) - s.V(Nodes[1]), g = 1 / ohms;
        // Por terminal, con lo sellado en este paso (antes de decidir el recorte del siguiente): carga IN → OUT y reposo IN → GND.
        Array.Clear(_amps);
        _out.Terminals(s, _amps, 2, 1, 0);
        double rest = _ieqQ != 0 ? quiescentAmps : quiescentAmps / QuiescentVolts * vIn;
        _amps[0] += rest + Math.Max(_limited, 0) * limitAmps;
        _amps[1] -= rest - Math.Min(_limited, 0) * limitAmps;
        _amps[2] -= _limited * limitAmps;
        // Se activa por la corriente realmente entregada; se mantiene mientras la no limitada seguiría por encima.
        double e = Math.Clamp(vIn - drop, 0, nominal), iEst = g * (e - vOut);
        int limited = _limited != 0
            ? (iEst > limitAmps ? 1 : iEst < -limitAmps ? -1 : 0)
            : (_out.Delivered(s) > limitAmps ? 1 : _out.Delivered(s) < -limitAmps ? -1 : 0);
        if (limited != _limited) { _limited = limited; Invalidate(); }
        double iLoad = _limited != 0 ? _limited * limitAmps : _out.Delivered(s);
        double iq = vIn >= QuiescentVolts ? quiescentAmps : quiescentAmps / QuiescentVolts * Math.Max(vIn, 0);
        Current = iLoad + iq; // lo que entra por IN
        Power = vIn * iq + (vIn - vOut) * iLoad;
    }

    internal override double?[] TerminalCurrents() => Known(_amps);
}

/// <summary>Buck ideal: OUT = min(Vset, V(IN)−1,2) detrás de su resistencia, con el mismo recorte por paso que el LDO; la
/// entrada absorbe Pout/(η·Vin) con η = 0,9 evaluado al aceptar el paso anterior. Sin rizado ni conmutación. Nodos: IN+, IN−, OUT+, OUT−.</summary>
public sealed class Buck(int nIn, int nInLow, int nOut, int nOutLow, double vset, double limitAmps, double drop = 1.2, double eff = 0.9, double ohms = 0.1)
    : Element(nIn, nInLow, nOut, nOutLow)
{
    private readonly Driver _out = new(nOut, nOutLow);
    private readonly double[] _amps = new double[4];
    private double _ieqIn;
    private int _limited;
    /// <summary>La salida está en su corriente máxima (entregando o absorbiendo): la vigila el detector de cortos.</summary>
    public bool AtLimit => _limited != 0;

    internal override bool IsNonlinear => true;

    internal override void StampMatrix(Stamper s)
    {
        if (_limited != 0) { _out.StampOff(s); return; }
        double vIn = s.V(Nodes[0]) - s.V(Nodes[1]), g = 1 / ohms;
        double e = Math.Clamp(vIn - drop, 0, vset);
        if (e == vIn - drop) _out.Stamp(s, g, -drop, Nodes[0], Nodes[1], 1);
        else _out.Stamp(s, g, e);
    }

    internal override void StampRhs(Stamper s)
    {
        if (s.Mode == AnalysisMode.Resistance) return;
        _out.StampRhs(s);
        if (_ieqIn != 0) s.CurrentFlow(Nodes[0], Nodes[1], _ieqIn);
        if (_limited > 0) s.CurrentFlow(Nodes[3], Nodes[2], limitAmps);      // OUT− → OUT+
        else if (_limited < 0) s.CurrentFlow(Nodes[2], Nodes[3], limitAmps);
    }

    internal override void Accept(Stamper s)
    {
        double vIn = s.V(Nodes[0]) - s.V(Nodes[1]), vOut = s.V(Nodes[2]) - s.V(Nodes[3]), g = 1 / ohms;
        // Por terminal, con lo sellado en este paso: la entrada absorbe por IN+ y la salida entrega de OUT− a OUT+.
        Array.Clear(_amps);
        _out.Terminals(s, _amps, 2, 3, 3);
        _amps[0] += _ieqIn;
        _amps[1] -= _ieqIn;
        _amps[2] -= _limited * limitAmps;
        _amps[3] += _limited * limitAmps;
        double e = Math.Clamp(vIn - drop, 0, vset), iEst = g * (e - vOut);
        int limited = _limited != 0
            ? (iEst > limitAmps ? 1 : iEst < -limitAmps ? -1 : 0)
            : (_out.Delivered(s) > limitAmps ? 1 : _out.Delivered(s) < -limitAmps ? -1 : 0);
        if (limited != _limited) { _limited = limited; Invalidate(); }
        double iLoad = _limited != 0 ? _limited * limitAmps : _out.Delivered(s);
        double pOut = Math.Max(e * iLoad, 0);
        _ieqIn = pOut / (eff * Math.Max(vIn, 1)); // lo que absorberá por IN+ en el próximo paso
        Current = _ieqIn;
        Power = vIn * Current - vOut * iLoad;
    }

    internal override double?[] TerminalCurrents() => Known(_amps);
}

/// <summary>Seis inversores con disparador Schmitt (74HC14): VT+ = 0,55·Vcc, VT− = 0,35·Vcc; salida a riel detrás de ~50 Ω.
/// Nodos: VCC, GND, entradas…, salidas…</summary>
public sealed class SchmittInverters(int vcc, int gnd, int[] ins, int[] outs, double ohms = 50) : Element([vcc, gnd, .. ins, .. outs])
{
    private readonly Driver[] _outs = outs.Select(o => new Driver(o, gnd)).ToArray();
    // Al arrancar con las entradas en 0 la salida real es alta: coherente con el primer estado.
    private readonly bool[] _high = ins.Select(_ => true).ToArray();
    private readonly double[] _amps = new double[2 + ins.Length + outs.Length];

    internal override void StampMatrix(Stamper s)
    {
        for (int i = 0; i < _outs.Length; i++)
        {
            if (_high[i]) { _outs[i].Stamp(s, 1 / ohms, 0, Nodes[0], Nodes[1], 1); _outs[i].StampFeed(s, Nodes[0], Nodes[1]); }
            else _outs[i].Stamp(s, 1 / ohms);
        }
    }

    internal override void StampRhs(Stamper s) { foreach (var d in _outs) d.StampRhs(s); }

    internal override void Accept(Stamper s)
    {
        double vccV = s.V(Nodes[0]) - s.V(Nodes[1]);
        bool changed = false;
        Current = 0;
        Array.Clear(_amps);
        for (int i = 0; i < _outs.Length; i++)
        {
            _outs[i].Terminals(s, _amps, 2 + ins.Length + i, 1, 0);
            double vIn = s.V(ins[i]) - s.V(Nodes[1]);
            // Inversor: en alto aguanta hasta VT+; en bajo no vuelve hasta VT− (histéresis).
            bool high = vIn < (_high[i] ? 0.55 : 0.35) * vccV;
            changed |= high != _high[i];
            _high[i] = high;
            Current += Math.Abs(_outs[i].Delivered(s));
        }
        Power = vccV * Current;
        if (changed) Invalidate();
    }

    internal override double?[] TerminalCurrents() => Known(_amps);
}

/// <summary>Cuatro XOR (74HC86): umbral ~0,45·Vcc por entrada; salida a riel detrás de ~50 Ω. Nodos: VCC, GND.</summary>
public sealed class XorGates(int vcc, int gnd, (int A, int B, int Y)[] gates, double ohms = 50) : Element([vcc, gnd, .. gates.SelectMany(g => new[] { g.A, g.B, g.Y })])
{
    private readonly (int A, int B, int Y)[] _gates = gates;
    private readonly Driver[] _outs = gates.Select(g => new Driver(g.Y, gnd)).ToArray();
    private readonly bool[] _high = new bool[gates.Length];
    private readonly double[] _amps = new double[2 + 3 * gates.Length];

    internal override void StampMatrix(Stamper s)
    {
        for (int i = 0; i < _outs.Length; i++)
        {
            if (_high[i]) { _outs[i].Stamp(s, 1 / ohms, 0, Nodes[0], Nodes[1], 1); _outs[i].StampFeed(s, Nodes[0], Nodes[1]); }
            else _outs[i].Stamp(s, 1 / ohms);
        }
    }

    internal override void StampRhs(Stamper s) { foreach (var d in _outs) d.StampRhs(s); }

    internal override void Accept(Stamper s)
    {
        double th = 0.45 * (s.V(Nodes[0]) - s.V(Nodes[1]));
        bool changed = false;
        Current = 0;
        Array.Clear(_amps);
        for (int i = 0; i < _gates.Length; i++)
        {
            _outs[i].Terminals(s, _amps, 4 + 3 * i, 1, 0);
            bool a = s.V(_gates[i].A) - s.V(Nodes[1]) > th, b = s.V(_gates[i].B) - s.V(Nodes[1]) > th;
            changed |= (a ^ b) != _high[i];
            _high[i] = a ^ b;
            Current += Math.Abs(_outs[i].Delivered(s));
        }
        Power = (s.V(Nodes[0]) - s.V(Nodes[1])) * Current;
        if (changed) Invalidate();
    }

    internal override double?[] TerminalCurrents() => Known(_amps);
}

/// <summary>Salida del optoacoplador: drena a GND con ~80 Ω cuando la entrada supera su umbral (~1,25 V tras la resistencia
/// serie, unos 3 mA por el LED interno); si no, alta impedancia. Se evalúa cada iteración: el lado de salida no realimenta
/// la entrada. Nodos: entrada, salida, masa.</summary>
public sealed class OptoSwitch(int @in, int @out, int low, double threshold = 1.25, double ohmsOn = 80) : Element(@in, @out, low)
{
    private bool _on;
    public bool On => _on;
    internal override bool IsNonlinear => true;

    internal override void StampMatrix(Stamper s)
    {
        _on = s.V(Nodes[0]) - s.V(Nodes[2]) > threshold;
        s.Conductance(Nodes[1], Nodes[2], _on ? 1 / ohmsOn : Switch.OpenConductance);
    }

    internal override void Accept(Stamper s)
    {
        double g = _on ? 1 / ohmsOn : Switch.OpenConductance;
        Current = (s.V(Nodes[1]) - s.V(Nodes[2])) * g;
        Power = (s.V(Nodes[1]) - s.V(Nodes[2])) * Current;
    }

    internal override double?[] TerminalCurrents() => [0, Current, -Current];
}

/// <summary>Dos canales de optoacoplador (PC817): entrada LED (Vf 1,15 V) con su resistencia serie de 68 Ω y salida que
/// drena a GND al encender el LED. Simplificación: umbral de corriente de entrada en vez del CTR. Nodos: GND, (IN,OUT)…</summary>
/// <summary>
/// El conversor de nivel bidireccional de BSS138 (nota AN10441 de NXP): por canal, un MOSFET N con la puerta en LV, la fuente en el lado
/// bajo y el drenador en el alto, su diodo de cuerpo y los pull-ups de 10 kΩ a LV y a HV. Quien tira del lado bajo hace conducir al
/// MOSFET; quien tira del lado alto baja el bajo por el diodo y el MOSFET acaba de bajarlo. Partes por canal: (Rl, Rh, M, D).
/// </summary>
public sealed class LevelShifter(int lv, int hv, (int Low, int High)[] channels) : Composite([lv, hv, .. channels.SelectMany(c => new[] { c.Low, c.High })])
{
    private readonly (int Low, int High)[] _channels = channels;

    protected override Element[] CreateParts(int internalStart)
    {
        var parts = new List<Element>();
        foreach (var (low, high) in _channels)
        {
            parts.Add(new Resistor(Nodes[0], low, 10_000));
            parts.Add(new Resistor(Nodes[1], high, 10_000));
            // BSS138: umbral de 1,3 V típico (0,8–1,5 V de la hoja).
            parts.Add(new Mosfet(high, Nodes[0], low, threshold: 1.3, kp: 0.5));
            parts.Add(new Diode(low, high));
        }
        return [.. parts];
    }

    internal override void Accept(Stamper s)
    {
        base.Accept(s);
        Current = Parts.OfType<Resistor>().Sum(r => Math.Abs(r.Current));
        Power = Parts.Sum(p => p.Power);
    }
}

public sealed class Optocouplers(int gnd, (int In, int Out)[] channels) : Composite([gnd, .. channels.SelectMany(c => new[] { c.In, c.Out })])
{
    private readonly (int In, int Out)[] _channels = channels;

    internal override int InternalNodeCount => _channels.Length;

    /// <summary>Por canal: resistencia IN→led, LED led→GND, interruptor OUT→GND. Partes en orden (R, D, S) por canal.</summary>
    protected override Element[] CreateParts(int internalStart)
    {
        var parts = new List<Element>();
        for (int i = 0; i < _channels.Length; i++)
        {
            int led = internalStart + i;
            parts.Add(new Resistor(_channels[i].In, led, 68));
            parts.Add(Diode.Led(led, Nodes[0], 1.15, 0.05));
            parts.Add(new OptoSwitch(_channels[i].In, _channels[i].Out, Nodes[0]));
        }
        return [.. parts];
    }

    internal override void Accept(Stamper s)
    {
        base.Accept(s);
        Current = Parts.OfType<Diode>().Sum(d => d.Current);
        Power = Parts.Sum(p => p.Power);
    }

    /// <summary>Por canal entra por IN la del LED y por OUT la del interruptor; las dos salen por GND.</summary>
    internal override double?[] TerminalCurrents()
    {
        var amps = new double?[Nodes.Length];
        amps[0] = 0;
        for (int i = 0; 3 * i + 2 < Parts.Count; i++)
        {
            amps[1 + 2 * i] = Parts[3 * i].Current;
            amps[2 + 2 * i] = Parts[3 * i + 2].Current;
            amps[0] -= Parts[3 * i].Current + Parts[3 * i + 2].Current;
        }
        return amps;
    }
}

public enum HBridgeStyle { Bipolar, Tb6612 }

/// <summary>Un canal de puente H: habilitador (−1 = siempre), PWM (−1 = sin), dos entradas y dos salidas.</summary>
public sealed record HBridgeChannel(int En, int Pwm, int In1, int In2, int Out1, int Out2);

/// <summary>Puente H por tabla de verdad: bipolar (L298N/L293D: cada salida sigue su entrada con satHi/satLo) o MOSFET
/// (TB6612: rdsOn, STBY y freno por PWM). La salida cae la saturación real, no el riel ideal. Estado pegado al paso.
/// Nodos: VS, GND [, VCC lógica, STBY si lo hay, salida auxiliar si la hay] + pines de canales (en, pwm, in1, in2, o1, o2).</summary>
public sealed class HBridge : Element
{
    private readonly int _vs, _gnd, _vcc, _stby, _aux;
    private readonly HBridgeChannel[] _channels;
    private readonly double _satHi, _satLo, _ohms, _limitAmps, _inputVolts, _logicMinVolts;
    private readonly HBridgeStyle _style;
    private readonly Driver[] _outs;         // una por cada pin de salida
    private readonly Driver? _auxDriver;     // regulador auxiliar (5V del L298N); null si no hay
    private readonly int[] _outPins;
    // Nivel de cada salida: 0 baja, 1 alta, 2 alta impedancia. Baja = saturación a masa. Arranca en alta impedancia.
    private readonly byte[] _lvl;
    // Recorte por salida, elegido al aceptar el paso: limitada = fuente de corriente pura (como el LDO), no Thevenin.
    private readonly int[] _lim;
    private readonly double[] _amps;

    public HBridge(int vs, int gnd, int vcc, int stby, int aux, HBridgeChannel[] channels,
        double satHi, double satLo, double ohms, double limitAmps, double inputVolts, HBridgeStyle style, double logicMinVolts = 0)
        : base([vs, gnd, vcc < 0 ? gnd : vcc, stby < 0 ? gnd : stby, aux < 0 ? gnd : aux,
            .. channels.SelectMany(c => new[] { c.En < 0 ? gnd : c.En, c.Pwm < 0 ? gnd : c.Pwm, c.In1, c.In2, c.Out1, c.Out2 })])
    {
        _vs = vs; _gnd = gnd; _vcc = vcc; _stby = stby; _aux = aux;
        _channels = channels; _satHi = satHi; _satLo = satLo; _ohms = ohms; _limitAmps = limitAmps; _inputVolts = inputVolts; _style = style;
        _logicMinVolts = logicMinVolts;
        _outPins = [.. channels.SelectMany(c => new[] { c.Out1, c.Out2 })];
        _outs = _outPins.Select(o => new Driver(o, gnd)).ToArray();
        _lvl = [.. Enumerable.Repeat((byte)2, _outPins.Length)];
        _lim = new int[_outPins.Length];
        _amps = new double[Nodes.Length];
        if (aux >= 0) _auxDriver = new Driver(aux, gnd);
    }

    internal override bool IsNonlinear => true;

    private double Threshold(Stamper s) => _inputVolts > 0 ? _inputVolts : 0.5 * (s.V(_vcc) - s.V(_gnd));
    private bool High(Stamper s, int pin) => s.V(pin) - s.V(_gnd) > Threshold(s);

    internal override void StampMatrix(Stamper s)
    {
        double g = 1 / _ohms;
        for (int i = 0; i < _outs.Length; i++)
        {
            var d = _outs[i];
            if (_lvl[i] == 2 || _lim[i] != 0) { d.StampOff(s); continue; }
            if (_lvl[i] == 1)
            {
                d.Stamp(s, g, Math.Max(-_satHi, -(s.V(_vs) - s.V(_gnd))), _vs, _gnd, 1);
                d.StampFeed(s, _vs, _gnd); // el alto sale de VS; el bajo ya drena a GND
            }
            else d.Stamp(s, g, _satLo);
        }
        // Auxiliar (5V del L298N): regulador lineal interno desde VS.
        if (_auxDriver is { } aux)
        {
            double vin = s.V(_vs) - s.V(_gnd), e = Math.Clamp(vin - 2, 0, 5);
            if (e == vin - 2) aux.Stamp(s, 0.2, -2, _vs, _gnd, 1);
            else aux.Stamp(s, 0.2, e);
        }
    }

    internal override void StampRhs(Stamper s)
    {
        if (s.Mode == AnalysisMode.Resistance) return;
        foreach (var d in _outs) d.StampRhs(s);
        _auxDriver?.StampRhs(s);
        if (_limitAmps > 0)
            for (int i = 0; i < _outs.Length; i++)
            {
                if (_lim[i] > 0) s.CurrentFlow(_vs, _outPins[i], _limitAmps);      // limitado alto: de VS a la salida
                else if (_lim[i] < 0) s.CurrentFlow(_outPins[i], _gnd, _limitAmps); // limitado bajo: a masa
            }
    }

    internal override void Accept(Stamper s)
    {
        // Por terminal, con lo sellado en este paso: la salida alta toma de VS, la baja vuelve por GND y las entradas no llevan nada.
        Array.Clear(_amps);
        for (int i = 0; i < _outs.Length; i++)
        {
            int o = 9 + 6 * (i / 2) + i % 2;
            _outs[i].Terminals(s, _amps, o, 1, 0);
            _amps[o] -= _lim[i] * _limitAmps;
            _amps[_lim[i] > 0 ? 0 : 1] += _lim[i] * _limitAmps;
        }
        _auxDriver?.Terminals(s, _amps, 4, 1, 1);
        bool standby = _stby >= 0 && !High(s, _stby), changed = false;
        bool powered = _logicMinVolts <= 0 || (_vcc >= 0 && s.V(_vcc) - s.V(_gnd) >= _logicMinVolts);
        for (int i = 0; i < _channels.Length; i++)
        {
            var c = _channels[i];
            int o1 = 2, o2 = 2;
            bool enabled = powered && !standby && (c.En < 0 || High(s, c.En));
            if (enabled && c.Pwm >= 0 && !High(s, c.Pwm)) { o1 = o2 = 0; enabled = false; } // TB6612: PWM bajo = freno
            if (enabled)
            {
                bool i1 = High(s, c.In1), i2 = High(s, c.In2);
                if (_style == HBridgeStyle.Bipolar) { o1 = i1 ? 1 : 0; o2 = i2 ? 1 : 0; }
                else if (i1 && i2) o1 = o2 = 0;
                else if (!i1 && !i2) o1 = o2 = 2;
                else { o1 = i1 ? 1 : 0; o2 = i2 ? 1 : 0; }
            }
            changed |= _lvl[2 * i] != o1 || _lvl[2 * i + 1] != o2;
            _lvl[2 * i] = (byte)o1;
            _lvl[2 * i + 1] = (byte)o2;
        }
        // Recorte por salida: se activa por lo realmente entregado; se mantiene mientras sin límite pasaría el tope.
        if (_limitAmps > 0)
        {
            double g = 1 / _ohms, vvs = s.V(_vs) - s.V(_gnd);
            for (int i = 0; i < _outs.Length; i++)
            {
                int lim = _lim[i];
                if (_lvl[i] == 2) lim = 0;
                else if (lim != 0)
                {
                    double e = _lvl[i] == 1 ? Math.Max(vvs - _satHi, 0) : _satLo;
                    double iEst = g * (e - (s.V(_outPins[i]) - s.V(_gnd)));
                    lim = iEst > _limitAmps ? 1 : iEst < -_limitAmps ? -1 : 0;
                }
                else
                {
                    double iDel = _outs[i].Delivered(s);
                    lim = iDel > _limitAmps ? 1 : iDel < -_limitAmps ? -1 : 0;
                }
                if (lim != _lim[i]) { _lim[i] = lim; changed = true; }
            }
        }
        Current = _outs.Select((d, i) => _lim[i] != 0 ? _limitAmps : Math.Abs(d.Delivered(s))).Sum()
            + (_auxDriver?.Delivered(s) ?? 0);
        Power = (s.V(_vs) - s.V(_gnd)) * _outs.Sum(d => Math.Abs(d.Delivered(s)));
        if (changed) Invalidate();
    }

    internal override double?[] TerminalCurrents() => Known(_amps);
}

/// <summary>NE555: latch RS con TRIG &lt; ⅓·Vcc (o CTRL/2), THR &gt; ⅔·Vcc (o CTRL) y RESET dominante; OUT a riel (~10 Ω) y
/// DIS colector abierto a GND (~15 Ω) cuando el latch está en reposo. Sin corrientes de entrada; RESET lleva pull-up de
/// 100 kΩ a VCC (al aire queda inactivo). Estado pegado al paso. Nodos: VCC, GND, TRIG, OUT, RESET, CTRL, THR, DIS.</summary>
public sealed class Timer555(int vcc, int gnd, int trig, int @out, int reset, int ctrl, int thr, int dis) : Element(vcc, gnd, trig, @out, reset, ctrl, thr, dis)
{
    private const double OutOhms = 10, DisOhms = 15, ResetPullup = 100e3, ResetVolts = 0.7;
    private readonly Driver _out = new(@out, gnd), _dis = new(dis, gnd);
    private readonly double[] _amps = new double[8];
    private bool _set;

    public bool OutputHigh => _set;

    internal override void StampMatrix(Stamper s)
    {
        s.Conductance(Nodes[4], Nodes[0], 1 / ResetPullup); // RESET al aire = inactivo (pull-up interno)
        if (_set) { _out.Stamp(s, 1 / OutOhms, 0, Nodes[0], Nodes[1], 1); _out.StampFeed(s, Nodes[0], Nodes[1]); }
        else _out.Stamp(s, 1 / OutOhms);
        if (_set) _dis.StampOff(s);
        else _dis.Stamp(s, 1 / DisOhms);
    }

    internal override void StampRhs(Stamper s)
    {
        _out.StampRhs(s);
        _dis.StampRhs(s);
    }

    private (double Hi, double Lo) Thresholds(Stamper s)
    {
        double vccV = s.V(Nodes[0]) - s.V(Nodes[1]), vCtrl = s.V(Nodes[5]) - s.V(Nodes[1]);
        return vCtrl > 0.5 ? (vCtrl, vCtrl / 2) : (2 * vccV / 3, vccV / 3);
    }

    internal override void Accept(Stamper s)
    {
        // Por terminal: la salida alta toma de VCC, la baja y DIS vuelven por GND, RESET lleva su pull-up y las demás entradas nada.
        Array.Clear(_amps);
        _out.Terminals(s, _amps, 3, 1, 0);
        _dis.Terminals(s, _amps, 7, 1, 1);
        double pull = (s.V(Nodes[4]) - s.V(Nodes[0])) / ResetPullup;
        _amps[4] += pull;
        _amps[0] -= pull;
        var (hi, lo) = Thresholds(s);
        bool set;
        if (s.V(Nodes[4]) - s.V(Nodes[1]) < ResetVolts) set = false;      // RESET domina
        else if (s.V(Nodes[2]) - s.V(Nodes[1]) < lo) set = true;          // TRIG dispara
        else if (s.V(Nodes[6]) - s.V(Nodes[1]) > hi) set = false;         // THR rearm
        else set = _set;
        if (set != _set) { _set = set; Invalidate(); }
        Current = _out.Delivered(s) + _dis.Delivered(s);
        Power = (s.V(Nodes[0]) - s.V(Nodes[1])) * Math.Abs(Current);
    }

    internal override double?[] TerminalCurrents() => Known(_amps);
}

/// <summary>Corriente de polarización de una entrada de par PNP (LM358, LM393): sale del pin, constante mientras la entrada
/// queda más de 1 V por debajo de VCC y cayendo a cero al acercarse al riel, así que una entrada al aire sube hasta ahí en vez
/// de irse a kilovoltios contra Gmin. Es convexa y monótona: Newton no oscila con ella.</summary>
internal sealed class InputBias(int pin, int vcc, double amps)
{
    private double _ieq;

    public double Amps { get; set; } = amps;

    public void StampMatrix(Stamper s)
    {
        _ieq = 0;
        // Ante el óhmetro el integrado está sin alimentar: no polariza nada.
        if (s.Mode == AnalysisMode.Resistance) return;
        if (s.V(vcc) - s.V(pin) >= 1) { _ieq = Amps; return; }
        s.Conductance(vcc, pin, Amps); // Amps·(Vcc − V)/1 V
    }

    public void StampRhs(Stamper s) { if (_ieq != 0) s.CurrentFlow(vcc, pin, _ieq); }

    /// <summary>Lo que sale del pin (y entra por VCC) con la solución.</summary>
    public double Flow(Stamper s) => s.Mode == AnalysisMode.Resistance ? 0 : Amps * Math.Min(s.V(vcc) - s.V(pin), 1);
}

/// <summary>Consumo en reposo de un integrado o módulo: corriente constante de hi a lo por encima de la rodilla y la
/// resistencia equivalente por debajo (continuo), como el Iq del LDO. Ante el óhmetro no existe: sin alimentar no consume.</summary>
public sealed class QuiescentLoad(int hi, int lo, double amps, double kneeVolts = 0.5) : Element(hi, lo)
{
    private double _ieq;
    internal override bool IsNonlinear => true;

    /// <summary>La corriente por encima de la rodilla; se puede cambiar entre pasos (el servo, según el par que hace).</summary>
    public double Amps { get; set; } = amps;

    internal override void StampMatrix(Stamper s)
    {
        _ieq = 0;
        if (s.Mode == AnalysisMode.Resistance) return;
        if (s.V(Nodes[0]) - s.V(Nodes[1]) >= kneeVolts) { _ieq = Amps; return; }
        s.Conductance(Nodes[0], Nodes[1], Amps / kneeVolts);
    }

    internal override void StampRhs(Stamper s) { if (_ieq != 0) s.CurrentFlow(Nodes[0], Nodes[1], _ieq); }

    internal override void Accept(Stamper s)
    {
        double v = s.V(Nodes[0]) - s.V(Nodes[1]);
        Current = v >= kneeVolts ? Amps : Amps / kneeVolts * v;
        Power = v * Current;
    }
}

/// <summary>Etapa de ganancia del op-amp: i = gm·(V(+) + Vos − V(−)) hacia el nodo de ganancia, saturada a ±gm·vSat como el
/// par real (de ahí sale el slew), y dos uniones que sujetan ese nodo entre los rieles: abajo en gnd + lo y arriba en
/// vcc − hi, que son las tensiones a las que cada unión se lleva toda la corriente de la etapa saturada; con menos sobremando
/// la unión cede antes, con rodilla exponencial de <c>knee</c> voltios, y eso es la curva del suelo del LM358 (no un recorte).
/// La corriente de escala de las uniones es <c>clampAmps</c> (la de la etapa saturada si no se da): así el slew no mueve la curva.
/// Sin las uniones el nodo se iba a miles de voltios en lazo abierto y tardaba milisegundos en volver.
/// Nodos: masa, nodo de ganancia, +, −, VCC.</summary>
public sealed class OpAmpGm(int gnd, int node, int pos, int neg, int vcc, double gm, double vSat, double vos = 0, double lo = 0.01, double hi = 1.5, double knee = 1e-3, double biasAmps = 0, double clampAmps = 0, double pairVolts = 0)
    : Element(gnd, node, pos, neg, vcc)
{
    private readonly double _clampAmps = clampAmps > 0 ? clampAmps : gm * vSat;
    private readonly InputBias? _biasPos = biasAmps > 0 ? new(pos, vcc, biasAmps) : null, _biasNeg = biasAmps > 0 ? new(neg, vcc, biasAmps) : null;
    private readonly double[] _amps = new double[5];
    private double _ieq, _vjLo = -1, _vjHi = -1;
    // Zona de la etapa de entrada en el último sello: −1 y +1 saturada, 0 lineal.
    private int _region;
    private bool _limited;
    internal override bool IsNonlinear => true;
    internal override bool Limited => _limited;

    private double Differential(Stamper s) => s.V(Nodes[2]) + vos - s.V(Nodes[3]);

    /// <summary>Corriente de la etapa y su pendiente. Sin <c>pairVolts</c>, lineal con recorte en ±vSat. Con él, la del
    /// macromodelo bipolar: t = tanh(v/pairVolts) del par diferencial y una transconductancia con término cúbico,
    /// i = gm·vSat·(a·t + (1 − a)·t³) con a = pairVolts/vSat, que tiene la misma gm en el origen y el mismo máximo.</summary>
    private (double Amps, double Slope) Transfer(double v)
    {
        double iMax = gm * vSat;
        if (pairVolts <= 0) return Math.Abs(v) <= vSat ? (gm * v, gm) : (Math.Sign(v) * iMax, 0);
        double a = pairVolts / vSat, t = Math.Tanh(v / pairVolts);
        return (iMax * (a * t + (1 - a) * t * t * t), iMax * (a + 3 * (1 - a) * t * t) * (1 - t * t) / pairVolts);
    }

    /// <summary>Tensión de la unión que Newton puede usar esta vuelta: sube como mucho dos rodillas por vuelta desde donde ya conducía.</summary>
    private double Limit(double vj, double last)
    {
        double limited = Math.Min(vj, Math.Min(Math.Max(last, -6 * knee) + 2 * knee, 30 * knee));
        _limited |= limited != vj;
        return limited;
    }

    internal override void StampMatrix(Stamper s)
    {
        int g = Nodes[0], n = Nodes[1];
        _biasPos?.StampMatrix(s);
        _biasNeg?.StampMatrix(s);
        double v = Differential(s), edge = pairVolts > 0 ? 3 * pairVolts : vSat;
        int region = v > edge ? 1 : v < -edge ? -1 : 0;
        // De una saturación a la contraria sin pisar la zona lineal Newton no acaba nunca (el lazo queda abierto en las dos):
        // esa vuelta se sella lineal y sin sujeciones, y su solución dice en qué zona está la raíz.
        bool probe = region * _region < 0;
        _region = probe ? 0 : region;
        _limited = probe;
        if (probe) { s.Transconductance(g, n, Nodes[2], Nodes[3], gm); _ieq = gm * vos; return; }
        var (amps, slope) = Transfer(v);
        if (slope > 0) s.Transconductance(g, n, Nodes[2], Nodes[3], slope);
        _ieq = amps - slope * (v - vos);
        double vn = s.V(n) - s.V(g), vccV = s.V(Nodes[4]) - s.V(g);
        // Sin alimentación las dos sujeciones caen en el mismo punto en vez de pelearse.
        bool follows = vccV - hi > lo;
        double top = follows ? vccV - hi : lo;
        _vjLo = Limit(lo - vn, _vjLo);
        double iLo = _clampAmps * Math.Exp(_vjLo / knee);
        _ieq += StampLinearized(s, g, n, iLo, [(g, n, iLo / knee, _vjLo - lo)]);
        _vjHi = Limit(vn - top, _vjHi);
        double iHi = _clampAmps * Math.Exp(_vjHi / knee);
        _ieq -= follows
            ? StampLinearized(s, n, g, iHi, [(n, g, iHi / knee, _vjHi + top), (Nodes[4], g, -iHi / knee, vccV)])
            : StampLinearized(s, n, g, iHi, [(n, g, iHi / knee, _vjHi + top)]);
    }

    internal override void StampRhs(Stamper s)
    {
        if (_ieq != 0) s.CurrentFlow(Nodes[0], Nodes[1], _ieq);
        _biasPos?.StampRhs(s);
        _biasNeg?.StampRhs(s);
    }

    internal override void Accept(Stamper s)
    {
        Current = Transfer(Differential(s)).Amps;
        Power = (s.V(Nodes[0]) - s.V(Nodes[1])) * Current;
        // De masa al nodo de ganancia: la etapa más la sujeción de abajo menos la de arriba; las entradas sueltan su polarización, que toman de VCC.
        double vn = s.V(Nodes[1]) - s.V(Nodes[0]), vccV = s.V(Nodes[4]) - s.V(Nodes[0]);
        double top = vccV - hi > lo ? vccV - hi : lo;
        double toNode = Current + _clampAmps * (Math.Exp(Math.Min((lo - vn) / knee, 50)) - Math.Exp(Math.Min((vn - top) / knee, 50)));
        double bp = _biasPos?.Flow(s) ?? 0, bn = _biasNeg?.Flow(s) ?? 0;
        (_amps[0], _amps[1], _amps[2], _amps[3], _amps[4]) = (toNode, -toNode, -bp, -bn, bp + bn);
    }

    internal override double?[] TerminalCurrents() => Known(_amps);
}

/// <summary>Etapa de salida del op-amp: sigue al nodo de ganancia (que ya viene sujeto entre los rieles). Lo que entrega baja
/// del riel alto y lo que hunde va al riel bajo. Con <c>idleAmps</c> = 0 es una resistencia. Con <c>idleAmps</c> &gt; 0 es la
/// etapa clase AB de un bipolar (LM358): cada sentido es una unión en serie con <c>ohms</c>, caída = Vt·ln(I/idleAmps) + ohms·I,
/// así que el nivel depende de la corriente que entrega o hunde y no solo de la entrada; además el transistor que hunde no baja
/// la salida de su riel (con alimentación simple no hay tensión negativa). Cada sentido se queda en su corriente de
/// cortocircuito (<c>sourceAmps</c>, <c>sinkAmps</c>; 0 = sin límite). Sin alimentación y ante el óhmetro queda en alta
/// impedancia. Nodos: salida, riel bajo, nodo de ganancia, riel alto.</summary>
public sealed class OpAmpOut(int @out, int low, int sense, int hi, double minSupply, double ohms, double idleAmps = 0, double sourceAmps = 0, double sinkAmps = 0)
    : Element(@out, low, sense, hi)
{
    private const double Vt = 0.02585;
    private double _sourceEq, _sinkEq, _source;
    internal override bool IsNonlinear => true;

    /// <summary>En el último paso aceptado entrega o hunde su corriente de cortocircuito.</summary>
    public bool AtShortCircuit { get; private set; }

    /// <summary>Corriente de un sentido y su pendiente con d voltios de mando (nodo de ganancia menos salida, o al revés).</summary>
    private (double Amps, double Slope) Stage(double d, bool active)
    {
        if (idleAmps <= 0) return active ? (d / ohms, 1 / ohms) : (0, 0);
        // d = ohms·I + Vt·ln(I/idle): Newton sobre u = ln(I/idle), convexa y creciente, desde la derecha de la raíz.
        double a = ohms * idleAmps, u = d / Vt;
        if (d > a * Math.E) u = Math.Min(u, Math.Log(d / a));
        for (int k = 0; k < 60; k++)
        {
            double e = a * Math.Exp(u), step = (e + Vt * u - d) / (e + Vt);
            u -= step;
            if (Math.Abs(step) < 1e-12) break;
        }
        double i = idleAmps * Math.Exp(u);
        return (i, 1 / (ohms + Vt / i));
    }

    /// <summary>Lo que entrega y lo que hunde con la estimación actual, ya recortados; Floor: manda el riel bajo.</summary>
    private (double Source, double SourceSlope, double Sink, double SinkSlope, bool Floor) Currents(Stamper s)
    {
        double d = s.V(Nodes[2]) - s.V(Nodes[0]), vo = s.V(Nodes[0]) - s.V(Nodes[1]);
        var (source, sourceSlope) = Stage(d, d >= 0);
        var (sink, sinkSlope) = Stage(-d, d < 0);
        if (sourceAmps > 0 && source > sourceAmps) (source, sourceSlope) = (sourceAmps, 0);
        if (sinkAmps > 0 && sink > sinkAmps) (sink, sinkSlope) = (sinkAmps, 0);
        bool floor = idleAmps > 0 && sink > Math.Max(vo, 0) / ohms;
        if (floor) (sink, sinkSlope) = (Math.Max(vo, 0) / ohms, vo > 0 ? 1 / ohms : Switch.OpenConductance);
        return (source, sourceSlope, sink, sinkSlope, floor);
    }

    private bool Off(Stamper s) => s.Mode == AnalysisMode.Resistance || s.V(Nodes[3]) - s.V(Nodes[1]) <= minSupply; // sin alimentación no hay riel al que subir

    internal override void StampMatrix(Stamper s)
    {
        int o = Nodes[0], g = Nodes[1], n = Nodes[2], v = Nodes[3];
        _sourceEq = _sinkEq = 0;
        if (Off(s)) { s.Conductance(o, g, Switch.OpenConductance); return; }
        double d = s.V(n) - s.V(o);
        var (source, sourceSlope, sink, sinkSlope, floor) = Currents(s);
        s.Transconductance(v, o, n, o, sourceSlope);
        _sourceEq = source - sourceSlope * d;
        if (floor) { s.Conductance(o, g, sinkSlope); return; }
        s.Transconductance(o, g, o, n, sinkSlope);
        _sinkEq = sink + sinkSlope * d;
    }

    internal override void StampRhs(Stamper s)
    {
        if (_sourceEq != 0) s.CurrentFlow(Nodes[3], Nodes[0], _sourceEq);
        if (_sinkEq != 0) s.CurrentFlow(Nodes[0], Nodes[1], _sinkEq);
    }

    internal override void Accept(Stamper s)
    {
        AtShortCircuit = false;
        if (Off(s)) { Current = Power = _source = 0; return; }
        var (source, _, sink, _, _) = Currents(s);
        AtShortCircuit = sourceAmps > 0 && source >= sourceAmps || sinkAmps > 0 && sink >= sinkAmps;
        Current = source - sink;
        Power = (s.V(Nodes[3]) - s.V(Nodes[0])) * source + (s.V(Nodes[0]) - s.V(Nodes[1])) * sink;
        _source = source;
    }

    /// <summary>Lo entregado sale por la salida y entra por el riel alto; lo absorbido entra por la salida y vuelve por el riel bajo.</summary>
    internal override double?[] TerminalCurrents() => [-Current, Current - _source, 0, _source];
}

/// <summary>Op-amp doble (LM358, MCP6002): por canal, etapa de ganancia gm sobre R‖C (Avol = gm·R y polo dominante en
/// GBW/Avol), sujeta a los rieles, y etapa de salida detrás de su resistencia. Nodos: +A, −A, outA, +B, −B, outB, VCC, GND.</summary>
public sealed class OpAmp : Composite
{
    private readonly double _avol, _poleHz, _dropHi, _dropLo, _ohms, _vos, _biasAmps, _knee, _inputRange, _quiescentAmps, _idleAmps, _sourceAmps, _sinkAmps, _clampAmps, _pairVolts;

    /// <summary>dropHi: lo que le falta a la salida para llegar a VCC con la entrada saturada del todo. dropLo: suelo sobre GND
    /// en esa misma condición; puede ser negativo si la curva real (knee) ya lo levanta antes. knee: rodilla de las sujeciones
    /// (1 mV es casi un recorte; 25,85 mV, una unión real). inputRange: diferencial que satura la etapa de entrada
    /// (slew = 2π·GBW·inputRange). idleAmps, sourceAmps y sinkAmps: la etapa de salida (<see cref="OpAmpOut"/>). clampAmps:
    /// corriente de escala de las sujeciones; pairVolts: forma del par de entrada (<see cref="OpAmpGm"/>).</summary>
    public OpAmp(int posA, int negA, int outA, int posB, int negB, int outB, int vcc, int gnd,
        double avol = 1e5, double poleHz = 10, double dropHi = 1.5, double dropLo = 0.01, double ohms = 50,
        double vos = 0, double biasAmps = 0, double knee = 1e-3, double inputRange = 0.1, double quiescentAmps = 0,
        double idleAmps = 0, double sourceAmps = 0, double sinkAmps = 0, double clampAmps = 0, double pairVolts = 0)
        : base(posA, negA, outA, posB, negB, outB, vcc, gnd) =>
        (_avol, _poleHz, _dropHi, _dropLo, _ohms, _vos, _biasAmps, _knee, _inputRange, _quiescentAmps, _idleAmps, _sourceAmps, _sinkAmps, _clampAmps, _pairVolts) =
        (avol, poleHz, dropHi, dropLo, ohms, vos, biasAmps, knee, inputRange, quiescentAmps, idleAmps, sourceAmps, sinkAmps, clampAmps, pairVolts);

    internal override int InternalNodeCount => 2;

    /// <summary>Los parámetros con que se armó, para que el exportador SPICE selle la misma curva.</summary>
    public (double Avol, double PoleHz, double DropHi, double DropLo, double Ohms, double Vos, double BiasAmps, double Knee, double InputRange,
        double QuiescentAmps, double IdleAmps, double SourceAmps, double SinkAmps, double ClampAmps, double PairVolts) Model =>
        (_avol, _poleHz, _dropHi, _dropLo, _ohms, _vos, _biasAmps, _knee, _inputRange, _quiescentAmps, _idleAmps, _sourceAmps, _sinkAmps, _clampAmps, _pairVolts);

    /// <summary>Resistencia del nodo de ganancia (Ω).</summary>
    public const double GainOhms = 1e8;

    /// <summary>Nodo de ganancia con R = 100 MΩ: gm = Avol/R (1 mS con Avol = 1e5, como el par real) y C = 1/(2π·R·polo)
    /// (159 pF con el polo en 10 Hz, GBW 1 MHz). Partes: (ganancia, R, C, salida) por canal y el consumo en reposo si lo hay.</summary>
    protected override Element[] CreateParts(int internalStart)
    {
        const double r = GainOhms;
        double gm = _avol / r, c = 1 / (2 * Math.PI * r * _poleHz);
        int vcc = Nodes[6], gnd = Nodes[7];
        var parts = new List<Element>();
        for (int ch = 0; ch < 2; ch++)
        {
            int n = internalStart + ch, pos = Nodes[3 * ch], neg = Nodes[3 * ch + 1], @out = Nodes[3 * ch + 2];
            parts.Add(new OpAmpGm(gnd, n, pos, neg, vcc, gm, _inputRange, _vos, _dropLo, _dropHi, _knee, _biasAmps, _clampAmps, _pairVolts));
            parts.Add(new Resistor(n, gnd, r));
            parts.Add(new Capacitor(n, gnd, c));
            parts.Add(new OpAmpOut(@out, gnd, n, vcc, _dropHi + Math.Abs(_dropLo), _ohms, _idleAmps, _sourceAmps, _sinkAmps));
        }
        if (_quiescentAmps > 0) parts.Add(new QuiescentLoad(vcc, gnd, _quiescentAmps));
        return [.. parts];
    }

    internal override void Accept(Stamper s)
    {
        base.Accept(s);
        Current = Parts.OfType<OpAmpOut>().Sum(o => o.Current);
        Power = Parts.Sum(p => p.Power);
    }

    /// <summary>Patas de salida (1 y 7) que están en su corriente de cortocircuito.</summary>
    public IEnumerable<string> LimitedOutputs() => Parts.OfType<OpAmpOut>().Select((o, i) => (o, i)).Where(x => x.o.AtShortCircuit).Select(x => x.i == 0 ? "1" : "7");

    /// <summary>Por las entradas sale su polarización; cada salida entrega lo suyo, que entra por VCC al excitar y vuelve por GND al absorber, y el consumo en reposo va de VCC a GND.</summary>
    internal override double?[] TerminalCurrents()
    {
        if (Parts.Count == 0) return base.TerminalCurrents();
        double?[] ga = Parts[0].TerminalCurrents(), a = Parts[3].TerminalCurrents(), gb = Parts[4].TerminalCurrents(), b = Parts[7].TerminalCurrents();
        double iq = Parts.Count > 8 ? Parts[8].Current : 0;
        return [ga[2], ga[3], a[0], gb[2], gb[3], b[0], a[3] + b[3] + ga[4] + gb[4] + iq, a[1] + b[1] - iq];
    }
}
