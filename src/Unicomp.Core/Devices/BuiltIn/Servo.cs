// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Catalog;
using Unicomp.Core.Cosim;
using Unicomp.Core.Simulation;

namespace Unicomp.Core.Devices.BuiltIn;

/// <summary>
/// Lo que distingue un servo de otro (hoja del fabricante): recorrido de pulsos, velocidad sin carga y banda muerta, y para la física
/// (§5.3) el par de bloqueo (N·m) a la tensión nominal (los dos escalan con V/Vnom) y la corriente en reposo y bloqueado.
/// </summary>
public sealed record ServoSpec(string Id, string Name, double MinPulseUs, double MaxPulseUs, double Range, double SecondsPer60, double DeadbandUs, string Source)
{
    public double StallTorque { get; init; }
    public double NominalVolts { get; init; } = 4.8;
    public double IdleAmps { get; init; } = 0.01;
    public double StallAmps { get; init; }

    /// <summary>Velocidad sin carga a la tensión nominal (rad/s).</summary>
    public double NoLoadSpeed => Math.PI / 3 / SecondsPer60;

    /// <summary>La banda muerta pasada a ángulo (rad).</summary>
    public double DeadbandAngle => DeadbandUs / (MaxPulseUs - MinPulseUs) * Range * Math.PI / 180;
}

/// <summary>
/// Servo de modelismo (SG90, MG996R): el ancho del pulso de control (PWM del micro, del PCA9685 o flancos sueltos) fija el
/// ángulo objetivo y el brazo va hacia él a la velocidad sin carga de la hoja; sin pulsos se queda donde está. El ángulo sale en
/// <see cref="Visual"/> (<c>angle</c>, 0..180°) para el cuerno del GLB. Con la pieza acoplada a la física (F5), su cara física pide ese
/// ángulo al eje (<c>target</c>) y el brazo está donde lo deja la física, con su par y su carga (<c>Physics.ServoDrive</c>).
/// </summary>
public sealed class Servo : IDeviceModel
{
    public static readonly ServoSpec Sg90 = new("servo-sg90", "Servo SG90", 500, 2400, 180, 0.1, 10,
        "TowerPro SG90: 0,1 s/60° a 4,8 V, banda muerta 10 µs; recorrido de 500 a 2400 µs para 180° (el de las bibliotecas Servo y ESP32Servo); 1,8 kgf·cm, bloqueo 650 mA (verificar con la hoja)")
    { StallTorque = 1.8 * 9.80665e-2, StallAmps = 0.65 };

    public static readonly ServoSpec Mg996r = new("servo-mg996r", "Servo MG996R", 500, 2500, 180, 0.17, 5,
        "TowerPro MG996R: 0,17 s/60° a 4,8 V, banda muerta 5 µs; recorrido de 500 a 2500 µs para 180°; 9,4 kgf·cm, bloqueo 2,5 A (verificar con la hoja)")
    { StallTorque = 9.4 * 9.80665e-2, StallAmps = 2.5 };

    private const double TickSeconds = 0.005;
    private static readonly string[] SignalPins = ["S", "SIG", "SENAL"];
    private readonly ServoSpec _spec;
    private IDeviceHost? _host;
    private double _angle, _target, _from, _fromTime, _rise = double.NaN, _pulseUs;
    private bool _moving, _physical;
    private readonly bool _wired;
    private QuiescentLoad? _load;

    public Servo(ServoSpec spec, ComponentDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(definition);
        _spec = spec;
        // Con el cable de tres hilos en la biblioteca (S, +, −) se usa cada uno; con el cable de un solo pin, ese pin es la señal.
        string signal = SignalPins.FirstOrDefault(p => definition.Pins.Any(x => x.Name == p)) ?? definition.Pins[0].Name;
        List<DevicePin> pins = [new("SIG", DevicePinRole.Input, signal)];
        _wired = definition.Pins.Any(p => p.Name == "+") && definition.Pins.Any(p => p.Name == "-");
        if (_wired) pins.AddRange([new("+", DevicePinRole.Power), new("-", DevicePinRole.Ground)]);
        Info = new DeviceInfo(spec.Id, spec.Name, 1, DeviceLevel.CSharp, pins) { Source = spec.Source };
        _angle = _target = _from = spec.Range / 2;
    }

    public DeviceInfo Info { get; }

    public ServoSpec Spec => _spec;

    /// <summary>El ángulo del brazo ahora (grados).</summary>
    public double Angle => _angle;

    /// <summary>El ancho del último pulso válido (µs); 0 si aún no llegó ninguno.</summary>
    public double PulseMicros => _pulseUs;

    public void Attach(IDeviceHost host) => _host = host;

    /// <summary>Lo que consume del + al − (A): en reposo la corriente de la hoja; con física, la que da el par que hace el eje.</summary>
    public double Amps => _load?.Amps ?? 0;

    /// <summary>
    /// Cara eléctrica del cable de tres hilos: una carga del + al − (la del consumo en reposo, como el Iq de un integrado). Con física la
    /// cambia el par del eje (<c>current</c> de <c>Physics.ServoDrive</c>): un servo bloqueado tira de su fuente y la hace caer.
    /// </summary>
    public Element? Electrical(ElementContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        return _wired ? _load = new QuiescentLoad(ctx.Node("+"), ctx.Node("-"), _spec.IdleAmps) : null;
    }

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
        if (!_moving && !_physical && _target != _angle)
        {
            _moving = true;
            _host.Schedule(t + TickSeconds, 0);
        }
    }

    private void Settle(double t)
    {
        if (_physical) return;
        double rate = 60 / _spec.SecondsPer60;
        double reach = Math.Abs(_target - _from) / rate;
        _angle = t - _fromTime >= reach ? _target : _from + Math.Sign(_target - _from) * rate * (t - _fromTime);
    }

    public void OnTimer(int tag, double time)
    {
        if (_physical) { _moving = false; return; }
        Settle(time);
        if (_angle == _target) _moving = false;
        else _host!.Schedule(time + TickSeconds, 0);
    }

    /// <summary>Con física, el brazo es el del eje: se pide el ángulo del último pulso (sin pulso, suelto) y se lee dónde quedó.</summary>
    public void Physics(IPhysicsContext ctx, double dt)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ctx.Apply("target", _pulseUs > 0 ? _target * Math.PI / 180 : double.NaN);
        if (_load is not null && ctx.TryRead("current", out double amps)) _load.Amps = Math.Max(amps, _spec.IdleAmps);
        if (!ctx.TryRead("angle", out double rad)) return;
        _physical = true;
        _angle = rad * 180 / Math.PI;
    }

    /// <summary>Sin eje, el brazo sigue desde donde quedó hacia el último pulso (si lo hubo), a la velocidad de la hoja, y consume lo del reposo.</summary>
    public void PhysicsDetached()
    {
        if (!_physical) return;
        _physical = false;
        if (_load is not null) _load.Amps = _spec.IdleAmps;
        if (_pulseUs <= 0) _target = _angle;
        double t = _host!.Time;
        (_from, _fromTime) = (_angle, t);
        if (!_moving && _target != _angle)
        {
            _moving = true;
            _host.Schedule(t + TickSeconds, 0);
        }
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
