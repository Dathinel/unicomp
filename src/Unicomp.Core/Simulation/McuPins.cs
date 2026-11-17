using Unicomp.Core.Cosim;

namespace Unicomp.Core.Simulation;

/// <summary>Un elemento que conmuta una salida digital en un instante que sabe con exactitud (el comparador del KY-024).</summary>
public interface ITimedSwitch
{
    /// <summary>El instante (s) del último cambio de la salida que da al nodo, si cambió en el último paso aceptado.</summary>
    bool TryGetSwitch(int node, out double seconds);
}

/// <summary>
/// Los pines de un micro emulado vistos por el MNA (§2.4.7): cada GPIO de la frontera según su <see cref="PinState"/>. Salida
/// (modo 1, o 2 en contrafase): Thevenin con VDD o GND detrás de <c>R_alto</c>/<c>R_bajo</c> de su intensidad; drenador abierto con
/// nivel 1, alta impedancia; PWM, el valor medio. Entrada: 10 GΩ a masa (<c>inputOhms</c>) más el pull-up o pull-down de
/// 45 kΩ si el firmware los activó (salvo en G34–G39, que no los tienen); los pulls siguen con el pin en salida. EN lleva el
/// pull-up de 10 kΩ de la placa. Simplificación declarada: el pad es lineal (en un corto da más corriente que el real), sin la
/// fuga de 50 nA ni los 2 pF del pin. Nodos: masa, VDD (el 3V3 del micro), EN y los pines, en el orden de sus GPIO.
/// </summary>
public sealed class McuPins : Element
{
    /// <summary>Resistencias equivalentes de la hoja del ESP32 por intensidad (FUN_DRV 0–3): VOH ≥ 0,8·VDD a IOH y VOL a IOL.</summary>
    public static ReadOnlySpan<double> HighOhms => [132, 66, 33, 16.5];

    public static ReadOnlySpan<double> LowOhms => [141, 70.7, 35.4, 17.7];

    public const double PullOhms = 45_000;
    public const double EnPullOhms = 10_000;

    private readonly int[] _gpios;
    private readonly double _inputOhms;
    private readonly PinState[] _states;
    private readonly double?[] _duty;
    private readonly (double Period, double High)[] _pulse;
    private readonly Driver[] _drivers;
    private readonly bool[] _driving;
    private readonly double[] _amps;

    public McuPins(int gnd, int vdd, int en, int[] pins, int[] gpios, double inputOhms = 1e10) : base([gnd, vdd, en, .. pins])
    {
        ArgumentNullException.ThrowIfNull(pins);
        ArgumentNullException.ThrowIfNull(gpios);
        if (pins.Length != gpios.Length) throw new ArgumentException("Un GPIO por pin.", nameof(gpios));
        _gpios = gpios;
        _inputOhms = inputOhms;
        _states = [.. gpios.Select(PinState.Reset)];
        _duty = new double?[pins.Length];
        _pulse = new (double, double)[pins.Length];
        _drivers = [.. pins.Select(p => new Driver(p, gnd))];
        _driving = new bool[pins.Length];
        _amps = new double[Nodes.Length];
    }

    /// <summary>GPIO de cada pin, en el orden de los nodos a partir del cuarto.</summary>
    public IReadOnlyList<int> Gpios => _gpios;

    public int IndexOf(int gpio) => Array.IndexOf(_gpios, gpio);

    public PinState State(int index) => _states[index];

    /// <summary>El firmware cambió el estado eléctrico del pin: se reestampa desde el próximo paso.</summary>
    public void SetState(int index, PinState state)
    {
        if (_states[index] == state) return;
        _states[index] = state;
        Invalidate();
    }

    /// <summary>Ciclo de trabajo de un PWM en el pin (null = sin PWM): con el pin en modo 2 se estampa su valor medio.</summary>
    public void SetPwm(int index, double? duty, double period = 0, double high = 0)
    {
        _pulse[index] = duty is null ? default : (period, high);
        if (_duty[index] == duty) return;
        _duty[index] = duty;
        Invalidate();
    }

    /// <summary>
    /// El PWM que el micro saca por el pin del nodo <paramref name="node"/> (periodo y ancho del pulso, s), o null: lo que lee un servo
    /// (§5.3), que mide el pulso y no el valor medio que ve el MNA.
    /// </summary>
    public (double Period, double High)? PulseOn(int node)
    {
        for (int i = 0; i < _duty.Length; i++)
            if (Nodes[3 + i] == node && _duty[i] is not null && _pulse[i].Period > 0 && _states[i].Mode == PinMode.PeripheralOutput) return _pulse[i];
        return null;
    }

    /// <summary>Todos los pines a su estado de reinicio: entrada sin pulls, como un micro sin firmware o que se cerró.</summary>
    public void ResetAll()
    {
        for (int i = 0; i < _states.Length; i++) (_states[i], _duty[i], _pulse[i]) = (PinState.Reset(_gpios[i]), null, default);
        Invalidate();
    }

    internal override void StampMatrix(Stamper s)
    {
        int gnd = Nodes[0], vdd = Nodes[1];
        s.Conductance(Nodes[2], vdd, 1 / EnPullOhms);
        for (int i = 0; i < _gpios.Length; i++)
        {
            int node = Nodes[3 + i];
            var st = _states[i];
            s.Conductance(node, gnd, 1 / _inputOhms);
            if (!CosimLayout.IsInputOnly(_gpios[i]))
            {
                if (st.PullUp) s.Conductance(node, vdd, 1 / PullOhms);
                if (st.PullDown) s.Conductance(node, gnd, 1 / PullOhms);
            }
            var d = _drivers[i];
            _driving[i] = true;
            bool output = (st.Mode is PinMode.GpioOutput or PinMode.PeripheralOutput) && !CosimLayout.IsInputOnly(_gpios[i]);
            if (!output)
            {
                d.StampOff(s);
                _driving[i] = false;
                continue;
            }
            int drive = st.Drive;
            if (st.Mode == PinMode.PeripheralOutput && _duty[i] is double duty && !st.OpenDrain)
            {
                double ohms = duty * HighOhms[drive] + (1 - duty) * LowOhms[drive];
                d.Stamp(s, 1 / ohms, 0, vdd, gnd, duty);
                d.StampFeed(s, vdd, gnd);
            }
            else if (st.Level && !st.OpenDrain)
            {
                d.Stamp(s, 1 / HighOhms[drive], 0, vdd, gnd, 1);
                d.StampFeed(s, vdd, gnd);
            }
            else if (!st.Level) d.Stamp(s, 1 / LowOhms[drive]);
            else
            {
                d.StampOff(s);
                _driving[i] = false;
            }
        }
    }

    internal override void StampRhs(Stamper s)
    {
        foreach (var d in _drivers) d.StampRhs(s);
    }

    internal override void Accept(Stamper s)
    {
        Array.Clear(_amps);
        int gnd = Nodes[0], vdd = Nodes[1];
        double v0 = s.V(gnd), vd = s.V(vdd);
        double en = (s.V(Nodes[2]) - vd) / EnPullOhms;
        _amps[2] += en;
        _amps[1] -= en;
        for (int i = 0; i < _gpios.Length; i++)
        {
            int k = 3 + i, node = Nodes[k];
            double v = s.V(node), leak = (v - v0) / _inputOhms;
            _amps[k] += leak;
            _amps[0] -= leak;
            var st = _states[i];
            if (!CosimLayout.IsInputOnly(_gpios[i]))
            {
                if (st.PullUp) { double a = (v - vd) / PullOhms; _amps[k] += a; _amps[1] -= a; }
                if (st.PullDown) { double a = (v - v0) / PullOhms; _amps[k] += a; _amps[0] -= a; }
            }
            if (_driving[i]) _drivers[i].Terminals(s, _amps, k, 0, 1);
        }
        Current = _amps[1];
        Power = 0;
    }

    internal override double?[] TerminalCurrents() => Known(_amps);
}
