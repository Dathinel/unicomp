using Unicomp.Core.Catalog;
using Unicomp.Core.Cosim;

namespace Unicomp.Core.Devices.BuiltIn;

/// <summary>Lo que distingue un servo de otro: recorrido de pulsos, velocidad sin carga y banda muerta (hoja del fabricante).</summary>
public sealed record ServoSpec(string Id, string Name, double MinPulseUs, double MaxPulseUs, double Range, double SecondsPer60, double DeadbandUs, string Source);

/// <summary>
/// Servo de modelismo (SG90, MG996R): el ancho del pulso de control (PWM del micro, del PCA9685 o flancos sueltos) fija el
/// ángulo objetivo y el brazo va hacia él a la velocidad sin carga de la hoja; sin pulsos se queda donde está. El ángulo sale en
/// <see cref="Visual"/> (<c>angle</c>, 0..180°) para el cuerno del GLB. Sin física aún (F5): no hay par ni carga.
/// </summary>
public sealed class Servo : IDeviceModel
{
    public static readonly ServoSpec Sg90 = new("servo-sg90", "Servo SG90", 500, 2400, 180, 0.1, 10,
        "TowerPro SG90: 0,1 s/60° a 4,8 V, banda muerta 10 µs; recorrido de 500 a 2400 µs para 180° (el de las bibliotecas Servo y ESP32Servo)");

    public static readonly ServoSpec Mg996r = new("servo-mg996r", "Servo MG996R", 500, 2500, 180, 0.17, 5,
        "TowerPro MG996R: 0,17 s/60° a 4,8 V, banda muerta 5 µs; recorrido de 500 a 2500 µs para 180°");

    private const double TickSeconds = 0.005;
    private static readonly string[] SignalPins = ["S", "SIG", "SENAL"];
    private readonly ServoSpec _spec;
    private IDeviceHost? _host;
    private double _angle, _target, _from, _fromTime, _rise = double.NaN, _pulseUs;
    private bool _moving;

    public Servo(ServoSpec spec, ComponentDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(definition);
        _spec = spec;
        // Con el cable de tres hilos en la biblioteca (S, +, −) se usa cada uno; con el cable de un solo pin, ese pin es la señal.
        string signal = SignalPins.FirstOrDefault(p => definition.Pins.Any(x => x.Name == p)) ?? definition.Pins[0].Name;
        List<DevicePin> pins = [new("SIG", DevicePinRole.Input, signal)];
        if (definition.Pins.Any(p => p.Name == "+") && definition.Pins.Any(p => p.Name == "-"))
            pins.AddRange([new("+", DevicePinRole.Power), new("-", DevicePinRole.Ground)]);
        Info = new DeviceInfo(spec.Id, spec.Name, 1, DeviceLevel.CSharp, pins) { Source = spec.Source };
        _angle = _target = _from = spec.Range / 2;
    }

    public DeviceInfo Info { get; }

    /// <summary>El ángulo del brazo ahora (grados).</summary>
    public double Angle => _angle;

    /// <summary>El ancho del último pulso válido (µs); 0 si aún no llegó ninguno.</summary>
    public double PulseMicros => _pulseUs;

    public void Attach(IDeviceHost host) => _host = host;

    public void OnPwm(string pin, PwmDescriptor d)
    {
        if (!d.Active || d.PeriodPs == 0) return;
        double high = (d.Inverted ? d.PeriodPs - d.HighPs : d.HighPs) * 1e-6;
        Pulse(high, d.PeriodPs * 1e-6);
    }

    public void OnPin(PinEvent e)
    {
        if (e.Level) _rise = e.Time;
        else if (!double.IsNaN(_rise))
        {
            Pulse((e.Time - _rise) * 1e6, 20_000);
            _rise = double.NaN;
        }
    }

    /// <summary>Un pulso de <paramref name="us"/> µs cada <paramref name="periodUs"/>: fuera de 300–3000 µs o con periodo de menos de 2,5 ms no lo entiende.</summary>
    private void Pulse(double us, double periodUs)
    {
        if (us is < 300 or > 3000 || periodUs < 2500) return;
        if (Math.Abs(us - _pulseUs) < _spec.DeadbandUs && _pulseUs > 0) return;
        _pulseUs = us;
        double t = _host!.Time;
        Settle(t);
        _target = Math.Clamp((us - _spec.MinPulseUs) / (_spec.MaxPulseUs - _spec.MinPulseUs), 0, 1) * _spec.Range;
        (_from, _fromTime) = (_angle, t);
        if (!_moving && _target != _angle)
        {
            _moving = true;
            _host.Schedule(t + TickSeconds, 0);
        }
    }

    private void Settle(double t)
    {
        double rate = 60 / _spec.SecondsPer60;
        double reach = Math.Abs(_target - _from) / rate;
        _angle = t - _fromTime >= reach ? _target : _from + Math.Sign(_target - _from) * rate * (t - _fromTime);
    }

    public void OnTimer(int tag, double time)
    {
        Settle(time);
        if (_angle == _target) _moving = false;
        else _host!.Schedule(time + TickSeconds, 0);
    }

    public DeviceVisual Visual => new(new Dictionary<string, double> { ["angle"] = _angle, ["target"] = _target });

    public DeviceState Snapshot() => new(new Dictionary<string, double> { ["angle"] = _angle, ["target"] = _target, ["pulse"] = _pulseUs });

    public void Restore(DeviceState s)
    {
        ArgumentNullException.ThrowIfNull(s);
        _angle = _from = s.Values.GetValueOrDefault("angle", _angle);
        _target = s.Values.GetValueOrDefault("target", _angle);
        _pulseUs = s.Values.GetValueOrDefault("pulse");
        _fromTime = _host?.Time ?? 0;
        // A medio camino: sigue hacia el objetivo con su agenda.
        if (_host is not null && !_moving && _target != _angle)
        {
            _moving = true;
            _host.Schedule(_fromTime + TickSeconds, 0);
        }
    }
}
