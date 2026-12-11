// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;

namespace Unicomp.Core.Simulation;

/// <summary>Elemento cuya magnitud física se cambia en caliente, sin rearmar el simulador.</summary>
public interface IStimulated
{
    double Stimulus { get; set; }
}

/// <summary>Del estímulo de un sensor (°C, lx, km/h) a su modelo eléctrico, con los parámetros de <c>electrical.params</c>.</summary>
public static class SensorModels
{
    /// <summary>Estímulo con que se simula la pieza, dentro del rango de su magnitud: el de la instancia o el valor por defecto del catálogo; 0 si no es un sensor.</summary>
    public static double Stimulus(ComponentDefinition def, ComponentInstance? instance)
    {
        ArgumentNullException.ThrowIfNull(def);
        return def.Electrical.Sensor?.Quantity is { } q ? Math.Clamp(instance?.Stimulus ?? q.Default, q.Min, q.Max) : 0;
    }

    /// <summary>Resistencia de un sensor resistivo para ese valor de su magnitud; null si la pieza no es ntc ni ldr. El valor
    /// escrito en la pieza (<c>reference</c>) es su resistencia de referencia (R25 del NTC, R10 de la LDR, la que rotula):
    /// así valor y estímulo conviven.</summary>
    public static double? Ohms(ComponentDefinition def, double stimulus, double? reference = null)
    {
        ArgumentNullException.ThrowIfNull(def);
        var e = def.Electrical;
        return e.Sensor?.Kind switch
        {
            // Ecuación B: R = R25·exp(B·(1/T − 1/298,15 K)).
            "ntc" => (reference ?? e.Param("r25", e.Value)) * Math.Exp(e.Param("b", 3950) * (1 / (Math.Max(stimulus, -273) + 273.15) - 1 / 298.15)),
            // R = R10·(E/10 lx)^−γ con el tope de la resistencia de oscuridad.
            "ldr" => LdrOhms(reference ?? e.Param("r10", e.Value), Math.Max(e.Param("dark", 1e6), reference ?? 0), e.Param("gamma", 0.6), stimulus),
            _ => null,
        };
    }

    private static double LdrOhms(double r10, double dark, double gamma, double lux) => lux <= 0 ? dark : Math.Min(dark, r10 * Math.Pow(lux / 10, -gamma));

    /// <summary>Lleva el estímulo al elemento vivo de la pieza: su resistencia si es un sensor resistivo, o su propio modelo.</summary>
    public static void Apply(ComponentDefinition def, Element element, double stimulus, double? reference = null)
    {
        ArgumentNullException.ThrowIfNull(def);
        if (element is IStimulated s) s.Stimulus = stimulus;
        else if (element is Resistor r && Ohms(def, stimulus, reference) is double ohms) r.Ohms = Math.Max(ohms, 1e-9);
    }
}

/// <summary>Comparadores de colector abierto (LM393, y el del KY-024): la salida tira a masa a través de <c>ohmsOn</c> cuando
/// V(+) + Vos queda por debajo de V(−) y se suelta (alta impedancia) si no; hace falta un pull-up fuera. El estado se decide
/// al aceptar el paso, tras mantenerse <c>responseSeconds</c>, así que conmuta un paso después del cruce. La corriente de
/// polarización sale de las entradas (par PNP) y la cola (2·Ib) se reparte entre las dos como en el par real, de forma
/// continua con la diferencia de entrada: Ib·(1 ∓ tanh((V(+) − V(−))/2Vt)); casi entera por la entrada más baja lejos del
/// umbral y a medias en él. No depende del estado de la salida, así que hay un solo umbral aunque la fuente sea de megaohmios.
/// La salida en bajo no hunde más de <c>sinkAmps</c> (0 = sin límite). Consumo en reposo por VCC. Sin alimentación la
/// salida queda suelta. Nodos: VCC, GND, (+, −, salida) por canal.</summary>
public sealed class Comparator : Element, ITimedSwitch
{
    private readonly (int Pos, int Neg, int Out)[] _channels;
    private const double Vt = 0.02585;
    private readonly double _vos, _ohmsOn, _response, _minSupply, _biasAmps, _sinkAmps;
    private readonly bool[] _on;
    private readonly double[] _pending, _split, _sunk, _amps;
    // Para el sello exacto de cada conmutación (§2.4.7): diferencia de entrada del paso anterior e instante del último cambio.
    private readonly double[] _lastDiff, _switchedAt, _switchedStep;
    private double _acceptedAt = double.NaN;
    private readonly InputBias[] _bias;
    private readonly QuiescentLoad? _quiescent;

    public Comparator(int vcc, int gnd, (int Pos, int Neg, int Out)[] channels, double vos = 0, double ohmsOn = 40,
        double responseSeconds = 0, double biasAmps = 0, double quiescentAmps = 0, double minSupply = 2, double sinkAmps = 0)
        : base([vcc, gnd, .. channels.SelectMany(c => new[] { c.Pos, c.Neg, c.Out })])
    {
        (_channels, _vos, _ohmsOn, _response, _minSupply, _biasAmps, _sinkAmps) = (channels, vos, ohmsOn, responseSeconds, minSupply, biasAmps, sinkAmps);
        _on = new bool[channels.Length];
        _pending = new double[channels.Length];
        _split = new double[channels.Length];
        _sunk = new double[channels.Length];
        _amps = new double[Nodes.Length];
        _lastDiff = new double[channels.Length];
        _switchedAt = new double[channels.Length];
        _switchedStep = [.. channels.Select(_ => double.NaN)];
        // Por canal: la de + y la de −.
        _bias = biasAmps > 0 ? [.. channels.SelectMany(c => new[] { new InputBias(c.Pos, vcc, biasAmps), new InputBias(c.Neg, vcc, biasAmps) })] : [];
        if (quiescentAmps > 0) _quiescent = new QuiescentLoad(vcc, gnd, quiescentAmps);
    }

    /// <summary>La salida del canal está tirando a masa.</summary>
    public bool OutputLow(int channel) => _on[channel];

    /// <summary>
    /// El instante del cruce de las entradas que hizo conmutar la salida que da a <paramref name="node"/>, si fue en el último
    /// paso: interpolado entre la diferencia de entrada del paso anterior y la de este, más el tiempo de respuesta.
    /// </summary>
    public bool TryGetSwitch(int node, out double seconds)
    {
        for (int i = 0; i < _channels.Length; i++)
        {
            if (_channels[i].Out != node || _switchedStep[i] != _acceptedAt) continue;
            seconds = _switchedAt[i];
            return true;
        }
        seconds = 0;
        return false;
    }

    internal override bool IsNonlinear => true;

    private double Conductance(int channel) => _on[channel] ? 1 / _ohmsOn : Switch.OpenConductance;

    internal override void StampMatrix(Stamper s)
    {
        for (int i = 0; i < _channels.Length; i++)
        {
            var (pos, neg, @out) = _channels[i];
            // Ante el óhmetro la salida no tira: el transistor está sin alimentar.
            bool sinking = _on[i] && s.Mode != AnalysisMode.Resistance;
            // Por encima de su corriente de sumidero el transistor sale de saturación: fuente de corriente.
            _sunk[i] = sinking && _sinkAmps > 0 && (s.V(@out) - s.V(Nodes[1])) / _ohmsOn > _sinkAmps ? _sinkAmps : 0;
            s.Conductance(@out, Nodes[1], sinking && _sunk[i] == 0 ? 1 / _ohmsOn : Switch.OpenConductance);
            _split[i] = 0;
            if (_bias.Length == 0 || s.Mode == AnalysisMode.Resistance) continue;
            // Reparto de la cola linealizado en torno a la diferencia de esta vuelta.
            double d = s.V(pos) - s.V(neg), t = Math.Tanh(d / (2 * Vt)), g = _biasAmps * (1 - t * t) / (2 * Vt);
            (_bias[2 * i].Amps, _bias[2 * i + 1].Amps) = (_biasAmps * (1 - t), _biasAmps * (1 + t));
            s.Transconductance(Nodes[0], pos, pos, neg, -g);
            s.Transconductance(Nodes[0], neg, pos, neg, g);
            _split[i] = g * d;
        }
        foreach (var b in _bias) b.StampMatrix(s);
        _quiescent?.StampMatrix(s);
    }

    internal override void StampRhs(Stamper s)
    {
        for (int i = 0; i < _channels.Length; i++)
        {
            if (_sunk[i] != 0) s.CurrentFlow(_channels[i].Out, Nodes[1], _sunk[i]);
            if (_split[i] == 0) continue;
            s.CurrentFlow(Nodes[0], _channels[i].Pos, _split[i]);
            s.CurrentFlow(Nodes[0], _channels[i].Neg, -_split[i]);
        }
        foreach (var b in _bias) b.StampRhs(s);
        _quiescent?.StampRhs(s);
    }

    internal override void Accept(Stamper s)
    {
        _acceptedAt = s.Time;
        double gnd = s.V(Nodes[1]);
        bool powered = s.V(Nodes[0]) - gnd >= _minSupply;
        Current = 0;
        for (int i = 0; i < _channels.Length; i++)
        {
            var (pos, neg, @out) = _channels[i];
            Current += _sunk[i] != 0 ? _sunk[i] : (s.V(@out) - gnd) * Conductance(i);
            double diff = s.V(pos) + _vos - s.V(neg), before = _lastDiff[i];
            _lastDiff[i] = diff;
            bool want = powered && diff < 0;
            if (want == _on[i]) { _pending[i] = 0; continue; }
            _pending[i] += s.Dt;
            // En el punto de operación no hay tiempo que esperar.
            if (s.Mode == AnalysisMode.Transient && _pending[i] < _response * (1 - 1e-9)) continue;
            _on[i] = want;
            _pending[i] = 0;
            double f = (before < 0) != (diff < 0) && before != diff ? Math.Clamp(before / (before - diff), 0, 1) : 1;
            _switchedAt[i] = s.Time - s.Dt + f * s.Dt + _response;
            _switchedStep[i] = s.Time;
            Invalidate();
        }
        Power = 0;
        _quiescent?.Accept(s);
        // Por terminal: lo que hunde cada salida vuelve por GND, la polarización sale de las entradas tomada de VCC y el consumo va de VCC a GND.
        Array.Clear(_amps);
        double iq = _quiescent?.Current ?? 0;
        _amps[0] += iq;
        _amps[1] -= iq;
        for (int i = 0; i < _channels.Length; i++)
        {
            double sunk = _sunk[i] != 0 ? _sunk[i] : (s.V(_channels[i].Out) - gnd) * Conductance(i);
            _amps[4 + 3 * i] += sunk;
            _amps[1] -= sunk;
            if (_bias.Length == 0) continue;
            double bp = _bias[2 * i].Flow(s), bn = _bias[2 * i + 1].Flow(s);
            _amps[2 + 3 * i] -= bp;
            _amps[3 + 3 * i] -= bn;
            _amps[0] += bp + bn;
        }
    }

    internal override double?[] TerminalCurrents() => Known(_amps);
}

/// <summary>Rotor de imanes pasando frente a un sensor Hall: fase en periodos de paso (un imán centrado en cada entero) y
/// campo relativo al pico, con la componente axial de un dipolo que se desplaza por el arco, (2 − u²)/(2·(1 + u²)^2,5) con
/// u = distancia/anchura: vale 1 con el imán enfrente y tiene lóbulos negativos a los lados. Suma el imán anterior y el siguiente.</summary>
internal sealed class MagnetRotor(double width)
{
    private double _phase = 0.5;

    /// <summary>Pasos de imán por segundo; 0 = sin imán delante.</summary>
    public double Frequency { get; set; }

    private static double Lobe(double u)
    {
        double q = 1 + u * u;
        return (2 - u * u) / (2 * q * q * Math.Sqrt(q));
    }

    /// <summary>Campo relativo dentro de <paramref name="ahead"/> segundos.</summary>
    public double Field(double ahead)
    {
        if (Frequency <= 0) return 0;
        double phase = _phase + Frequency * ahead, d = (phase - Math.Round(phase)) / width;
        return Lobe(d) + Lobe(d - 1 / width) + Lobe(d + 1 / width);
    }

    public void Advance(double seconds)
    {
        _phase += Frequency * seconds;
        _phase -= Math.Floor(_phase);
    }
}

/// <summary>
/// Campo de imanes que da otro motor (la física, diseno-micros-fisica.md §5.3), en las unidades del <see cref="MagnetRotor"/> (1 = el
/// pico de un imán que pasa) en un instante (s) del reloj del MNA (<c>Simulator.Time</c>). Sustituye al rotor de imanes del estímulo.
/// </summary>
public interface IMagneticField
{
    double At(double time);
}

/// <summary>Sensor Hall lineal 49E frente a un <see cref="MagnetRotor"/>: salida ratiométrica, VCC·(null − dip·campo) recortada a
/// su excursión, detrás de la resistencia de salida. Nodos: salida, masa, VCC.</summary>
public sealed class HallSensor : Element, IStimulated
{
    private readonly Driver _out;
    private readonly double[] _amps = new double[3];
    private readonly MagnetRotor _rotor;
    private readonly double _ohms, _null, _dip, _swing;

    public HallSensor(int @out, int gnd, int vcc, double ohms = 150, double nullRatio = 0.5, double dipRatio = 0.1, double width = 0.1, double swing = 0.21)
        : base(@out, gnd, vcc)
    {
        _out = new Driver(@out, gnd);
        _rotor = new MagnetRotor(width);
        (_ohms, _null, _dip, _swing) = (ohms, nullRatio, dipRatio, swing);
    }

    /// <summary>Pasos de imán por segundo; 0 = sin imán delante.</summary>
    public double Frequency { get => _rotor.Frequency; set => _rotor.Frequency = value; }

    /// <summary>El campo de la física; null: el del rotor de imanes (estímulo en Hz).</summary>
    public IMagneticField? Field { get; set; }

    // La fem cambia con el tiempo: el sello de la matriz no se puede reutilizar entre pasos.
    internal override bool IsNonlinear => true;

    /// <summary>El 49E suelto (SS49E): su estímulo son los imanes por segundo que pasan por delante.</summary>
    public double Stimulus { get => Frequency; set => Frequency = Math.Max(value, 0); }

    // s.Time es el final del paso en el reloj del MNA (el campo de la física se fecha con él, no con un reloj propio que se desfasa al acoplar en marcha).
    internal override void StampMatrix(Stamper s) =>
        _out.Stamp(s, 1 / _ohms, 0, Nodes[2], Nodes[1], Math.Clamp(_null - _dip * (Field is { } f ? f.At(s.Time) : _rotor.Field(s.Dt)), _swing, 1 - _swing));

    internal override void Accept(Stamper s)
    {
        _rotor.Advance(s.Dt);
        Current = _out.Delivered(s);
        Power = (s.V(Nodes[0]) - s.V(Nodes[1])) * Current;
        Array.Clear(_amps);
        _out.Terminals(s, _amps, 0, 1, 2);
    }

    internal override double?[] TerminalCurrents() => Known(_amps);
}

/// <summary>Módulo KY-024 completo: 49E → resistencia de salida → AO, con la resistencia de la placa de VCC a AO; trimmer entre
/// VCC y G con el cursor en el pad CURSOR (y en la entrada + del comparador); comparador de colector abierto con AO en su
/// entrada −, su pull-up y el LED con su resistencia de VCC a DO, que luce con DO en bajo. La histéresis no es del módulo: se
/// pone fuera, con una resistencia entre DO y CURSOR. El estímulo es el viento (o lo que diga su magnitud) que hace pasar
/// los imanes: <c>hzPerUnit</c> pasos por segundo por unidad; 0 = sin imán. Nodos: AO, G, +, DO, CURSOR.</summary>
public sealed class HallModule : Composite, IStimulated
{
    private readonly ElectricalSpec _spec;
    private HallSensor? _hall;
    private Potentiometer? _trimmer;
    private Comparator? _comparator;
    private double _stimulus, _position;

    public HallModule(int ao, int gnd, int vcc, int @do, int cursor, ElectricalSpec spec, double? position = null, double stimulus = 0)
        : base(ao, gnd, vcc, @do, cursor)
    {
        ArgumentNullException.ThrowIfNull(spec);
        _spec = spec;
        _position = Math.Clamp(position ?? spec.Param("position", 0.5), 0, 1);
        _stimulus = Math.Max(stimulus, 0);
    }

    public double Stimulus
    {
        get => _stimulus;
        set
        {
            _stimulus = Math.Max(value, 0);
            if (_hall is not null) _hall.Frequency = _stimulus * _spec.Param("hzPerUnit", 1);
        }
    }

    /// <summary>Cursor del trimmer, 0..1 medido desde el extremo de VCC.</summary>
    public double Position
    {
        get => _position;
        set
        {
            _position = Math.Clamp(value, 0, 1);
            if (_trimmer is not null) _trimmer.Position = _position;
        }
    }

    /// <summary>DO en bajo (LED del módulo encendido).</summary>
    public bool OutputLow => _comparator?.OutputLow(0) ?? false;

    private IMagneticField? _field;

    /// <summary>El campo de los imanes de la física (§5.3); null: el del estímulo en Hz.</summary>
    public IMagneticField? Field
    {
        get => _field;
        set
        {
            _field = value;
            if (_hall is not null) _hall.Field = value;
        }
    }

    internal override int InternalNodeCount => 1;

    /// <summary>Partes: 49E, RAO, trimmer, comparador, pull-up, resistencia del LED, LED y consumo.</summary>
    protected override Element[] CreateParts(int internalStart)
    {
        int ao = Nodes[0], gnd = Nodes[1], vcc = Nodes[2], @do = Nodes[3], cursor = Nodes[4];
        var p = _spec;
        _hall = new HallSensor(ao, gnd, vcc, p.Param("rout", 150), p.Param("null", 0.5), p.Param("dip", 0.1), p.Param("width", 0.1), p.Param("swing", 0.21))
        {
            Frequency = _stimulus * p.Param("hzPerUnit", 1),
            Field = _field,
        };
        _trimmer = new Potentiometer(vcc, cursor, gnd, p.Param("trimmer", 1e5), _position);
        _comparator = new Comparator(vcc, gnd, [(cursor, ao, @do)], p.Param("vos", 0), p.Param("ron", 40), p.Param("response", 0), p.Param("ib", 0));
        return
        [
            _hall, new Resistor(vcc, ao, p.Param("rao", 1000)), _trimmer, _comparator, new Resistor(vcc, @do, p.Param("pullup", 1e4)),
            new Resistor(vcc, internalStart, p.Param("rled", 1000)), Diode.Led(internalStart, @do, p.Param("vled", 1.8)),
            new QuiescentLoad(vcc, gnd, p.Param("iq", 0)),
        ];
    }

    internal override void Accept(Stamper s)
    {
        base.Accept(s);
        Current = Parts[^1].Current;
        Power = (s.V(Nodes[2]) - s.V(Nodes[1])) * Current;
    }

    internal override double?[] TerminalCurrents() => Gathered();
}

/// <summary>Interruptor Hall de colector abierto (A3144) frente a un <see cref="MagnetRotor"/>: conduce a masa cuando el campo
/// pasa de <c>on</c> (fracción del pico) y suelta por debajo de <c>off</c>. Nodos: salida, masa, VCC.</summary>
public sealed class HallSwitch(int @out, int gnd, int vcc, double on = 0.3, double off = 0.2, double width = 0.1, double ohmsOn = 25, double minSupply = 3) : Element(@out, gnd, vcc)
{
    private readonly MagnetRotor _rotor = new(width);
    private bool _closed;

    public double Frequency { get => _rotor.Frequency; set => _rotor.Frequency = value; }

    /// <summary>El campo de la física; null: el del rotor de imanes (estímulo en Hz).</summary>
    public IMagneticField? Field { get; set; }

    public bool Closed => _closed;
    internal override bool IsNonlinear => true;

    private double G => _closed ? 1 / ohmsOn : Switch.OpenConductance;

    internal override void StampMatrix(Stamper s) => s.Conductance(Nodes[0], Nodes[1], G);

    internal override void Accept(Stamper s)
    {
        Current = (s.V(Nodes[0]) - s.V(Nodes[1])) * G;
        Power = (s.V(Nodes[0]) - s.V(Nodes[1])) * Current;
        _rotor.Advance(s.Dt);
        double field = Field is { } f ? f.At(s.Time) : _rotor.Field(0);
        bool closed = s.V(Nodes[2]) - s.V(Nodes[1]) >= minSupply && field > (_closed ? off : on);
        if (closed != _closed) { _closed = closed; Invalidate(); }
    }

    internal override double?[] TerminalCurrents() => [Current, -Current, 0];
}

/// <summary>Módulo KY-003: A3144 con el LED y su resistencia de VCC a la señal (luce con la salida en bajo) y un pull-up si
/// la placa lo trae. Mismo estímulo que el KY-024. Nodos: S, masa, +.</summary>
public sealed class HallSwitchModule : Composite, IStimulated
{
    private readonly ElectricalSpec _spec;
    private HallSwitch? _hall;
    private double _stimulus;

    public HallSwitchModule(int signal, int gnd, int vcc, ElectricalSpec spec, double stimulus = 0) : base(signal, gnd, vcc)
    {
        ArgumentNullException.ThrowIfNull(spec);
        _spec = spec;
        _stimulus = Math.Max(stimulus, 0);
    }

    public double Stimulus
    {
        get => _stimulus;
        set
        {
            _stimulus = Math.Max(value, 0);
            if (_hall is not null) _hall.Frequency = _stimulus * _spec.Param("hzPerUnit", 1);
        }
    }

    public bool OutputLow => _hall?.Closed ?? false;

    private IMagneticField? _field;

    /// <summary>El campo de los imanes de la física (§5.3); null: el del estímulo en Hz.</summary>
    public IMagneticField? Field
    {
        get => _field;
        set
        {
            _field = value;
            if (_hall is not null) _hall.Field = value;
        }
    }

    internal override int InternalNodeCount => 1;

    /// <summary>Partes: A3144, resistencia del LED, LED, consumo y el pull-up si lo hay.</summary>
    protected override Element[] CreateParts(int internalStart)
    {
        int signal = Nodes[0], gnd = Nodes[1], vcc = Nodes[2];
        var p = _spec;
        _hall = new HallSwitch(signal, gnd, vcc, p.Param("on", 0.3), p.Param("off", 0.2), p.Param("width", 0.1), p.Param("ron", 25))
        {
            Frequency = _stimulus * p.Param("hzPerUnit", 1),
            Field = _field,
        };
        var parts = new List<Element>
        {
            _hall, new Resistor(vcc, internalStart, p.Param("rled", 1000)), Diode.Led(internalStart, signal, p.Param("vled", 1.8)),
            new QuiescentLoad(vcc, gnd, p.Param("iq", 0)),
        };
        if (p.Param("pullup", 0) > 0) parts.Add(new Resistor(vcc, signal, p.Param("pullup", 0)));
        return [.. parts];
    }

    internal override void Accept(Stamper s)
    {
        base.Accept(s);
        Current = Parts[3].Current;
        Power = (s.V(Nodes[2]) - s.V(Nodes[1])) * Current;
    }

    internal override double?[] TerminalCurrents() => Gathered();
}

/// <summary>Módulo cuyo bus no se simula (AHT20+BMP280, E01): deja de ser inerte con su consumo por la alimentación y los
/// pull-ups que la placa trae en sus líneas de datos. Nodos: VCC, GND, líneas con pull-up.</summary>
public sealed class ModuleLoad(int vcc, int gnd, int[] pulledUp, double amps, double pullupOhms) : Composite([vcc, gnd, .. pulledUp])
{
    /// <summary>Partes: consumo y, si hay pull-ups, uno por línea.</summary>
    protected override Element[] CreateParts(int internalStart) =>
        [new QuiescentLoad(Nodes[0], Nodes[1], amps), .. pullupOhms > 0 ? pulledUp.Select(p => (Element)new Resistor(Nodes[0], p, pullupOhms)) : []];

    internal override void Accept(Stamper s)
    {
        base.Accept(s);
        Current = Parts.Sum(p => p.Current);
        Power = (s.V(Nodes[0]) - s.V(Nodes[1])) * Current;
    }

    internal override double?[] TerminalCurrents() => Gathered();
}
