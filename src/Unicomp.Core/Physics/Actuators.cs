// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Circuit;
using Unicomp.Core.Devices.BuiltIn;
using Unicomp.Core.Simulation;
using Unicomp.Core.Sync;
using Vec3 = System.Numerics.Vector3;

namespace Unicomp.Core.Physics;

/// <summary>
/// Servo (§5.3): la cara física del <see cref="Devices.BuiltIn.Servo"/> de F4, que entiende el pulso y pide el ángulo (<see cref="Target"/>);
/// un motor de velocidad en la bisagra de la caja hace de lazo interno con su par limitado al de bloqueo por V/Vnom y su velocidad a la
/// sin carga. La reacción la sufre la caja. Lee el par que de verdad hizo (el impulso del motor) y de él la corriente; si empuja contra
/// un tope más de 1 s, avisa.
/// </summary>
public sealed class ServoDrive(string casePart, ServoSpec spec, string name = "servo") : IPhysicsDevice
{
    /// <summary>Ganancia del lazo de posición (rad/s por rad): la velocidad pedida antes de saturar.</summary>
    public const double Gain = 40;

    /// <summary>Por debajo de esta tensión el servo se reinicia y suelta (§5.3: el buck que cae por el bloqueo).</summary>
    public const double BrownoutVolts = 3.5;

    private int _joint = -1;
    private double _last, _blocked;
    private bool _warned;
    private int _supply = -1, _ground = -1;
    // Se cambia entero (no se añade) para que la interfaz lo lea sin candado mientras corre el mundo.
    private PhysicsNotice[] _notices = [];

    public string Name => name;
    public ServoSpec Spec => spec;

    /// <summary>La pieza del circuito cuyo modelo de servo pide el ángulo; null: lo pone <see cref="Target"/> a mano.</summary>
    public string? Component { get; init; }
    /// <summary>Alimentación y masa del servo en el circuito; sin ellas, la tensión nominal.</summary>
    public PinRef? Supply { get; init; }
    public PinRef? Ground { get; init; }
    /// <summary>+1 si el ángulo del servo (positivo: antihorario visto desde el +Y de la caja) crece con el de la bisagra; −1 si al revés. Se mide al atarse.</summary>
    public int Sign { get; private set; } = 1;
    /// <summary>Ángulo (rad) que tiene el brazo tal como está en el montaje.</summary>
    public double StartAngle { get; init; }

    /// <summary>El ángulo pedido (rad, 0..π); null sin pulso: el motor queda suelto.</summary>
    public double? Target { get; set; }
    public double Volts { get; set; } = spec.NominalVolts;
    public double Angle { get; private set; }
    /// <summary>Par que hizo el motor en el último paso (N·m, en valor absoluto).</summary>
    public double Torque { get; private set; }
    public double Current { get; private set; }
    public IReadOnlyList<PhysicsNotice> Notices => _notices;

    public void Attach(PhysicsScene scene)
    {
        ArgumentNullException.ThrowIfNull(scene);
        _joint = PhysicsDevice.JointOf(scene, casePart, SceneJointKind.Hinge)?.Index ?? -1;
        (_blocked, _warned, Torque, Current) = (0, false, 0, spec.IdleAmps);
        _notices = [];
        if (_joint < 0)
        {
            _notices = [.. _notices, new PhysicsNotice("FISICA_SERVO_SIN_EJE", $"El servo {name} no tiene una bisagra hacia su brazo: relaciona el brazo con la caja (concéntrica y coincidente).")];
            return;
        }
        Sign = MeasureSign(scene);
        _last = scene.World.JointValue(_joint);
        Angle = StartAngle;
    }

    /// <summary>Gira un poco el brazo alrededor del +Y de la caja por el eje y mira hacia dónde va el ángulo de la bisagra.</summary>
    private int MeasureSign(PhysicsScene scene)
    {
        var joint = scene.Joints.First(j => j.Index == _joint);
        string? caseKey = scene.BodyOf(casePart)?.Key;
        if (scene.Bodies.FirstOrDefault(b => b.Key == (joint.BodyA == caseKey ? joint.BodyB : joint.BodyA)) is not { Motion: BodyMotion.Dynamic } arm
            || scene.FrameOf(casePart) is not { } frame) return 1;
        var axis = PhysicsDevice.Unit(frame.Rotate(new Cad.Kernel.Point3d(0, 1, 0)));
        var pivot = PhysicsDevice.Meters(frame.T);
        var pose = scene.World.Pose(arm.Index);
        double before = scene.World.JointValue(_joint);
        var q = System.Numerics.Quaternion.CreateFromAxisAngle(axis, 0.02f);
        scene.World.SetPose(arm.Index, new BodyPose(pivot + Vec3.Transform(pose.Position - pivot, q), System.Numerics.Quaternion.Concatenate(pose.Rotation, q)));
        double after = scene.World.JointValue(_joint);
        scene.World.SetPose(arm.Index, pose);
        return DcMotorDrive.AssemblyAngle(after - before) >= 0 ? 1 : -1;
    }

    public void Couple(CircuitSimulation? circuit)
    {
        _supply = Node(circuit, Supply);
        _ground = Node(circuit, Ground);
    }

    private static int Node(CircuitSimulation? circuit, PinRef? pin) => circuit is not null && pin is { } p && circuit.Nodes.TryNode(p, out int n) ? n : -1;

    public bool TryRead(string quantity, out double value)
    {
        value = quantity switch { "angle" => Angle, "torque" => Torque, "current" => Current, _ => double.NaN };
        return _joint >= 0 && !double.IsNaN(value);
    }

    public void Apply(string output, double value)
    {
        if (output == "target") Target = double.IsNaN(value) ? null : value;
    }

    public void Before(PhysicsScene scene, double dt)
    {
        if (_joint < 0) return;
        var circuit = scene.Circuit;
        if (circuit is not null && _supply >= 0) Volts = circuit.Simulator.Voltage(_supply) - (_ground >= 0 ? circuit.Simulator.Voltage(_ground) : 0);
        if (Target is not { } target || Volts < BrownoutVolts)
        {
            scene.World.Motor(_joint, MotorMode.Off, 0);
            return;
        }
        double scale = Math.Max(Volts, 0) / spec.NominalVolts;
        // Dentro de la banda muerta no corrige: queda frenado donde está.
        double error = Math.Abs(target - Angle) <= spec.DeadbandAngle / 2 ? 0 : target - Angle;
        double speed = Math.Clamp(Gain * error, -spec.NoLoadSpeed * scale, spec.NoLoadSpeed * scale);
        scene.World.Motor(_joint, MotorMode.Velocity, Sign * speed, spec.StallTorque * scale);
    }

    public void After(PhysicsScene scene, double dt)
    {
        if (_joint < 0) return;
        // Acumulado paso a paso: la bisagra da el ángulo en ±π y el servo llega a 180° (con el valor directo saltaría a −180°).
        double now = scene.World.JointValue(_joint);
        Angle += Sign * DcMotorDrive.AssemblyAngle(now - _last);
        _last = now;
        if (Target is not { } target || Volts < BrownoutVolts) { (Torque, Current, _blocked) = (0, 0, 0); return; }
        double limit = spec.StallTorque * Math.Max(Volts, 0) / spec.NominalVolts;
        Torque = Math.Abs(scene.World.Impulse(_joint).Motor) / (dt / Math.Max(scene.CollisionSteps, 1));
        Current = spec.IdleAmps + (spec.StallAmps - spec.IdleAmps) * Math.Min(1, Torque / spec.StallTorque);
        _blocked = Torque >= 0.9 * limit && Math.Abs(target - Angle) > 0.05 ? _blocked + dt : 0;
        if (_blocked > 1 && !_warned)
        {
            _warned = true;
            _notices = [.. _notices, new PhysicsNotice("FISICA_SERVO_TOPE", string.Create(PhysicsDevice.Es,
                $"El servo {name} empuja contra un tope desde hace más de 1 s ({Angle * 180 / Math.PI:0}° de {target * 180 / Math.PI:0}°): consume {Current * 1000:0} mA, cerca de los {spec.StallAmps * 1000:0} mA de bloqueo."))];
        }
    }
}

/// <summary>
/// Motor DC del MNA en el eje de una bisagra (§5.3): el par kt·I (por la reductora y su rendimiento) empuja la bisagra con su reacción
/// en la caja, y la fem del MNA sale de la velocidad que da la física. En el SI, kt = ke.
/// </summary>
public sealed class DcMotorDrive(string casePart, string reference, double ratio = 1, double efficiency = 1, string? name = null) : IPhysicsDevice
{
    private int _joint = -1;
    private double _last;
    private DcMotor? _motor;

    public string Name => name ?? reference;
    public int Sign { get; init; } = 1;
    /// <summary>Velocidad del eje de salida (rad/s) y par que recibe (N·m) en el último paso.</summary>
    public double Speed { get; private set; }
    public double Torque { get; private set; }

    public void Attach(PhysicsScene scene)
    {
        ArgumentNullException.ThrowIfNull(scene);
        _joint = PhysicsDevice.JointOf(scene, casePart, SceneJointKind.Hinge)?.Index ?? -1;
        _last = _joint >= 0 ? scene.World.JointValue(_joint) : 0;
        Speed = Torque = 0;
    }

    public void Couple(CircuitSimulation? circuit)
    {
        if (_motor is not null) _motor.DrivenSpeed = null;
        _motor = circuit?.Elements.GetValueOrDefault(reference) as DcMotor;
        if (_motor is not null) _motor.DrivenSpeed = Speed * ratio;
    }

    public void Before(PhysicsScene scene, double dt)
    {
        if (_joint < 0) return;
        Torque = (_motor?.Torque ?? 0) * ratio * efficiency;
        PhysicsDevice.Torque(scene.World, _joint, Sign * Torque);
    }

    public void After(PhysicsScene scene, double dt)
    {
        if (_joint < 0) return;
        double now = scene.World.JointValue(_joint);
        Speed = Sign * AssemblyAngle(now - _last) / dt;
        _last = now;
        if (_motor is not null) _motor.DrivenSpeed = Speed * ratio;
    }

    /// <summary>Lo girado entre dos lecturas de la bisagra, que da la vuelta en ±π.</summary>
    internal static double AssemblyAngle(double delta) => Math.IEEERemainder(delta, 2 * Math.PI);
}

/// <summary>
/// Motor paso a paso (§5.3): cada paso es una posición objetivo del rotor, sostenida por un resorte de par = retención·sin(error
/// eléctrico), con el error eléctrico = (pasos por vuelta / 4)·(objetivo − ángulo) y el par que cae con la velocidad (lineal hasta
/// MaxSpeed). El resorte va dentro de Jolt (motor de posición hacia el equilibrio más cercano, con su rigidez de pequeño ángulo
/// retención·N/4 por la inercia del rotor y el par limitado al de retención): uno explícito a 1 ms no es estable con la rigidez de un
/// NEMA 17. Si la carga lo saca más de medio ciclo eléctrico, el equilibrio más cercano es el de al lado: cuatro pasos perdidos, avisados.
/// Es la cara física del driver de F4 (A4988, TMC2208, ULN2003), que cuenta los pasos y pide el ángulo (<see cref="Target"/>).
/// </summary>
public sealed class StepperDrive(string casePart, double holdingTorque, int stepsPerTurn = 200, double maxSpeed = 60, double rotorInertia = 54e-7, string name = "paso a paso") : IPhysicsDevice
{
    private int _joint = -1;
    // El ángulo del driver cuando se acopló (la física puede llegar con el driver ya girado): el rotor empieza ahí.
    private double _zero, _last, _origin = double.NaN;
    // Se cambia entero (no se añade) para que la interfaz lo lea sin candado mientras corre el mundo.
    private PhysicsNotice[] _notices = [];

    public string Name => name;
    public int Sign { get; init; } = 1;
    /// <summary>La pieza del circuito cuyo driver da los pasos; null: los pone <see cref="Target"/> a mano.</summary>
    public string? Component { get; init; }
    /// <summary>El ángulo al que han llevado los pasos del driver (rad, con signo y con los micropasos).</summary>
    public double Target { get; set; }
    public double Angle { get; private set; }
    public double Speed { get; private set; }
    /// <summary>Pasos perdidos (con signo: los que el rotor quedó atrás).</summary>
    public long Lost { get; private set; }
    public IReadOnlyList<PhysicsNotice> Notices => _notices;

    public void Attach(PhysicsScene scene)
    {
        ArgumentNullException.ThrowIfNull(scene);
        _joint = PhysicsDevice.JointOf(scene, casePart, SceneJointKind.Hinge)?.Index ?? -1;
        _zero = _last = _joint >= 0 ? scene.World.JointValue(_joint) : 0;
        (Angle, Speed, Lost, Target, _origin, Released) = (0, 0, 0, 0, double.NaN, false);
        _notices = [];
    }

    public bool TryRead(string quantity, out double value)
    {
        value = quantity switch { "angle" => (double.IsNaN(_origin) ? 0 : _origin) + Angle, "speed" => Speed, "lost" => Lost, _ => double.NaN };
        return _joint >= 0 && !double.IsNaN(value);
    }

    /// <summary>El driver está deshabilitado (EN alto, SLEEP o RESET bajos): sin corriente en las bobinas, el rotor queda suelto.</summary>
    public bool Released { get; private set; }

    /// <summary><c>target</c>: el ángulo del driver (rad); el primero que llega es el cero del rotor. NaN: el driver suelta el eje.</summary>
    public void Apply(string output, double value)
    {
        if (output != "target") return;
        Released = double.IsNaN(value);
        if (Released) return;
        if (double.IsNaN(_origin)) _origin = value;
        Target = value - _origin;
    }

    public void Before(PhysicsScene scene, double dt)
    {
        if (_joint < 0) return;
        if (Released)
        {
            scene.World.Motor(_joint, MotorMode.Off, 0);
            return;
        }
        double poles = stepsPerTurn / 4.0, target = Target;
        double cycles = Math.Round(poles * (target - Angle) / (2 * Math.PI));
        double equilibrium = target - cycles * 2 * Math.PI / poles;
        double available = holdingTorque * Math.Max(0.05, 1 - Math.Abs(Speed) / maxSpeed);
        double frequency = Math.Sqrt(holdingTorque * poles / rotorInertia) / (2 * Math.PI);
        scene.World.Motor(_joint, MotorMode.Position, Math.IEEERemainder(_zero + Sign * equilibrium, 2 * Math.PI), available, frequency, damping: 0.3);
    }

    public void After(PhysicsScene scene, double dt)
    {
        if (_joint < 0) return;
        double now = scene.World.JointValue(_joint);
        double turned = Sign * DcMotorDrive.AssemblyAngle(now - _last);
        _last = now;
        Angle += turned;
        Speed = turned / dt;
        // Suelto, el eje gira por la carga: no son pasos perdidos del motor.
        if (Released) return;
        // Ciclos eléctricos de atraso: cada uno son 4 pasos que el rotor ya no recupera.
        long cycles = (long)Math.Round(stepsPerTurn / 4.0 * (Target - Angle) / (2 * Math.PI));
        if (cycles * 4 != Lost)
        {
            Lost = cycles * 4;
            if (_notices.Length == 0)
                _notices = [.. _notices, new PhysicsNotice("FISICA_PASOS_PERDIDOS", string.Create(PhysicsDevice.Es,
                    $"El motor {name} pierde pasos: la carga pide más par que los {holdingTorque:0.###} N·m de retención a {Math.Abs(Speed) * 60 / (2 * Math.PI):0} rpm."))];
        }
    }
}

/// <summary>
/// Un eje que gira a la velocidad que da otro lado (el viento sobre las cazoletas, el motor de un estudio de movimiento conducido por un
/// sensor, C4.3): motor de velocidad en la bisagra de la pieza con el par limitado. La velocidad (rad/s) la pide <paramref name="speed"/>.
/// </summary>
public sealed class RotorDrive(string partId, Func<CircuitSimulation?, double> speed, double torqueLimit = 1, string name = "rotor") : IPhysicsDevice
{
    private int _joint = -1;

    public string Name => name;
    public int Sign { get; init; } = 1;
    public double Speed { get; private set; }

    public void Attach(PhysicsScene scene)
    {
        ArgumentNullException.ThrowIfNull(scene);
        _joint = PhysicsDevice.JointOf(scene, partId, SceneJointKind.Hinge)?.Index ?? -1;
    }

    public void Before(PhysicsScene scene, double dt)
    {
        if (_joint < 0) return;
        Speed = speed(scene.Circuit);
        scene.World.Motor(_joint, MotorMode.Velocity, Sign * Speed, torqueLimit);
    }
}

/// <summary>
/// Banda transportadora (§5.3): la pieza de la banda queda donde está y su superficie se mueve a la velocidad v en su dirección
/// (la del rodillo, ω·r, o fija); lo que lleva encima va por fricción, y patina si no alcanza. La pieza tiene que ser un cuerpo propio.
/// </summary>
public sealed class ConveyorBelt(string beltPart, Cad.Kernel.Point3d localDirection, string name = "banda") : IPhysicsDevice
{
    private int _body = -1;
    private Vec3 _direction;

    public string Name => name;
    /// <summary>Velocidad de la superficie (m/s); con <see cref="Roller"/>, la pone el rodillo.</summary>
    public double Speed { get; set; }
    /// <summary>El rodillo motriz (una pieza en bisagra) y su radio (m): v = ω·r.</summary>
    public (string Part, double Radius)? Roller { get; init; }

    private int _roller = -1;
    private double _last;

    public void Attach(PhysicsScene scene)
    {
        ArgumentNullException.ThrowIfNull(scene);
        if (scene.PartIn(beltPart) is not { } p) { _body = -1; return; }
        _body = p.Body;
        // La dirección va en el marco del cuerpo: el de la pieza girado por su sitio dentro del cuerpo.
        _direction = PhysicsDevice.Unit(p.Local.Rotate(localDirection));
        _roller = Roller is { } r ? PhysicsDevice.JointOf(scene, r.Part, SceneJointKind.Hinge)?.Index ?? -1 : -1;
        _last = _roller >= 0 ? scene.World.JointValue(_roller) : 0;
        scene.World.SetSurfaceVelocity(_body, _direction * (float)Speed);
    }

    public void Before(PhysicsScene scene, double dt)
    {
        if (_body < 0) return;
        if (_roller >= 0 && Roller is { } r)
        {
            double now = scene.World.JointValue(_roller);
            Speed = DcMotorDrive.AssemblyAngle(now - _last) / dt * r.Radius;
            _last = now;
        }
        scene.World.SetSurfaceVelocity(_body, _direction * (float)Speed);
    }
}
