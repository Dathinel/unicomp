// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Audio;
using Unicomp.Core.Cosim;

namespace Unicomp.Core.Devices.BuiltIn;

/// <summary>
/// Sensor de ultrasonidos HC-SR04 (hoja de ElecFreaks): un pulso de al menos 10 µs en TRIG manda 8 ciclos de 40 kHz (200 µs) y
/// ECHO queda alto lo que tarda el sonido en ir y volver: 2·d/c, con c = 331,3 + 0,606·T m/s. Fuera de 2–400 cm no hay eco
/// y ECHO vuelve a bajar a los 38 ms (lo que mide la placa real sin obstáculo). Mientras dura una medida ignora otro disparo.
/// La distancia sale de la magnitud <c>distancia</c> (cm) o, con física (F5), de lo que tenga delante (<c>distance</c>, m).
/// Los flancos de ECHO llevan su instante exacto (el micro mide el ancho al microsegundo aunque el paso del MNA sea de 100 µs).
/// </summary>
public sealed class HcSr04 : IDeviceModel
{
    private const int EchoUp = 1, EchoDown = 2;
    private const double BurstSeconds = 200e-6, NoEchoSeconds = 38e-3;
    private IDeviceHost? _host;
    private double _rise = double.NaN, _physics = double.NaN;
    private bool _busy;

    public HcSr04() => Info = new DeviceInfo("hc-sr04", "HC-SR04", 1, DeviceLevel.CSharp,
        [new("VCC", DevicePinRole.Power), new("GND", DevicePinRole.Ground), new("TRIG", DevicePinRole.Input), new("ECHO", DevicePinRole.Output)])
    {
        Supply = new DeviceSupply(4.5, 5.5),
        Source = "ElecFreaks HC-SR04: disparo de 10 µs, ráfaga de 8 ciclos a 40 kHz, eco de 2·d/c, alcance de 2 a 400 cm",
        Quantities = [new("distancia", "Distancia", "cm", 2, 450, 100), new("Taire", "Temperatura del aire", "°C", -10, 50, 20)],
    };

    public DeviceInfo Info { get; }

    public int Measurements { get; private set; }

    /// <summary>El ancho del último eco (s), o el de 38 ms sin obstáculo.</summary>
    public double LastEcho { get; private set; }

    public void Attach(IDeviceHost host)
    {
        _host = host;
        host.Quantities.TryAdd("distancia", 100);
        host.Quantities.TryAdd("Taire", 20);
        host.SetPin("ECHO", false);
    }

    public void OnPin(PinEvent e)
    {
        if (e.Pin != "TRIG") return;
        if (e.Level) { _rise = e.Time; return; }
        if (double.IsNaN(_rise) || _busy) return;
        double width = e.Time - _rise;
        _rise = double.NaN;
        if (width < 10e-6 - 1e-9) return;
        _busy = true;
        Measurements++;
        double cm = double.IsNaN(_physics) ? _host!.Quantities["distancia"] : _physics * 100;
        double c = 331.3 + 0.606 * _host!.Quantities["Taire"];
        LastEcho = cm is >= 2 and <= 400 ? 2 * cm / 100 / c : NoEchoSeconds;
        _host.Log("eco", $"{cm:0.0} cm → {LastEcho * 1e6:0} µs");
        _host.Schedule(e.Time + BurstSeconds, EchoUp);
    }

    public void OnTimer(int tag, double time)
    {
        if (tag == EchoUp)
        {
            _host!.SetPin("ECHO", true);
            _host.Schedule(time + LastEcho, EchoDown);
            return;
        }
        _host!.SetPin("ECHO", false);
        _busy = false;
    }

    public void Physics(IPhysicsContext ctx, double dt)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        _physics = ctx.TryRead("distance", out double m) ? m : double.NaN;
    }

    public void PhysicsDetached() => _physics = double.NaN;

    public DeviceVisual Visual => new(new Dictionary<string, double> { ["echo"] = _busy ? 1 : 0 });

    public IReadOnlyList<RegisterView> Registers => [new(0, "Último eco (µs)", 4, "r", (ulong)Math.Round(LastEcho * 1e6), []), new(4, "Medidas", 4, "r", (ulong)Measurements, [])];
}

/// <summary>
/// Zumbador activo (lleva oscilador: suena con continua) o pasivo (piezo: suena con la frecuencia que le den, tone()). Es un
/// <see cref="ISoundEmitter"/> (F6): el motor de audio sintetiza su onda cuadrada de banda limitada a su frecuencia y su ciclo
/// exactos, no la corriente del MNA (a 10 kHz no la representa); <c>on</c> y <c>frecuencia</c> siguen en <see cref="Visual"/> para el
/// altavoz del 3D, y cada cambio de tono en el registro. Activo: 2300 Hz de la hoja (TMB12A05); pasivo: la del PWM que le llega.
/// </summary>
public sealed class Buzzer(bool active) : IDeviceModel, ISoundEmitter
{
    /// <summary>Frecuencia del zumbador activo (TMB12A05).</summary>
    public const double ActiveHertz = 2300;

    private IDeviceHost? _host;
    private bool _level;
    private double _frequency;
    private double _duty = 0.5;

    public DeviceInfo Info { get; } = new(active ? "zumbador-activo" : "zumbador-pasivo", active ? "Zumbador activo" : "Zumbador pasivo", 1, DeviceLevel.CSharp,
        [new("+", DevicePinRole.Input), new("-", DevicePinRole.Ground)])
    {
        Source = active ? "TMB12A05: 2300 ± 300 Hz a 5 V, suena desde 3 V" : "Piezo pasivo de 9 mm: resonancia en 2,7 kHz, suena con la frecuencia del PWM",
    };

    /// <summary>Activo (lleva oscilador) o pasivo (suena con la frecuencia que le den).</summary>
    public bool IsActive => active;

    public bool Sounding => active ? _level : _frequency > 0;

    public double Frequency => active ? (_level ? ActiveHertz : 0) : _frequency;

    double ISoundEmitter.SoundFrequency => Frequency;

    double ISoundEmitter.SoundDuty => active ? 0.5 : _duty;

    public void Attach(IDeviceHost host) => _host = host;

    public void OnPin(PinEvent e) => _level = e.Level;

    public void OnPwm(string pin, PwmDescriptor d)
    {
        double f = d.Active && d.PeriodPs > 0 && d.Duty is > 0 and < 1 ? 1e12 / d.PeriodPs : 0;
        if (f > 0) _duty = d.Duty;
        if (f == _frequency) return;
        _frequency = f;
        _host?.Log("tono", f > 0 ? $"{f:0} Hz" : "silencio");
    }

    public DeviceVisual Visual => new(new Dictionary<string, double> { ["on"] = Sounding ? 1 : 0, ["frecuencia"] = Frequency });
}
