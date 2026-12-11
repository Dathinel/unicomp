// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Cad.Kernel;
using Unicomp.Core.Circuit;
using Unicomp.Core.Devices.BuiltIn;
using Unicomp.Core.Editor;
using Unicomp.Core.Geometry;
using Unicomp.Core.Mechanics;
using Unicomp.Core.Physics;
using Unicomp.Core.Simulation;
using Xunit.Abstractions;
using GVec = Unicomp.Core.Geometry.Vector3;
using Vec3 = System.Numerics.Vector3;

namespace Unicomp.Core.Tests.Physics;

/// <summary>Actuadores y sensores entre la física y la electrónica (diseno-micros-fisica.md §5.3, ronda F5), contra la teoría de libro.</summary>
public sealed class DeviceTests(ITestOutputHelper output)
{
    internal static readonly Point3d Y = new(0, 1, 0);

    internal static MechPart Part(string id, double x, double y, double z, string? material = "mdf") =>
        new(id, id, PartKind.Imported, new Pose(new GVec((float)x, (float)y, (float)z))) { MaterialId = material };

    internal static MateRef Axis(string part, double x, double y, double z, Point3d dir) => new(part, MateGeometry.Axis, new Point3d(x, y, z), dir);

    internal static MateRef Plane(string part, double x, double y, double z, Point3d normal) => new(part, MateGeometry.Plane, new Point3d(x, y, z), normal);

    /// <summary>
    /// Base fija (200 × 10 × 200, cara de arriba en y = 0), una caja de 20 mm bloqueada en ella (de y = 0 a 20) y una paleta de
    /// 60 × 10 × 3 en el eje y de la caja, 1 mm por encima, que va de largo en +x desde el eje: lo que mueven el servo y los motores.
    /// </summary>
    internal static MechanicsModel Arm(out Dictionary<string, TriangleMesh> meshes)
    {
        var m = new MechanicsModel();
        m.Parts.Add(Part("BASE", 0, -5, 0));
        m.Parts.Add(Part("CAJA", 0, 10, 0, "abs-fdm"));
        m.Parts.Add(Part("PALETA", 30, 26, 0, "triplex"));
        m.Mates.Add(new Mate("F", MateKind.Fixed, MateRef.AxisY("BASE")));
        m.Mates.Add(new Mate("L", MateKind.Lock, MateRef.AxisY("BASE"), MateRef.AxisY("CAJA")));
        m.Mates.Add(new Mate("C", MateKind.Concentric, Axis("CAJA", 0, 0, 0, Y), Axis("PALETA", -30, 0, 0, Y)));
        m.Mates.Add(new Mate("P", MateKind.Coincident, Plane("CAJA", 0, 11, 0, Y), Plane("PALETA", 0, -5, 0, Y)));
        meshes = new(StringComparer.Ordinal)
        {
            ["BASE"] = PhysicsSceneTests.Box(200, 10, 200),
            ["CAJA"] = PhysicsSceneTests.Box(20, 20, 20),
            ["PALETA"] = PhysicsSceneTests.Box(60, 10, 3),
        };
        return m;
    }

    internal static PhysicsScene Scene(MechanicsModel m, Dictionary<string, TriangleMesh> meshes, bool floor = false) => PhysicsScene.Build(m, new PhysicsSceneOptions
    {
        Mesh = p => meshes.GetValueOrDefault(p.Id),
        Materials = MechanicsLibraryTests.Materials(),
        Floor = floor,
        Threads = 0,
    });

    internal static void Run(PhysicsScene s, double seconds, Action<double>? each = null)
    {
        for (int i = 0; i < (int)Math.Round(seconds / 1e-3); i++)
        {
            s.Advance(1e-3);
            each?.Invoke(s.Time);
        }
    }

    /// <summary>Lo que hace una mano o un peso en cada paso: una fuerza o un par sobre un cuerpo.</summary>
    private sealed class Each(Action<PhysicsScene> before) : IPhysicsDevice
    {
        public string Name => "empujón";

        public void Attach(PhysicsScene scene) { }

        public void Before(PhysicsScene scene, double dt) => before(scene);
    }

    [JoltFact]
    public void The_servo_turns_at_its_no_load_speed_and_stops_at_the_pulse_angle()
    {
        var m = Arm(out var meshes);
        using var s = Scene(m, meshes);
        var servo = new ServoDrive("CAJA", Servo.Sg90) { Target = Math.PI / 2 };
        s.Add(servo);
        Assert.Empty(servo.Notices);
        double? at45 = null;
        Run(s, 0.4, t => { if (at45 is null && servo.Angle >= Math.PI / 4) at45 = t; });
        // Banda muerta de 10 µs en 1900 µs de recorrido: 0,95°.
        Assert.Equal(Math.PI / 2, servo.Angle, Servo.Sg90.DeadbandAngle);
        // Hasta 45° va saturado a la velocidad sin carga (0,1 s/60° a 4,8 V): 75 ms más el arranque.
        double book = Math.PI / 4 / Servo.Sg90.NoLoadSpeed;
        Assert.InRange(at45!.Value, book, book * 1.1);
        // Sin carga casi no hace par: la corriente se queda cerca de la de reposo.
        Assert.True(servo.Current < 0.05, $"{servo.Current} A");
        // El ángulo positivo es antihorario visto desde arriba: la punta de la paleta va de +x a −z.
        var tip = s.FrameOf("PALETA")!.Value.Apply(new Point3d(30, 0, 0));
        Assert.InRange(tip.X, -1, 1);
        Assert.InRange(tip.Z, -60.1, -59.9);
        // Hasta 180°: la bisagra pasa por ±π y el servo no puede confundirlo con −180°.
        servo.Target = Math.PI;
        double lowest = servo.Angle;
        Run(s, 0.4, _ => lowest = Math.Min(lowest, servo.Angle));
        Assert.Equal(Math.PI, servo.Angle, Servo.Sg90.DeadbandAngle);
        Assert.True(lowest >= Math.PI / 2 - 0.02, $"{lowest} rad");
        tip = s.FrameOf("PALETA")!.Value.Apply(new Point3d(30, 0, 0));
        Assert.InRange(tip.X, -60.1, -59.9);
    }

    [JoltFact]
    public void A_blocked_servo_pushes_with_its_stall_torque_draws_stall_current_and_warns_after_a_second()
    {
        var m = Arm(out var meshes);
        // Un tope fijo a 30°: la paleta lo toca a 40 mm del eje.
        double a = 30 * Math.PI / 180;
        m.Parts.Add(Part("TOPE", 0, 0, 0) with { Pose = MechanicsMesh.PoseOf(40 * Math.Cos(a) - 4 * Math.Sin(a), 31, -40 * Math.Sin(a) - 4 * Math.Cos(a), (Vec3.UnitY, 30)) });
        m.Mates.Add(new Mate("T", MateKind.Fixed, MateRef.AxisY("TOPE")));
        meshes["TOPE"] = PhysicsSceneTests.Box(10, 10, 4);
        using var s = Scene(m, meshes);
        var servo = new ServoDrive("CAJA", Servo.Sg90) { Target = Math.PI / 2, Volts = 5 };
        s.Add(servo);
        Run(s, 0.9);
        Assert.InRange(servo.Angle, 25 * Math.PI / 180, 32 * Math.PI / 180);
        Assert.Empty(servo.Notices);
        double stall = Servo.Sg90.StallTorque * 5 / 4.8;
        Assert.Equal(stall, servo.Torque, stall * 0.02);
        Assert.Equal(Servo.Sg90.StallAmps, servo.Current, 0.02);
        Run(s, 0.3);
        var notice = Assert.Single(servo.Notices);
        Assert.Equal("FISICA_SERVO_TOPE", notice.Code);
        output.WriteLine(notice.Text);
    }

    [JoltFact]
    public void The_push_button_closes_above_its_actuation_force_and_not_below()
    {
        foreach (var (force, closes) in new[] { (1.4, false), (1.8, true) })
        {
            var m = new MechanicsModel();
            m.Parts.Add(Part("PULS", 0, 1.75, 0, "abs-fdm"));
            m.Mates.Add(new Mate("F", MateKind.Fixed, MateRef.AxisY("PULS")));
            var meshes = new Dictionary<string, TriangleMesh>(StringComparer.Ordinal) { ["PULS"] = PhysicsSceneTests.Box(6, 3.5, 6) };
            using var s = Scene(m, meshes);
            var button = new ContactSwitch("PULS", new Point3d(0, 3.25, 0), Y, SwitchSpec.Tact6x6);
            s.Add(button);
            Run(s, 0.05);
            Assert.False(button.Closed);
            Assert.InRange(button.Pressed, -1e-5, 1e-5);
            // Se empuja el émbolo hacia abajo (hacia dentro de la caja).
            s.Add(new Each(sc => sc.World.AddForce(button.Cap, new Vec3(0, -(float)force, 0))));
            Run(s, 0.1);
            Assert.Equal(closes, button.Closed);
            if (closes)
            {
                Assert.Equal(SwitchSpec.Tact6x6.Travel, button.Pressed, 2e-5);
                var edge = Assert.Single(button.History);
                Assert.True(edge.Level);
                Assert.InRange(edge.Time, 0.05, 0.06);
            }
            else Assert.True(button.Pressed < SwitchSpec.Tact6x6.ClosesAt, $"{button.Pressed} m");
        }
    }

    /// <summary>Un imán en el origen con el norte en +y: en su eje B = μ0·2m/(4π·z³), en su ecuador B = −μ0·m/(4π·r³) (dipolo de libro).</summary>
    [JoltFact]
    public void The_magnet_field_is_the_book_dipole()
    {
        var m = new MechanicsModel();
        m.Parts.Add(Part("IMAN", 0, 0, 0, null));
        m.Mates.Add(new Mate("F", MateKind.Fixed, MateRef.AxisY("IMAN")));
        var meshes = new Dictionary<string, TriangleMesh>(StringComparer.Ordinal) { ["IMAN"] = PhysicsSceneTests.Box(5, 3, 5) };
        using var s = Scene(m, meshes);
        double moment = MagnetOnPart.MomentOf(5, 3, 1.305);
        Assert.Equal(1.305 * Math.PI * 6.25 * 3e-9 / MagneticProbe.Mu0, moment, 12);
        var magnet = new MagnetOnPart("IMAN", default, Y, moment);
        var axial = new MagneticProbe([magnet], new Point3d(0, 20, 0), Y);
        var equator = new MagneticProbe([magnet], new Point3d(20, 0, 0), Y);
        s.Add(axial);
        s.Add(equator);
        double k = MagneticProbe.Mu0 / (4 * Math.PI) * moment / Math.Pow(0.02, 3);
        Assert.Equal(2 * k, axial.Tesla, 2 * k * 1e-5);
        Assert.Equal(-k, equator.Tesla, k * 1e-5);
    }

    [JoltFact]
    public void The_encoder_disk_gives_two_edges_per_slot_evenly_spaced()
    {
        var m = Arm(out var meshes);
        using var s = Scene(m, meshes);
        s.Add(new RotorDrive("PALETA", _ => 2 * Math.PI, torqueLimit: 1));
        var disk = new EncoderDisk("PALETA", 20);
        s.Add(disk);
        Run(s, 1.1);
        var edges = disk.History.Where(e => e.Time > 0.1).ToList();
        Assert.InRange(edges.Count, 39, 41);
        var gaps = edges.Zip(edges.Skip(1), (x, y) => y.Time - x.Time).ToList();
        Assert.All(gaps, g => Assert.Equal(1.0 / 40, g, 1.0 / 40 * 0.02));
        Assert.All(edges.Zip(edges.Skip(1)), p => Assert.NotEqual(p.First.Level, p.Second.Level));
    }

    [JoltFact]
    public void The_stepper_follows_its_steps_and_counts_the_ones_it_loses()
    {
        var m = Arm(out var meshes);
        using var s = Scene(m, meshes);
        var stepper = new StepperDrive("CAJA", holdingTorque: 0.4, stepsPerTurn: 200);
        s.Add(stepper);
        // 200 pasos, uno cada 5 ms: una vuelta en 1 s. El sentido del giro en el mundo (±y) se apunta para frenarlo luego.
        int paddle = s.BodyOf("PALETA")!.Index;
        float sense = 0;
        for (int k = 1; k <= 200; k++)
        {
            stepper.Target = k * 2 * Math.PI / 200;
            Run(s, 0.005);
            sense += s.World.Velocity(paddle).Angular.Y;
        }
        sense = MathF.Sign(sense);
        Run(s, 0.1);
        Assert.Equal(2 * Math.PI, stepper.Angle, 2 * Math.PI / 200);
        Assert.Equal(0, stepper.Lost);
        Assert.Empty(stepper.Notices);

        // Un par de 1 N·m en contra (más que los 0,4 de retención) en la paleta: el rotor no sigue y los pasos se pierden de 4 en 4.
        s.Add(new Each(sc => sc.World.AddTorque(paddle, new Vec3(0, -sense, 0))));
        for (int k = 201; k <= 260; k++)
        {
            stepper.Target = k * 2 * Math.PI / 200;
            Run(s, 0.005);
        }
        Assert.True(stepper.Lost >= 52, $"perdió {stepper.Lost}");
        Assert.Equal(0, stepper.Lost % 4);
        Assert.Equal("FISICA_PASOS_PERDIDOS", Assert.Single(stepper.Notices).Code);
    }

    /// <summary>
    /// El motor TT del catálogo con una pila de 9 V gira la paleta por su reductora 1:48: la fem del MNA sale de la velocidad de la física
    /// (V = R·I + ke·ω en el motor) y el par kt·I llega al eje.
    /// </summary>
    [JoltFact]
    public void The_dc_motor_back_emf_comes_from_the_physics_speed()
    {
        var c = new Circuit.Circuit();
        c.Components.Add(new ComponentInstance("B1", "Bateria_9V_clip"));
        c.Components.Add(new ComponentInstance("M1", "Motor_TT_1-48"));
        c.Connect(new PinRef("B1", "VCC"), new PinRef("M1", "M+"));
        c.Connect(new PinRef("M1", "M-"), new PinRef("B1", "GND"));
        using var live = new LiveSimulation(EstacionMeteoTests.Catalog);
        live.Set(c);
        var m = Arm(out var meshes);
        // Una barra de acero de 60 × 10 × 30 (1,7·10⁻⁴ kg·m² en el eje): el acoplamiento es explícito al ms y pide que la inercia
        // pase de b·dt/2, con b = kt·ke·48²/R la amortiguación de la fem en el eje (diseno-micros-fisica.md, F5).
        m.Parts[2] = m.Parts[2] with { MaterialId = "acero-1020-hr" };
        meshes["PALETA"] = PhysicsSceneTests.Box(60, 10, 30);
        using var s = Scene(m, meshes);
        var drive = new DcMotorDrive("CAJA", "M1", ratio: 48);
        s.Add(drive);
        live.Physics = new PhysicsClock(s);
        live.Advance(1.0);
        var motor = Assert.IsType<DcMotor>(s.Circuit!.Elements["M1"]);
        Assert.True(drive.Speed > 1, $"{drive.Speed} rad/s");
        Assert.Equal(drive.Speed * 48, motor.Speed, 1e-9);
        double volts = live.Snapshot!.Voltage(new PinRef("M1", "M+"))!.Value - live.Snapshot.Voltage(new PinRef("M1", "M-"))!.Value;
        // DcMotor por omisión: 2 Ω y ke = 0,01 V·s/rad; la inductancia no cuenta en régimen.
        Assert.Equal(volts, 2 * motor.Current + 0.01 * motor.Speed, volts * 0.02);
        // El par del último paso salió de la corriente del milisegundo anterior.
        Assert.Equal(0.01 * motor.Current * 48, drive.Torque, drive.Torque * 0.02);
        output.WriteLine($"{drive.Speed:0.0} rad/s en el eje, {motor.Current * 1000:0} mA, {volts:0.00} V");
    }

    /// <summary>Un bloque de PLA sobre una banda de goma a 0,2 m/s: acelera a μ·g hasta la velocidad de la banda (libro: t = v/(μ·g)).</summary>
    [JoltFact]
    public void A_block_on_the_belt_accelerates_at_mu_g_up_to_the_belt_speed()
    {
        var m = new MechanicsModel();
        m.Parts.Add(Part("BANDA", 0, -2, 0, "goma-nbr"));
        m.Parts.Add(Part("BLOQUE", -100, 5, 0, "pla-fdm"));
        m.Mates.Add(new Mate("F", MateKind.Fixed, MateRef.AxisY("BANDA")));
        var meshes = new Dictionary<string, TriangleMesh>(StringComparer.Ordinal) { ["BANDA"] = PhysicsSceneTests.Box(400, 4, 60), ["BLOQUE"] = PhysicsSceneTests.Box(20, 10, 20) };
        using var s = Scene(m, meshes);
        var belt = new ConveyorBelt("BANDA", new Point3d(1, 0, 0)) { Speed = 0.2 };
        s.Add(belt);
        double mu = MechanicsLibraryTests.Materials().Pair("goma-nbr", "pla-fdm")!.Friction;
        double reach = 0.2 / (mu * 9.81);
        int block = s.BodyOf("BLOQUE")!.Index;
        var speeds = new List<(double T, double V)>();
        Run(s, reach * 2 + 0.1, t => speeds.Add((t, s.World.Velocity(block).Linear.X)));
        double half = speeds.First(p => p.V >= 0.1).T;
        Assert.InRange(half, reach / 2 * 0.95, reach / 2 * 1.05 + 0.002);
        Assert.Equal(0.2, speeds[^1].V, 0.004);
        output.WriteLine($"μ = {mu}, libro {reach * 1000:0.0} ms hasta 0,2 m/s; a 0,1 m/s en {half * 1000:0.0} ms");
    }

    [JoltFact]
    public void The_range_sensor_sees_the_nearest_face_with_its_material_reflectance()
    {
        var m = new MechanicsModel();
        m.Parts.Add(Part("PARED", 110, 0, 0, "pla-fdm"));
        m.Mates.Add(new Mate("F", MateKind.Fixed, MateRef.AxisY("PARED")));
        var meshes = new Dictionary<string, TriangleMesh>(StringComparer.Ordinal) { ["PARED"] = PhysicsSceneTests.Box(20, 100, 100) };
        using var s = Scene(m, meshes);
        // VL53L0X: cono de 25°, 2 m.
        var range = new RangeSensor(null, default, new Point3d(1, 0, 0), 12.5 * Math.PI / 180, 2);
        s.Add(range);
        Assert.Equal(0.1, range.Distance!.Value, 0.0005);
        Assert.Equal(MechanicsLibraryTests.Materials().Find("pla-fdm")!.Reflectance!.Value, range.Reflectance, 9);
        var away = new RangeSensor(null, default, new Point3d(-1, 0, 0), 12.5 * Math.PI / 180, 2);
        s.Add(away);
        Assert.Null(away.Distance);
    }

    [JoltFact]
    public void The_inertial_probe_reads_one_g_up_at_rest_and_zero_in_free_fall()
    {
        var m = new MechanicsModel();
        m.Parts.Add(Part("BASE", 0, -5, 0));
        m.Parts.Add(Part("SOBRE", 0, 5, 0));
        m.Parts.Add(Part("CAE", 300, 500, 0));
        m.Mates.Add(new Mate("F", MateKind.Fixed, MateRef.AxisY("BASE")));
        var meshes = new Dictionary<string, TriangleMesh>(StringComparer.Ordinal)
        {
            ["BASE"] = PhysicsSceneTests.Box(200, 10, 200), ["SOBRE"] = PhysicsSceneTests.Box(20, 10, 20), ["CAE"] = PhysicsSceneTests.Box(20, 10, 20),
        };
        using var s = Scene(m, meshes);
        var still = new InertialProbe("SOBRE", default);
        var falling = new InertialProbe("CAE", default);
        s.Add(still);
        s.Add(falling);
        Run(s, 0.2);
        Assert.Equal(9.81, still.Acceleration.Y, 0.05);
        Assert.Equal(0, still.Acceleration.X, 0.05);
        Assert.Equal(0, falling.Acceleration.Length(), 0.1);
    }
}
