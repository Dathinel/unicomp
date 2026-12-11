// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Cosim;
using Unicomp.Core.Catalog;
using Unicomp.Core.Simulation;

namespace Unicomp.Core.Devices.BuiltIn;

/// <summary>Un driver de paso a paso con STEP/DIR: tabla de micropasos según sus pines MS, y nombres de sus pines en la pieza.</summary>
public sealed record StepDriverSpec(string Id, string Name, string Prefix, string[] MicrostepPins, Func<int, int> Microsteps, bool HasSleepReset, string Source);

/// <summary>
/// Driver STEP/DIR (A4988, TMC2208 en modo autónomo): cada flanco de subida de STEP avanza un micropaso en el sentido de DIR,
/// con la resolución que fijan MS1–MS3 al dar el paso; EN alto (activo bajo) suelta el motor y RESET o SLEEP bajos (A4988)
/// ignoran los pasos y llevan el traductor a su posición de origen. El ángulo del eje sale en <see cref="Visual"/> como
/// <c>angle@&lt;salida 1A&gt;</c>, para el motor que cuelga de las salidas (NEMA 17: 200 pasos por vuelta, parámetro
/// <c>pasosPorVuelta</c>). Las resistencias internas de los pines de la hoja van en la cara eléctrica.
/// Con física, su cara física pide ese ángulo al eje del motor (<c>Physics.StepperDrive</c>: par de retención y pasos perdidos) y
/// <c>angle@</c> es el del eje.
/// shortcut: las bobinas no se estampan en el MNA (sin corriente del motor en el circuito).
/// </summary>
public sealed class StepDriver : IDeviceModel
{
    public static readonly StepDriverSpec A4988 = new("a4988", "A4988", "A4988_", ["MS1", "MS2", "MS3"],
        ms => ms switch { 0 => 1, 1 => 2, 2 => 4, 3 => 8, _ => 16 }, true,
        "Allegro A4988 (rev. 6): tabla 1 de micropasos (MS1 + 2·MS2 + 4·MS3: 1, 2, 4, 8 y 16), pull-down de 100 kΩ en MS1 y de 50 kΩ en MS2 y MS3; SLEEP con 10 kΩ a VDD en la placa de Pololu");

    public static readonly StepDriverSpec Tmc2208 = new("tmc2208", "TMC2208", "TMC2208_", ["MS1", "MS2"],
        ms => ms switch { 0 => 8, 1 => 2, 2 => 4, _ => 16 }, false,
        "Trinamic TMC2208 (rev. 1.13): §4.3 modo STEP/DIR autónomo, tabla de MS1/MS2 (8, 2, 4 y 16 micropasos, interpolados a 256)");

    private readonly StepDriverSpec _spec;
    private readonly bool[] _ms;
    private bool _dir, _enHigh, _sleepLow, _resetLow;
    private long _microsteps;
    private int _lastResolution = 1;
    private IDeviceHost? _host;
    private double _stepsPerTurn = 200;

    public StepDriver(StepDriverSpec spec, ComponentDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(definition);
        _spec = spec;
        _ms = new bool[spec.MicrostepPins.Length];
        List<DevicePin> pins =
        [
            new("VDD", DevicePinRole.Power, spec.Prefix + "VDD"), new("GND", DevicePinRole.Ground, spec.Prefix + "GND"),
            new("STEP", DevicePinRole.Input, spec.Prefix + "STEP"), new("DIR", DevicePinRole.Input, spec.Prefix + "DIR"),
            new("EN", DevicePinRole.Input, spec.Prefix + "EN"),
            .. spec.MicrostepPins.Select(p => new DevicePin(p, DevicePinRole.Input, spec.Prefix + p)),
        ];
        if (spec.HasSleepReset) pins.AddRange([new("SLP", DevicePinRole.Input, spec.Prefix + "SLP"), new("RST", DevicePinRole.Input, spec.Prefix + "RST")]);
        Info = new DeviceInfo(spec.Id, spec.Name, 1, DeviceLevel.CSharp, pins) { Supply = new DeviceSupply(3.0, 5.5), Source = spec.Source };
        Motor = spec.Prefix + "1A";
        // El A4988 de Pololu lleva SLEEP a VDD; sin cablear, RESET queda al aire y la placa no da pasos (como la real).
        (_sleepLow, _resetLow) = (false, spec.HasSleepReset);
    }

    public DeviceInfo Info { get; }

    /// <summary>El pin de la pieza que va al motor: su ángulo sale como <c>angle@</c> este pin.</summary>
    public string Motor { get; }

    public long Microsteps => _microsteps;

    public bool Enabled => !_enHigh && !_sleepLow && !_resetLow;

    /// <summary>Ángulo que piden los pasos (grados), con la resolución de cada paso tal como se dio.</summary>
    public double Angle { get; private set; }

    /// <summary>Ángulo del eje en la física (grados); null sin física.</summary>
    public double? Shaft { get; private set; }

    /// <summary>Deshabilitado, el driver no da corriente a las bobinas: pide al eje que quede suelto (NaN).</summary>
    public void Physics(IPhysicsContext ctx, double dt) => Shaft = StepperPhysics.Follow(ctx, Enabled ? Angle : double.NaN);

    public void PhysicsDetached() => Shaft = null;

    public void Attach(IDeviceHost host)
    {
        _host = host;
        _stepsPerTurn = host.Param("pasosPorVuelta", 200);
    }

    public Element? Electrical(ElementContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        int gnd = ctx.Node(_spec.Prefix + "GND"), vdd = ctx.Node(_spec.Prefix + "VDD");
        var pulls = new List<(int, int, double)>();
        if (_spec.HasSleepReset)
        {
            pulls.Add((ctx.Node(_spec.Prefix + "MS1"), gnd, 100e3));
            pulls.Add((ctx.Node(_spec.Prefix + "MS2"), gnd, 50e3));
            pulls.Add((ctx.Node(_spec.Prefix + "MS3"), gnd, 50e3));
            pulls.Add((ctx.Node(_spec.Prefix + "SLP"), vdd, 10e3));
        }
        else
        {
            // TMC2208: MS1 y MS2 con pull-down interno. EN no lleva resistencia en el modelo: al aire lee bajo y el driver queda activo.
            pulls.Add((ctx.Node(_spec.Prefix + "MS1"), gnd, 100e3));
            pulls.Add((ctx.Node(_spec.Prefix + "MS2"), gnd, 100e3));
        }
        return new PullResistors(pulls);
    }

    public void OnPin(PinEvent e)
    {
        switch (e.Pin)
        {
            case "DIR": _dir = e.Level; break;
            case "EN": _enHigh = e.Level; break;
            case "SLP": _sleepLow = !e.Level; break;
            case "RST":
                _resetLow = !e.Level;
                // RESET lleva el traductor a «home» (45° eléctricos): el eje se queda donde estaba, la cuenta de micropasos vuelve a 0.
                if (_resetLow) _microsteps = 0;
                break;
            case "STEP" when e.Level && Enabled:
                int ms = 0;
                for (int i = 0; i < _ms.Length; i++) ms |= (_ms[i] ? 1 : 0) << i;
                _lastResolution = _spec.Microsteps(ms);
                _microsteps += _dir ? 1 : -1;
                Angle += (_dir ? 1 : -1) * 360.0 / (_stepsPerTurn * _lastResolution);
                break;
            default:
                int k = Array.IndexOf(_spec.MicrostepPins, e.Pin);
                if (k >= 0) _ms[k] = e.Level;
                break;
        }
    }

    public DeviceVisual Visual => new(new Dictionary<string, double> { [$"angle@{Motor}"] = Shaft ?? Angle, ["enabled"] = Enabled ? 1 : 0, ["microsteps"] = _lastResolution });

    public IReadOnlyList<RegisterView> Registers =>
    [
        new(0, "Estado", 1, "r", (ulong)((Enabled ? 1 : 0) | (_dir ? 2 : 0) | (_enHigh ? 4 : 0) | (_sleepLow ? 8 : 0) | (_resetLow ? 16 : 0)),
            [new("RESET", 4, 4), new("SLEEP", 3, 3), new("EN", 2, 2), new("DIR", 1, 1), new("ACTIVO", 0, 0)]),
        new(1, "Micropasos", 4, "r", (ulong)_microsteps, []),
    ];

    public DeviceState Snapshot() => new(new Dictionary<string, double> { ["angle"] = Angle, ["microsteps"] = _microsteps });

    public void Restore(DeviceState s)
    {
        ArgumentNullException.ThrowIfNull(s);
        Angle = s.Values.GetValueOrDefault("angle");
        _microsteps = (long)s.Values.GetValueOrDefault("microsteps");
    }
}

/// <summary>
/// ULN2003 con el 28BYJ-48: las entradas IN1–IN4 encienden cada bobina (y su LED) y la secuencia de bobinas encendidas marca la
/// posición del rotor en medios pasos (8 por ciclo eléctrico, 64 por vuelta del rotor) con la reductora de 63,68395:1 (hoja de
/// Kiatronics: 5,625°/64 por medio paso). Pasos más rápidos que el máximo arrastre (parámetro <c>pasosMaxPorSegundo</c>, 1000
/// medios pasos por segundo a 5 V) se pierden, como en el motor real. El eje sale como <c>angle@A</c> (la primera salida del zócalo, el hilo azul).
/// Con física, el eje es el de <c>Physics.StepperDrive</c> (par e inercia, pasos perdidos por la carga).
/// shortcut: sin la corriente de las bobinas en el MNA.
/// </summary>
public sealed class Uln2003Stepper : IDeviceModel
{
    // Medio paso de la secuencia de 8: IN1..IN4 como bits 0..3 (el orden de la biblioteca Stepper y de AccelStepper HALF4WIRE).
    private static readonly int[] Sequence = [0b0001, 0b0011, 0b0010, 0b0110, 0b0100, 0b1100, 0b1000, 0b1001];
    private const double Gear = 63.68395;
    private readonly bool[] _in = new bool[4];
    private IDeviceHost? _host;
    private int _phase = -1;
    private double _lastStep = double.NegativeInfinity, _maxRate = 1000;

    public Uln2003Stepper() => Info = new DeviceInfo("uln2003-28byj48", "ULN2003 con 28BYJ-48", 1, DeviceLevel.CSharp,
        [new("+", DevicePinRole.Power), .. Enumerable.Range(1, 4).Select(i => new DevicePin($"IN{i}", DevicePinRole.Input))])
    {
        Supply = new DeviceSupply(5, 12),
        Source = "Kiatronics 28BYJ-48: 5,625°/64 por medio paso, reductora 63,68395:1; ULN2003A de TI: entradas de 2,7 kΩ",
    };

    public DeviceInfo Info { get; }

    public long HalfSteps { get; private set; }

    public long LostSteps { get; private set; }

    public double Angle => HalfSteps * 360.0 / (64 * Gear);

    /// <summary>Ángulo del eje en la física (grados); null sin física.</summary>
    public double? Shaft { get; private set; }

    /// <summary>Con las cuatro bobinas apagadas el motor está desenergizado: suelta el eje, como un driver de STEP/DIR deshabilitado.</summary>
    public void Physics(IPhysicsContext ctx, double dt) => Shaft = StepperPhysics.Follow(ctx, _in.Any(c => c) ? Angle : double.NaN);

    public void PhysicsDetached() => Shaft = null;

    public void Attach(IDeviceHost host)
    {
        _host = host;
        _maxRate = host.Param("pasosMaxPorSegundo", 1000);
    }

    public void OnPin(PinEvent e)
    {
        int k = e.Pin is ['I', 'N', var d] ? d - '1' : -1;
        if (k is < 0 or > 3) return;
        _in[k] = e.Level;
        int coils = (_in[0] ? 1 : 0) | (_in[1] ? 2 : 0) | (_in[2] ? 4 : 0) | (_in[3] ? 8 : 0);
        int phase = Array.IndexOf(Sequence, coils);
        if (phase < 0) return;
        if (_phase < 0) { _phase = phase; return; }
        // Los cuatro pines cambian uno tras otro en pocos µs: lo que pasa dentro de 50 µs es un solo cambio de la secuencia,
        // medido desde la fase de antes (el rotor no sigue los estados intermedios).
        if (e.Time - _burstStart > 50e-6)
        {
            (_basePhase, _burstStart, _applied) = (_phase, e.Time, 0);
            _burstLost = (e.Time - _lastStep) * _maxRate < 0.999;
        }
        _phase = phase;
        int delta = ((phase - _basePhase) % 8 + 8) % 8;
        // Dos medios pasos (paso entero) o uno; cuatro (el opuesto) no define sentido.
        int step = delta switch { 1 => 1, 2 => 2, 7 => -1, 6 => -2, _ => 0 };
        if (step == _applied) return;
        if (_burstLost)
        {
            LostSteps += Math.Abs(step) - Math.Abs(_applied);
            if (_applied == 0) _host?.Log("bobinas", $"paso perdido: {(e.Time - _lastStep) * 1e3:0.###} ms entre pasos");
        }
        else HalfSteps += step - _applied;
        _applied = step;
        _lastStep = _burstStart;
    }

    private int _basePhase, _applied;
    private double _burstStart = double.NegativeInfinity;
    private bool _burstLost;

    public DeviceVisual Visual => new(new Dictionary<string, double>
    {
        ["angle@A"] = Shaft ?? Angle,
        ["led1"] = _in[0] ? 1 : 0, ["led2"] = _in[1] ? 1 : 0, ["led3"] = _in[2] ? 1 : 0, ["led4"] = _in[3] ? 1 : 0,
    });

    public IReadOnlyList<RegisterView> Registers =>
    [
        new(0, "Bobinas", 1, "r", (ulong)((_in[0] ? 1 : 0) | (_in[1] ? 2 : 0) | (_in[2] ? 4 : 0) | (_in[3] ? 8 : 0)), [new("IN4", 3, 3), new("IN3", 2, 2), new("IN2", 1, 1), new("IN1", 0, 0)]),
        new(1, "Medios pasos", 4, "r", (ulong)HalfSteps, []),
        new(5, "Pasos perdidos", 4, "r", (ulong)LostSteps, []),
    ];

    public DeviceState Snapshot() => new(new Dictionary<string, double> { ["halfSteps"] = HalfSteps, ["lost"] = LostSteps, ["phase"] = _phase });

    public void Restore(DeviceState s)
    {
        ArgumentNullException.ThrowIfNull(s);
        HalfSteps = (long)s.Values.GetValueOrDefault("halfSteps");
        LostSteps = (long)s.Values.GetValueOrDefault("lost");
        _phase = (int)s.Values.GetValueOrDefault("phase", -1);
    }
}

/// <summary>La cara física de un driver de paso a paso: pide al eje el ángulo de los pasos y devuelve dónde quedó (grados).</summary>
internal static class StepperPhysics
{
    public static double? Follow(IPhysicsContext ctx, double degrees)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ctx.Apply("target", degrees * Math.PI / 180);
        return ctx.TryRead("angle", out double rad) ? rad * 180 / Math.PI : null;
    }
}

/// <summary>Resistencias fijas de un dispositivo (pull-up y pull-down internos): pares de nodos con su valor en ohmios.</summary>
public sealed class PullResistors(IReadOnlyList<(int A, int B, double Ohms)> pulls) : Element([.. pulls.SelectMany(p => new[] { p.A, p.B })])
{
    internal override void StampMatrix(Stamper s)
    {
        foreach (var (a, b, ohms) in pulls)
            if (a != b) s.Conductance(a, b, 1 / ohms);
    }
}
