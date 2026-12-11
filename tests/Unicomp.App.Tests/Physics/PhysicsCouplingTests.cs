// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.App.Tests.Theme;
using Unicomp.Core.Cad.Kernel;
using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Cosim;
using Unicomp.Core.Devices;
using Unicomp.Core.Devices.BuiltIn;
using Unicomp.Core.Editor;
using Unicomp.Core.Geometry;
using Unicomp.Core.Mechanics;
using Unicomp.Core.Physics;
using Unicomp.Core.Serialization;
using Unicomp.Core.Simulation;
using Xunit.Abstractions;
using GVec = Unicomp.Core.Geometry.Vector3;
using Vec3 = System.Numerics.Vector3;

namespace Unicomp.App.Tests.Physics;

/// <summary>Prueba contra unicomp_jolt.dll: si no está compilada (build\compilar-jolt.ps1), xUnit la da por omitida.</summary>
public sealed class JoltFactAttribute : FactAttribute
{
    public JoltFactAttribute() => Skip = PhysicsScene.Missing;
}

/// <summary>
/// Lo que acopla la App al simular con «Física al simular» (MechanicsView arma la escena y llama a <see cref="PhysicsCoupling.Attach"/>):
/// el paso a paso, el encoder H206, los sensores de distancia y el MPU6050 con su salida eléctrica, el 49E de la estación, la tensión real
/// del servo y la banda transportadora.
/// </summary>
public sealed class PhysicsCouplingTests(ITestOutputHelper output)
{
    private static readonly Lazy<ComponentCatalog> s_catalog = new(() =>
    {
        var main = CatalogJson.ReadFile(Path.Combine(AppContext.BaseDirectory, "Datos", "catalogo.json"));
        var extra = CatalogJson.ReadFile(Path.Combine(AppContext.BaseDirectory, "Datos", "catalogo-f4.json"));
        var ids = extra.Components.Select(c => c.Id).ToHashSet();
        return main with { Components = [.. main.Components.Where(c => !ids.Contains(c.Id)), .. extra.Components] };
    });

    private static ComponentCatalog Catalog => s_catalog.Value;

    private static string Library(string file) => Path.Combine(NoLooseColorsTest.RepositoryRoot(), "build", file);

    private static MaterialLibrary Materials() => MechanicsLibraryJson.ReadMaterials(File.ReadAllText(Library("materiales.json")));

    private static readonly Point3d Y = new(0, 1, 0);

    /// <summary>Una caja cerrada de sx × sy × sz mm centrada en el origen, en metros (como las mallas de MechanicsMesh).</summary>
    private static TriangleMesh Box(double sx, double sy, double sz)
    {
        float x = (float)(sx / 2000), y = (float)(sy / 2000), z = (float)(sz / 2000);
        Vec3[] v = [new(-x, -y, -z), new(x, -y, -z), new(x, y, -z), new(-x, y, -z), new(-x, -y, z), new(x, -y, z), new(x, y, z), new(-x, y, z)];
        uint[] faces = [0, 3, 2, 0, 2, 1, 4, 5, 6, 4, 6, 7, 0, 1, 5, 0, 5, 4, 2, 3, 7, 2, 7, 6, 1, 2, 6, 1, 6, 5, 0, 4, 7, 0, 7, 3];
        var positions = faces.Select(i => v[i]).ToList();
        var normals = new List<Vec3>();
        for (int t = 0; t < positions.Count; t += 3)
        {
            var n = Vec3.Normalize(Vec3.Cross(positions[t + 1] - positions[t], positions[t + 2] - positions[t]));
            normals.AddRange([n, n, n]);
        }
        return new TriangleMesh(positions, normals, [.. Enumerable.Repeat(System.Numerics.Vector4.One, positions.Count)], [.. Enumerable.Range(0, positions.Count).Select(i => (uint)i)]);
    }

    private static MechPart Part(string id, double x, double y, double z, string? material = "mdf", string? device = null) =>
        new(id, id, PartKind.Imported, new Pose(new GVec((float)x, (float)y, (float)z))) { MaterialId = material, Device = device };

    /// <summary>Base fija, una caja bloqueada en ella y una paleta de 60 × 10 × 3 en el eje y de la caja: el eje de un motor o de un disco.</summary>
    private static (MechanicsModel Model, Dictionary<string, TriangleMesh> Meshes) Arm(string? caseDevice = null, string? paddleDevice = null)
    {
        var m = new MechanicsModel();
        m.Parts.Add(Part("BASE", 0, -5, 0));
        m.Parts.Add(Part("CAJA", 0, 10, 0, "abs-fdm", caseDevice));
        m.Parts.Add(Part("PALETA", 30, 26, 0, "triplex", paddleDevice));
        m.Mates.Add(new Mate("F", MateKind.Fixed, MateRef.AxisY("BASE")));
        m.Mates.Add(new Mate("L", MateKind.Lock, MateRef.AxisY("BASE"), MateRef.AxisY("CAJA")));
        m.Mates.Add(new Mate("C", MateKind.Concentric, new MateRef("CAJA", MateGeometry.Axis, default, Y), new MateRef("PALETA", MateGeometry.Axis, new Point3d(-30, 0, 0), Y)));
        m.Mates.Add(new Mate("P", MateKind.Coincident, new MateRef("CAJA", MateGeometry.Plane, new Point3d(0, 11, 0), Y), new MateRef("PALETA", MateGeometry.Plane, new Point3d(0, -5, 0), Y)));
        return (m, new(StringComparer.Ordinal) { ["BASE"] = Box(200, 10, 200), ["CAJA"] = Box(20, 20, 20), ["PALETA"] = Box(60, 10, 3) });
    }

    private static PhysicsScene Scene(MechanicsModel m, Dictionary<string, TriangleMesh> meshes) => PhysicsScene.Build(m, new PhysicsSceneOptions
    {
        Mesh = p => meshes.GetValueOrDefault(p.Id),
        Materials = Materials(),
        Threads = 0,
    });

    /// <summary>Una pila de 5 V (B1) para todo lo que se alimente.</summary>
    private static Circuit Powered()
    {
        var c = new Circuit();
        c.Components.Add(new ComponentInstance("B1", "Bateria_9V_clip", 5));
        return c;
    }

    private static void Supply(Circuit c, string reference, string vcc, string gnd)
    {
        c.Connect(new PinRef("B1", "VCC"), new PinRef(reference, vcc));
        c.Connect(new PinRef("B1", "GND"), new PinRef(reference, gnd));
    }

    private static T Model<T>(PhysicsScene scene, string reference) => scene.Circuit!.Devices.For(reference).Select(e => e.Model).OfType<T>().Single();

    /// <summary>
    /// Un TMC2208 con 100 pasos por segundo en STEP (un generador de pulsos) y el NEMA 17 que cuelga de 1A: la caja del motor es la pieza
    /// mecánica que es M1 por fuera. El driver de F4 cuenta los micropasos y el eje gira en la física (22,5° en 1 s: 100 / 8 / 200 vueltas).
    /// </summary>
    [JoltFact]
    public void The_stepper_driver_turns_the_motor_shaft_in_the_physics()
    {
        var c = Powered();
        c.Components.Add(new ComponentInstance("G1", "Bateria_9V_clip", Signal: new SignalSpec(SignalShape.Pulse, 5, 0, 100)));
        c.Components.Add(new ComponentInstance("U1", "TMC2208"));
        c.Components.Add(new ComponentInstance("M1", "NEMA17_17HS4401"));
        Supply(c, "U1", "TMC2208_VDD", "TMC2208_GND");
        c.Connect(new PinRef("G1", "GND"), new PinRef("B1", "GND"));
        c.Connect(new PinRef("G1", "VCC"), new PinRef("U1", "TMC2208_STEP"));
        c.Connect(new PinRef("M1", "A+"), new PinRef("U1", "TMC2208_1A"));
        var (m, meshes) = Arm(caseDevice: "M1");
        using var scene = Scene(m, meshes);
        var devices = PhysicsCoupling.Attach(scene, m, c, Catalog, null);
        var stepper = Assert.IsType<StepperDrive>(Assert.Single(devices));
        Assert.Equal("U1", stepper.Component);
        using var live = new LiveSimulation(Catalog);
        live.Set(c);
        live.Physics = new PhysicsClock(scene);
        var start = scene.FrameOf("PALETA")!.Value;
        live.Advance(1.0);
        var driver = Model<StepDriver>(scene, "U1");
        output.WriteLine($"{driver.Microsteps} micropasos: driver {driver.Angle:0.00}°, eje {stepper.Angle * 180 / Math.PI:0.00}°, perdidos {stepper.Lost}");
        Assert.InRange(Math.Abs(driver.Microsteps), 99, 101);
        Assert.Equal(driver.Angle, stepper.Angle * 180 / Math.PI, 1.8);
        Assert.Equal(0, stepper.Lost);
        // El 3D del circuito enseña el eje de la física.
        Assert.Equal(driver.Shaft!.Value, driver.Visual.Values[$"angle@{driver.Motor}"]);
        var rel = start.Inverse().Then(scene.FrameOf("PALETA")!.Value);
        double turned = Math.Acos(Math.Clamp((rel[0, 0] + rel[1, 1] + rel[2, 2] - 1) / 2, -1, 1)) * 180 / Math.PI;
        Assert.Equal(Math.Abs(driver.Angle), turned, 1.8);
    }

    /// <summary>
    /// El 28BYJ-48 va por hilos al zócalo del ULN2003 (A…D y COM, antes un solo pin MOTOR): la caja del motor encuentra su driver por el
    /// hilo azul en A y el eje del 3D sale como <c>angle@A</c>.
    /// </summary>
    [JoltFact]
    public void The_28BYJ48_finds_its_ULN2003_by_its_wires()
    {
        var c = Powered();
        c.Components.Add(new ComponentInstance("U1", "ULN2003"));
        c.Components.Add(new ComponentInstance("M1", "28BYJ-48"));
        foreach (var (wire, output) in new[] { ("AZUL", "A"), ("ROSA", "B"), ("AMARILLO", "C"), ("NARANJA", "D"), ("ROJO", "COM") })
            c.Connect(new PinRef("M1", wire), new PinRef("U1", output));
        var (m, meshes) = Arm(caseDevice: "M1");
        using var scene = Scene(m, meshes);
        var stepper = Assert.IsType<StepperDrive>(Assert.Single(PhysicsCoupling.Attach(scene, m, c, Catalog, null)));
        Assert.Equal("U1", stepper.Component);
        using var live = new LiveSimulation(Catalog);
        live.Set(c);
        live.Physics = new PhysicsClock(scene);
        live.Advance(0.01);
        Assert.Contains("angle@A", Model<Uln2003Stepper>(scene, "U1").Visual.Values.Keys);
    }

    /// <summary>El disco de la paleta gira a 1 vuelta/s en la ranura del H206: D0 cambia 40 veces por segundo (20 ranuras).</summary>
    [JoltFact]
    public void The_H206_counts_the_slots_of_the_disk_on_D0()
    {
        var c = Powered();
        c.Components.Add(new ComponentInstance("E1", "H206_encoder"));
        Supply(c, "E1", "VCC", "GND");
        var (m, meshes) = Arm(paddleDevice: "E1");
        using var scene = Scene(m, meshes);
        var disk = Assert.IsType<EncoderDisk>(Assert.Single(PhysicsCoupling.Attach(scene, m, c, Catalog, null)));
        scene.Add(new RotorDrive("PALETA", _ => 2 * Math.PI));
        using var live = new LiveSimulation(Catalog);
        live.Set(c);
        live.Physics = new PhysicsClock(scene);
        int d0 = live.Node(new PinRef("E1", "D0"))!.Value;
        live.SetScopeNodes(d0);
        live.Advance(1.2);
        var h206 = Model<H206>(scene, "E1");
        int changes = 0;
        double[] v = live.Scope.Snapshot(0);
        for (int i = 1; i < v.Length; i++)
            if ((v[i - 1] > 2.5) != (v[i] > 2.5)) changes++;
        output.WriteLine($"{disk.History.Count} flancos del disco, {h206.Edges} en D0, {changes} cambios en el osciloscopio");
        // Lo que la física fechó en su último milisegundo (va 1 ms por delante) aún no llegó al MNA.
        Assert.InRange(h206.Edges, disk.History.Count - 1, disk.History.Count);
        Assert.InRange(changes, 40, 49);
        Assert.InRange(changes, h206.Edges - 1, h206.Edges + 1);
    }

    /// <summary>
    /// Un techo de MDF a 50 mm sobre cuatro sensores que miran hacia arriba (su +Y) y una tapa de cartulina a 2,5 mm del TCRT5000: cada
    /// uno saca por su salida eléctrica la distancia del rayo de la física (el eco del HC-SR04, el registro del VL53L0X por I²C, OUT del
    /// FC-51, AO y DO del TCRT5000), y el MPU6050 en reposo lee 1 g hacia su +Y por I²C. Los sensores son cuerpos: el rayo sale de dentro
    /// de su propia caja.
    /// </summary>
    [JoltFact]
    public void The_range_sensors_and_the_MPU6050_read_the_physics_on_their_outputs()
    {
        var c = Powered();
        c.Components.Add(new ComponentInstance("G1", "Bateria_9V_clip", Signal: new SignalSpec(SignalShape.Pulse, 5, 0, 20, Duty: 0.004)));
        c.Connect(new PinRef("G1", "GND"), new PinRef("B1", "GND"));
        foreach (var (reference, id, vcc) in new[] { ("US1", "HC-SR04", "VCC"), ("TOF1", "VL53L0X_GY-VL53L0XV2", "VIN"), ("IR1", "FC-51", "VCC"), ("LN1", "TCRT5000_modulo", "VCC"), ("IMU1", "GY-521_MPU6050", "VCC") })
        {
            c.Components.Add(new ComponentInstance(reference, id));
            Supply(c, reference, vcc, "GND");
        }
        c.Connect(new PinRef("G1", "VCC"), new PinRef("US1", "TRIG"));
        var m = new MechanicsModel();
        var meshes = new Dictionary<string, TriangleMesh>(StringComparer.Ordinal);
        void Fixed(MechPart p, TriangleMesh mesh)
        {
            m.Parts.Add(p);
            m.Mates.Add(new Mate("F" + p.Id, MateKind.Fixed, MateRef.AxisY(p.Id)));
            meshes[p.Id] = mesh;
        }
        Fixed(Part("BASE", 0, -5, 0), Box(300, 10, 300));
        Fixed(Part("TECHO", -20, 52, 0), Box(140, 4, 60));
        Fixed(Part("TAPA", 60, 6.5, 0, "cartulina"), Box(10, 4, 10));
        Fixed(Part("S_US", -60, 2, 0, "abs-fdm", "US1"), Box(10, 4, 10));
        Fixed(Part("S_TOF", -20, 2, 0, "abs-fdm", "TOF1"), Box(10, 4, 10));
        Fixed(Part("S_IR", 20, 2, 0, "abs-fdm", "IR1"), Box(10, 4, 10));
        Fixed(Part("S_LN", 60, 2, 0, "abs-fdm", "LN1"), Box(10, 4, 10));
        Fixed(Part("S_IMU", 0, 2, 60, "abs-fdm", "IMU1"), Box(10, 4, 10));
        using var scene = Scene(m, meshes);
        var devices = PhysicsCoupling.Attach(scene, m, c, Catalog, null);
        Assert.Equal(["US1", "TOF1", "IR1", "LN1", "IMU1"], devices.Select(d => d.Component));
        using var live = new LiveSimulation(Catalog);
        live.Set(c);
        live.Physics = new PhysicsClock(scene);
        live.Advance(0.2);

        Assert.All(devices.OfType<RangeSensor>().Take(3), r => Assert.Equal(0.048, r.Distance!.Value, 0.0005));
        // HC-SR04: el eco de 2·d/c a 20 °C.
        var us = Model<HcSr04>(scene, "US1");
        Assert.True(us.Measurements > 0);
        Assert.Equal(2 * 0.048 / (331.3 + 0.606 * 20), us.LastEcho, 1e-6);
        // FC-51: obstáculo a 4,8 cm, dentro de sus 10 cm: OUT bajo.
        Assert.True(live.Snapshot!.Voltage(new PinRef("IR1", "OUT")) < 0.5);
        // TCRT5000: cartulina (0,85) a 2,5 mm, el máximo de la hoja: AO a 0,15·VCC y DO bajo.
        Assert.Equal(5 * (1 - 0.85), live.Snapshot.Voltage(new PinRef("LN1", "AO"))!.Value, 0.05);
        Assert.True(live.Snapshot.Voltage(new PinRef("LN1", "DO")) < 0.5);

        I2cResponse Bus(DeviceEntry e, I2cEventKind kind, bool read = false, byte data = 0) =>
            DeviceBank.I2c(e, new I2cTransaction(kind, read, data, live.Snapshot!.Time));
        byte[] Read(DeviceEntry e, byte register, int count)
        {
            Bus(e, I2cEventKind.Start);
            Bus(e, I2cEventKind.Write, data: register);
            Bus(e, I2cEventKind.Start, true);
            var bytes = Enumerable.Range(0, count).Select(_ => Bus(e, I2cEventKind.Read, true).Data).ToArray();
            Bus(e, I2cEventKind.Stop, true);
            return bytes;
        }
        void Write(DeviceEntry e, byte register, byte value)
        {
            Bus(e, I2cEventKind.Start);
            Bus(e, I2cEventKind.Write, data: register);
            Bus(e, I2cEventKind.Write, data: value);
            Bus(e, I2cEventKind.Stop);
        }
        // VL53L0X: una medida suelta (SYSRANGE_START) y la distancia en mm.
        var tof = scene.Circuit!.Devices.For("TOF1").Single();
        Write(tof, 0x00, 0x01);
        live.Advance(0.05);
        Assert.NotEqual(0, Read(tof, 0x13, 1)[0] & 0x07);
        var range = Read(tof, 0x1E, 2);
        Assert.Equal(48, range[0] << 8 | range[1]);
        // MPU6050: despierto (PWR_MGMT_1 = 0), ACCEL_YOUT a ±2 g: 16384 por g.
        var imu = scene.Circuit.Devices.For("IMU1").Single();
        Write(imu, 0x6B, 0x00);
        var ay = Read(imu, 0x3D, 2);
        Assert.Equal(1, (short)(ay[0] << 8 | ay[1]) / 16384.0, 0.01);
    }

    /// <summary>
    /// Una banda de goma de 400 × 4 × 60 mm (<see cref="MechPart.Belt"/> hacia su +X) con un bloque de PLA encima: la App la acopla sola y el
    /// bloque llega a la velocidad de la banda. Con un rodillo en bisagra (r = 10 mm a 2 vueltas/s), la banda va a ω·r (antes no se acoplaba
    /// sola: hacía falta añadir el <see cref="ConveyorBelt"/> a mano).
    /// </summary>
    [JoltFact]
    public void The_belt_is_coupled_from_the_assembly_and_carries_what_is_on_it()
    {
        var (m, meshes) = Arm();
        m.Parts.Add(Part("BANDA", 0, 50, 150, "goma-nbr") with { Belt = new BeltDrive(new GVec(1, 0, 0)) { Speed = 200 } });
        m.Parts.Add(Part("BLOQUE", -100, 57, 150, "pla-fdm"));
        m.Mates.Add(new Mate("FB", MateKind.Fixed, MateRef.AxisY("BANDA")));
        meshes["BANDA"] = Box(400, 4, 60);
        meshes["BLOQUE"] = Box(20, 10, 20);
        using var scene = Scene(m, meshes);
        var belt = Assert.IsType<ConveyorBelt>(Assert.Single(PhysicsCoupling.Attach(scene, m, Powered(), Catalog, null)));
        Assert.Equal(0.2, belt.Speed, 9);
        int block = scene.BodyOf("BLOQUE")!.Index;
        for (int i = 0; i < 400; i++) scene.Advance(1e-3);
        Assert.Equal(0.2, scene.World.Velocity(block).Linear.X, 0.01);

        // Con rodillo: la paleta del brazo es el rodillo (bisagra en el eje de la caja) a 2 vueltas/s y 10 mm de radio.
        var (m2, meshes2) = Arm();
        m2.Parts.Add(Part("BANDA", 0, 50, 150, "goma-nbr") with { Belt = new BeltDrive(new GVec(1, 0, 0)) { Roller = "PALETA", RollerRadius = 10 } });
        m2.Mates.Add(new Mate("FB", MateKind.Fixed, MateRef.AxisY("BANDA")));
        meshes2["BANDA"] = Box(400, 4, 60);
        using var scene2 = Scene(m2, meshes2);
        var driven = Assert.IsType<ConveyorBelt>(Assert.Single(PhysicsCoupling.Attach(scene2, m2, Powered(), Catalog, null)));
        scene2.Add(new RotorDrive("PALETA", _ => 4 * Math.PI));
        for (int i = 0; i < 300; i++) scene2.Advance(1e-3);
        Assert.Equal(4 * Math.PI * 0.010, Math.Abs(driven.Speed), 0.002);
    }

    /// <summary>
    /// El servo con su + y su − cableados toma la tensión de ellos (par, velocidad y reinicio por tensión baja); sin cablear, la nominal.
    /// Antes el servo era un solo pin y siempre usaba la nominal.
    /// </summary>
    [JoltFact]
    public void The_servo_takes_the_voltage_of_its_wired_plus()
    {
        var c = Powered();
        c.Components.Add(new ComponentInstance("M1", "Servo_SG90"));
        c.Components.Add(new ComponentInstance("M2", "Servo_SG90"));
        Supply(c, "M1", "+", "-");
        var (m, meshes) = Arm(caseDevice: "M1");
        m.Parts.Add(Part("CAJA2", 100, 10, 0, "abs-fdm", "M2"));
        meshes["CAJA2"] = Box(20, 20, 20);
        using var scene = Scene(m, meshes);
        var drives = PhysicsCoupling.Attach(scene, m, c, Catalog, null).OfType<ServoDrive>().ToList();
        Assert.Equal(2, drives.Count);
        Assert.Equal(new PinRef("M1", "+"), drives[0].Supply);
        Assert.Equal(new PinRef("M1", "-"), drives[0].Ground);
        Assert.Null(drives[1].Supply);
        using var live = new LiveSimulation(Catalog);
        live.Set(c);
        live.Physics = new PhysicsClock(scene);
        live.Advance(0.05);
        Assert.Equal(5, drives[0].Volts, 0.05);
        Assert.Equal(Servo.Sg90.NominalVolts, drives[1].Volts);
        // El servo cableado consume del + lo que hace (en reposo, los 10 mA de la hoja).
        Assert.Equal(Servo.Sg90.IdleAmps, Model<Servo>(scene, "M1").Amps, 1e-9);
    }

    /// <summary>
    /// La estación de la guía (guias\estacion-mecanica.unicomp) trae el 49E como pieza que es KY1 por fuera: con un KY-024 en el circuito, el
    /// rotor gira con el viento del estímulo (estudio E1), los imanes pasan sobre el 49E y AO sigue el campo de la física (el estímulo en Hz
    /// ya no lo mueve), con un pulso por imán.
    /// </summary>
    [JoltFact]
    public void The_station_KY024_reads_its_rotor_from_the_physics()
    {
        Assembly a;
        using (var stream = File.OpenRead(Path.Combine(NoLooseColorsTest.RepositoryRoot(), "guias", "estacion-mecanica.unicomp"))) a = UnicompFile.Load(stream);
        var m = a.Mechanics;
        var hall = Assert.Single(m.Parts, p => p.Device == "KY1");
        Assert.Equal("49E del KY-024", hall.Name);
        const double Hz = 100;
        var c = Powered();
        c.Components.Add(new ComponentInstance("KY1", "KY-024", Stimulus: Hz));
        Supply(c, "KY1", "+", "G");
        var commercials = MechanicsLibraryJson.ReadCommercials(File.ReadAllText(Library("comerciales.json")));
        using var scene = PhysicsScene.Build(m, new PhysicsSceneOptions { Materials = Materials(), Commercials = commercials, Frames = AssemblySolver.Solve(m).Frames, Threads = 2 });
        var devices = PhysicsCoupling.Attach(scene, m, c, Catalog, commercials);
        var probe = Assert.Single(devices.OfType<MagneticProbe>());
        Assert.Single(devices.OfType<RotorDrive>());
        Assert.DoesNotContain(scene.Notices, n => n.Code is "FISICA_SIN_PIEZA" or "FISICA_SIN_MODELO");
        using var live = new LiveSimulation(Catalog);
        live.Set(c);
        live.Physics = new PhysicsClock(scene);
        int ao = live.Node(new PinRef("KY1", "AO"))!.Value;
        live.Advance(0.1);
        Assert.Same(probe, Assert.IsType<HallModule>(scene.Circuit!.Elements["KY1"]).Field);
        live.SetScopeNodes(ao);
        live.Advance(0.3);
        double[] v = live.Scope.Snapshot(0);
        double mid = (v.Max() + v.Min()) / 2;
        int pulses = 0;
        for (int i = 1; i < v.Length; i++)
            if (v[i - 1] < mid && v[i] >= mid) pulses++;
        output.WriteLine($"AO de {v.Min():0.000} a {v.Max():0.000} V, {pulses} pulsos en 0,3 s (estímulo {Hz} Hz)");
        Assert.True(v.Max() - v.Min() > 0.05, "AO no se mueve con los imanes");
        Assert.InRange(pulses, Hz * 0.3 - 2, Hz * 0.3 + 2);
    }
}
