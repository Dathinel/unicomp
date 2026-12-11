// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Cad.Kernel;
using Unicomp.Core.Mechanics;
using Unicomp.Core.Simulation;
using Unicomp.Core.Sync;
using Quat = System.Numerics.Quaternion;
using Vec3 = System.Numerics.Vector3;

namespace Unicomp.Core.Physics;

/// <summary>
/// Pulsador o final de carrera por contacto (§5.3): un émbolo propio (un cilindro pequeño) en una deslizadera hacia dentro de la caja,
/// con su recorrido y una fuerza de retorno igual a la de accionamiento (motor de posición con la fuerza limitada: hasta esa fuerza no
/// se hunde, por encima va al fondo). Cierra cuando el émbolo pasa de ClosesAt; el instante sale interpolado dentro del paso de física
/// y el contacto eléctrico (el <see cref="Switch"/> del modelo de hoy, D-008) cambia en el paso del MNA que le toca.
/// </summary>
public sealed record SwitchSpec(double Travel, double ClosesAt, double Force, double CapRadius, double CapHeight, double CapMass)
{
    /// <summary>Pulsador táctil 6×6 (Omron B3F y equivalentes): 0,25 mm de recorrido, 1,6 N (verificar con la hoja), émbolo Ø3,5.</summary>
    public static SwitchSpec Tact6x6 { get; } = new(0.25e-3, 0.15e-3, 1.6, 1.75e-3, 1.5e-3, 0.05e-3);

    /// <summary>Microrruptor de final de carrera (KW11 sin palanca): 1,2 mm hasta que salta, 1,5 mm de recorrido, 0,5 N (verificar).</summary>
    public static SwitchSpec Microswitch { get; } = new(1.5e-3, 1.2e-3, 0.5, 1.5e-3, 2e-3, 0.1e-3);
}

public sealed class ContactSwitch(string housingPart, Point3d tipMm, Point3d outward, SwitchSpec spec, string? reference = null) : IPhysicsDevice
{
    private int _slider = -1;
    private Switch? _switch;
    private readonly EdgeQueue _edges = new();
    private double _last;

    public string Name => reference ?? housingPart;
    public SwitchSpec Spec => spec;
    /// <summary>El cuerpo del émbolo (−1 si no se pudo crear).</summary>
    public int Cap { get; private set; } = -1;
    /// <summary>Cuánto está hundido (m).</summary>
    public double Pressed { get; private set; }
    public bool Closed { get; private set; }
    /// <summary>Cuándo cerró y abrió (s de la física), interpolado dentro del paso.</summary>
    public List<SensorEdge> History { get; } = [];

    public void Attach(PhysicsScene scene)
    {
        ArgumentNullException.ThrowIfNull(scene);
        (_slider, Cap, Pressed, Closed, _last) = (-1, -1, 0, false, 0);
        History.Clear();
        _edges.Clear();
        if (scene.PartIn(housingPart) is not { } p || scene.FrameOf(housingPart) is not { } frame) return;
        var dir = PhysicsDevice.Unit(frame.Rotate(outward));
        var tip = PhysicsDevice.Meters(frame.Apply(tipMm));
        var w = scene.World;
        int shape = w.Cylinder(spec.CapHeight / 2, spec.CapRadius);
        var center = tip - dir * (float)(spec.CapHeight / 2);
        Cap = w.AddBody(new BodySpec(shape, BodyMotion.Dynamic, center, PhysicsDevice.FromY(dir)) { Mass = spec.CapMass, Ccd = true, LinearDamping = 0, AngularDamping = 0 });
        w.IgnorePair(p.Body, Cap);
        // Hacia dentro es positivo: de 0 (suelto) a Travel (al fondo).
        _slider = w.Slider(p.Body, Cap, center, -dir, PhysicsDevice.Normal(dir), 0, spec.Travel);
        // Muelle rígido (por encima de los 2 kHz de los subpasos) con la fuerza limitada: no cede hasta la de accionamiento y luego va al fondo.
        w.Motor(_slider, MotorMode.Position, 0, spec.Force, frequency: 5000, damping: 1);
    }

    public void Couple(CircuitSimulation? circuit)
    {
        // Al soltar la física el contacto vuelve a reposo (abierto): no se queda pulsado por el último paso.
        if (_switch is not null && circuit is null) _switch.Closed = false;
        _switch = reference is not null ? circuit?.Elements.GetValueOrDefault(reference) as Switch : null;
        if (_switch is not null) _switch.Closed = Closed;
    }

    public void After(PhysicsScene scene, double dt)
    {
        if (_slider < 0) return;
        double now = scene.World.JointValue(_slider);
        // Histéresis de un 20 % del punto de cierre: el contacto no rebota por el ruido del resolvedor.
        double threshold = Closed ? spec.ClosesAt * 0.8 : spec.ClosesAt;
        if (Closed ? now < threshold : now >= threshold)
        {
            double f = Math.Abs(now - _last) > 1e-12 ? Math.Clamp((threshold - _last) / (now - _last), 0, 1) : 1;
            double at = scene.Time - dt + f * dt;
            Closed = !Closed;
            History.Add(new SensorEdge(at, Closed));
            _edges.Add(at, Closed);
        }
        (_last, Pressed) = (now, now);
    }

    public void BeforeCircuitStep(double time, double dt)
    {
        foreach (var e in _edges.Due(time, dt))
            if (_switch is not null) _switch.Closed = e.Level;
    }
}

/// <summary>Un imán permanente de disco en un cuerpo: su centro y su eje norte en el marco de la pieza (mm) y su momento (A·m²).</summary>
public sealed record MagnetOnPart(string Part, Point3d Center, Point3d North, double Moment)
{
    /// <summary>Momento de un disco de Ø d × h (mm) con remanencia Br (T): m = Br·V/μ0.</summary>
    public static double MomentOf(double diameter, double height, double br) => br * Math.PI * diameter * diameter / 4 * height * 1e-9 / MagneticProbe.Mu0;

    /// <summary>Un disco del catálogo de comerciales (eje Y propio, base en el origen); Br, la media de su grado.</summary>
    public static MagnetOnPart? FromCommercial(MechPart part, CommercialLibrary library, bool northDown = false)
    {
        ArgumentNullException.ThrowIfNull(part);
        ArgumentNullException.ThrowIfNull(library);
        if (library.Magnets.Discs.FirstOrDefault(d => d.Designation == part.DefinitionId) is not { } disc) return null;
        var grade = library.Magnets.Grades.FirstOrDefault(g => g.Grade == disc.Grade);
        double br = grade is null ? 1.2 : (grade.BrMin + grade.BrMax) / 2;
        return new MagnetOnPart(part.Id, new Point3d(0, disc.Height / 2, 0), new Point3d(0, northDown ? -1 : 1, 0), MomentOf(disc.Diameter, disc.Height, br));
    }
}

/// <summary>
/// Un sensor Hall en la escena (§5.3): el campo de dipolo de cada imán, B = μ0/4π·(3(m·r̂)r̂ − m)/r³, en la posición del sensor y
/// proyectado en su eje sensible. Da el campo a cualquier instante dentro del paso moviendo cada imán con la velocidad de su cuerpo
/// (giro y traslación rígidos), así el MNA ve la forma del pulso aunque un imán pase en menos de un milisegundo. Para el MNA lo da en
/// las unidades del modelo del KY-024 (1 = <see cref="Unit"/> teslas).
/// </summary>
/// <remarks>Con <paramref name="onPart"/>, el punto y el eje van en el marco de esa pieza y siguen dónde está en la escena (el 49E en un carro).</remarks>
public sealed class MagneticProbe(IReadOnlyList<MagnetOnPart> magnets, Point3d sensorMm, Point3d axis, string? reference = null, string? onPart = null) : IPhysicsDevice, IMagneticField
{
    public const double Mu0 = 4e-7 * Math.PI;

    private readonly record struct Live(int Body, Vec3 Center, Vec3 Moment, Vec3 Com, Vec3 V, Vec3 W);

    private Live[] _live = [];
    private double _t0, _offset;
    private Element? _coupled;
    private CircuitSimulation? _circuit;
    private Vec3 _sensor = PhysicsDevice.Meters(sensorMm);
    private Vec3 _axis = PhysicsDevice.Unit(axis);

    public string Name => reference ?? "Hall";
    /// <summary>Teslas que valen 1 en el modelo del sensor (el pico de un imán del estímulo): 45 mT para el 49E del KY-024.</summary>
    public double Unit { get; init; } = 0.045;

    /// <summary>El campo en el eje del sensor (T) ahora.</summary>
    public double Tesla => FieldAt(_t0);

    public void Attach(PhysicsScene scene)
    {
        ArgumentNullException.ThrowIfNull(scene);
        _t0 = scene.Time;
        Read(scene);
    }

    public void Couple(CircuitSimulation? circuit)
    {
        // Suelta el sensor de antes (al desacoplar la física en marcha vuelve a su estímulo en Hz).
        switch (_coupled)
        {
            case HallModule m when ReferenceEquals(m.Field, this): m.Field = null; break;
            case HallSwitchModule s when ReferenceEquals(s.Field, this): s.Field = null; break;
            case HallSensor h when ReferenceEquals(h.Field, this): h.Field = null; break;
        }
        (_coupled, _circuit, _offset) = (null, circuit, 0);
        if (reference is null || circuit is null) return;
        _coupled = circuit.Elements.GetValueOrDefault(reference);
        switch (_coupled)
        {
            case HallModule m: m.Field = this; break;
            case HallSwitchModule s: s.Field = this; break;
            case HallSensor h: h.Field = this; break;
        }
    }

    /// <summary>El reloj del MNA y el de la física no tienen por qué empezar juntos (la física se acopla con la simulación en marcha): se guarda la diferencia.</summary>
    public void BeforeCircuitStep(double time, double dt)
    {
        if (_circuit is not null) _offset = time - _circuit.Simulator.Time;
    }

    public void After(PhysicsScene scene, double dt)
    {
        // El campo de [t, t + 1 ms] sale de las poses del principio del paso que acaba de dar la física y de sus velocidades.
        _t0 = scene.Time;
        Read(scene);
    }

    private void Read(PhysicsScene scene)
    {
        if (onPart is not null && scene.FrameOf(onPart) is { } at)
        {
            _sensor = PhysicsDevice.Meters(at.Apply(sensorMm));
            _axis = PhysicsDevice.Unit(at.Rotate(axis));
        }
        var live = new List<Live>(magnets.Count);
        foreach (var m in magnets)
        {
            if (scene.PartIn(m.Part) is not { } p || scene.FrameOf(m.Part) is not { } frame) continue;
            var (v, w) = scene.World.Velocity(p.Body);
            live.Add(new Live(p.Body, PhysicsDevice.Meters(frame.Apply(m.Center)), PhysicsDevice.Unit(frame.Rotate(m.North)) * (float)m.Moment,
                scene.World.Mass(p.Body).Center, v, w));
        }
        _live = [.. live];
    }

    /// <summary>Campo (T) en el eje del sensor en el instante <paramref name="time"/> de la física.</summary>
    public double FieldAt(double time)
    {
        double tau = time - _t0, b = 0;
        foreach (var m in _live)
        {
            var center = m.Center;
            var moment = m.Moment;
            if (tau != 0 && (m.W.LengthSquared() > 0 || m.V.LengthSquared() > 0))
            {
                float angle = m.W.Length() * (float)tau;
                // tau va hacia atrás dentro del paso (el MNA pregunta por instantes anteriores a _t0): el ángulo es negativo.
                var q = angle != 0 ? Quat.CreateFromAxisAngle(Vec3.Normalize(m.W), angle) : Quat.Identity;
                center = m.Com + m.V * (float)tau + Vec3.Transform(center - m.Com, q);
                moment = Vec3.Transform(moment, q);
            }
            b += Dipole(moment, _sensor - center);
        }
        return b;
    }

    private double Dipole(Vec3 moment, Vec3 r)
    {
        double d = r.Length();
        if (d < 1e-6) return 0;
        var u = r / (float)d;
        var field = (3 * Vec3.Dot(moment, u) * u - moment) * (float)(Mu0 / (4 * Math.PI) / (d * d * d));
        return Vec3.Dot(field, _axis);
    }

    double IMagneticField.At(double time) => FieldAt(time + _offset) / Unit;
}

/// <summary>
/// Disco de encoder en un eje (§5.3, Disco_encoder_20 con el H206): las ranuras dan un flanco al entrar y otro al salir del haz, cada
/// uno con su instante interpolado en el paso por el ángulo de la bisagra. Es la cara física del H206: <c>slot</c> (1: el haz pasa por
/// una ranura) y sus cambios del último paso.
/// </summary>
public sealed class EncoderDisk(string partId, int slots = 20, string name = "encoder") : IPhysicsDevice
{
    private int _joint = -1, _stepStart;
    private double _angle, _last;

    public string Name => name;
    /// <summary>La pieza del circuito (el H206) que lee el disco; null si no hay.</summary>
    public string? Component { get; init; }
    public double Angle => _angle;
    /// <summary>Flancos (alto = haz libre por la ranura) con su instante, desde que se ató.</summary>
    public List<SensorEdge> History { get; } = [];
    public bool Level => Lit(_angle);

    public bool TryRead(string quantity, out double value)
    {
        value = quantity switch { "slot" => Level ? 1 : 0, "angle" => _angle, _ => double.NaN };
        return _joint >= 0 && !double.IsNaN(value);
    }

    public IReadOnlyList<SensorEdge> Edges(string signal) => signal == "slot" && _stepStart < History.Count ? History[_stepStart..] : [];

    // Media ranura alta y media baja: el haz pasa en [k·p, k·p + p/2), con p = 2π/slots.
    private bool Lit(double a) => (long)Math.Floor(a * slots / Math.PI) % 2 == 0;

    public void Attach(PhysicsScene scene)
    {
        ArgumentNullException.ThrowIfNull(scene);
        _joint = PhysicsDevice.JointOf(scene, partId, SceneJointKind.Hinge)?.Index ?? -1;
        _last = _joint >= 0 ? scene.World.JointValue(_joint) : 0;
        (_angle, _stepStart) = (0, 0);
        History.Clear();
    }

    public void After(PhysicsScene scene, double dt)
    {
        if (_joint < 0) return;
        _stepStart = History.Count;
        double now = scene.World.JointValue(_joint), turned = DcMotorDrive.AssemblyAngle(now - _last);
        _last = now;
        double a0 = _angle, a1 = a0 + turned, half = Math.PI / slots;
        // Cada múltiplo de media ranura entre a0 y a1 es un flanco.
        for (double k = Math.Floor(Math.Min(a0, a1) / half) + 1; k * half <= Math.Max(a0, a1); k++)
        {
            double at = k * half;
            if (at == a0) continue;
            double t = scene.Time - dt + dt * (at - a0) / (a1 - a0);
            // Hacia delante se entra en el tramo k; hacia atrás, en el k − 1.
            History.Add(new SensorEdge(t, (long)(k - (turned < 0 ? 1 : 0)) % 2 == 0));
        }
        _angle = a1;
    }
}

/// <summary>
/// Sensor de distancia por rayos (§5.3: VL53L0X, HC-SR04, FC-51, TCRT5000): un rayo al centro y un anillo en el borde del cono contra la
/// escena de Jolt; da la distancia del más cercano y la reflectancia infrarroja de su material (materiales.json; 0,5 sin dato). Es la cara
/// física del sensor de <see cref="Component"/>: <c>distance</c> (m; sin nada delante no hay lectura) y <c>reflectance</c>.
/// </summary>
public sealed class RangeSensor(string? partId, Point3d originMm, Point3d direction, double halfAngle, double range, string name = "distancia") : IPhysicsDevice
{
    private Vec3 _origin, _direction;

    public string Name => name;
    public string? Component { get; init; }

    public bool TryRead(string quantity, out double value)
    {
        (bool ok, value) = quantity switch
        {
            "distance" => (Distance is not null, Distance ?? 0),
            "reflectance" => (Distance is not null, Reflectance),
            _ => (false, 0),
        };
        return ok;
    }

    /// <summary>Rayos del anillo (además del central).</summary>
    public int Ring { get; init; } = 8;
    /// <summary>Distancia (m) al primer objeto; null si no hay nada en el alcance.</summary>
    public double? Distance { get; private set; }
    public double Reflectance { get; private set; }
    /// <summary>Cuerpo que ve (−1 nada).</summary>
    public int Body { get; private set; } = -1;

    public void Attach(PhysicsScene scene)
    {
        ArgumentNullException.ThrowIfNull(scene);
        Place(scene);
        Measure(scene);
    }

    private void Place(PhysicsScene scene)
    {
        var frame = partId is not null ? scene.FrameOf(partId) : null;
        _origin = PhysicsDevice.Meters(frame?.Apply(originMm) ?? originMm);
        _direction = PhysicsDevice.Unit(frame?.Rotate(direction) ?? direction);
    }

    public void After(PhysicsScene scene, double dt)
    {
        Place(scene);
        Measure(scene);
    }

    /// <summary>
    /// Un rayo desde el sensor. Si sale de dentro de su propia pieza (un sólido convexo da fracción 0), avanza de medio en medio milímetro
    /// hasta salir de ella. shortcut: la distancia cuenta desde el origen de la pieza, no desde su cara; con una DLL que ignore un cuerpo
    /// en <c>uj_raycast</c> sobraría el bucle.
    /// </summary>
    private (int Body, double Distance)? Cast(PhysicsScene scene, Vec3 dir)
    {
        int own = partId is not null && scene.PartIn(partId) is { } p ? p.Body : -1;
        for (double skip = 0; skip < range; skip += 0.5e-3)
        {
            if (scene.World.Raycast(_origin + dir * (float)skip, dir * (float)(range - skip)) is not { } hit) return null;
            if (hit.Body != own || hit.Fraction > 0) return (hit.Body, skip + hit.Fraction * (range - skip));
        }
        return null;
    }

    private void Measure(PhysicsScene scene)
    {
        (Distance, Reflectance, Body) = (null, 0, -1);
        var side = PhysicsDevice.Normal(_direction);
        for (int i = 0; i <= Ring; i++)
        {
            var dir = _direction;
            if (i > 0)
            {
                var spin = Quat.CreateFromAxisAngle(_direction, (float)(2 * Math.PI * (i - 1) / Ring));
                dir = Vec3.Transform(Vec3.Transform(_direction, Quat.CreateFromAxisAngle(side, (float)halfAngle)), spin);
            }
            if (Cast(scene, dir) is not { } hit) continue;
            double d = hit.Distance;
            if (Distance is { } best && d >= best) continue;
            Distance = d;
            Body = hit.Body;
            string? material = scene.Bodies.FirstOrDefault(b => b.Index == hit.Body)?.MaterialId;
            Reflectance = (material is not null ? scene.Materials?.Find(material)?.Reflectance : null) ?? 0.5;
        }
    }
}

/// <summary>
/// Acelerómetro y giróscopo pegados a una pieza (§5.3, MPU6050): la aceleración del punto (por la velocidad de un paso a otro, con el
/// término de giro) menos la gravedad, y la velocidad angular, las dos en el marco de la pieza: <c>acceleration.x</c> (m/s²) y
/// <c>angularVelocity.x</c> (rad/s), con los ejes del chip iguales a los de la pieza.
/// </summary>
public sealed class InertialProbe(string partId, Point3d pointMm, string name = "MPU6050") : IPhysicsDevice
{
    private Vec3 _lastVelocity;
    private bool _first = true;

    public string Name => name;
    public string? Component { get; init; }

    public bool TryRead(string quantity, out double value)
    {
        value = quantity switch
        {
            "acceleration.x" => Acceleration.X, "acceleration.y" => Acceleration.Y, "acceleration.z" => Acceleration.Z,
            "angularVelocity.x" => AngularVelocity.X, "angularVelocity.y" => AngularVelocity.Y, "angularVelocity.z" => AngularVelocity.Z,
            _ => double.NaN,
        };
        return !_first && !double.IsNaN(value);
    }

    public Vec3 Gravity { get; init; } = new(0, -9.81f, 0);
    /// <summary>Fuerza específica (m/s²) en el marco de la pieza: en reposo sobre la mesa, +9,81 hacia arriba.</summary>
    public Vec3 Acceleration { get; private set; }
    /// <summary>Velocidad angular (rad/s) en el marco de la pieza.</summary>
    public Vec3 AngularVelocity { get; private set; }

    public void Attach(PhysicsScene scene) => _first = true;

    public void After(PhysicsScene scene, double dt)
    {
        ArgumentNullException.ThrowIfNull(scene);
        if (scene.PartIn(partId) is not { } p || scene.FrameOf(partId) is not { } frame) return;
        var (v, w) = scene.World.Velocity(p.Body);
        var point = PhysicsDevice.Meters(frame.Apply(pointMm));
        var velocity = v + Vec3.Cross(w, point - scene.World.Mass(p.Body).Center);
        var accel = _first ? Vec3.Zero : (velocity - _lastVelocity) / (float)dt;
        (_lastVelocity, _first) = (velocity, false);
        var inverse = frame.Inverse();
        // Rotate no escala: pasar por mm y volver deja la magnitud.
        Vec3 Local(Vec3 v) => PhysicsDevice.Meters(inverse.Rotate(PhysicsDevice.Millimeters(v)));
        Acceleration = Local(accel - Gravity);
        AngularVelocity = Local(w);
    }
}
