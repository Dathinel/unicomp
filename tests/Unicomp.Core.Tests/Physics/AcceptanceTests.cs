// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using Unicomp.Core.Cad.Kernel;
using Unicomp.Core.Circuit;
using Unicomp.Core.Editor;
using Unicomp.Core.Geometry;
using Unicomp.Core.Layout3D;
using Unicomp.Core.Mechanics;
using Unicomp.Core.Physics;
using Unicomp.Core.Serialization;
using Unicomp.Core.Tests.Cosim;
using Xunit.Abstractions;
using Vec3 = System.Numerics.Vector3;
using Quat = System.Numerics.Quaternion;

namespace Unicomp.Core.Tests.Physics;

/// <summary>Los criterios de terminado de la ronda F5 (diseno-micros-fisica.md §9.2): el ejemplo del servo, la moneda en la banda y el KY-024.</summary>
public sealed class AcceptanceTests(ITestOutputHelper output)
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    private static string ShippedPath => Path.Combine(Path.GetDirectoryName(MechanicsLibraryTests.BuildFile("x"))!, "..", "guias", ServoButtonExample.File);

    /// <summary>guias\servo-boton.unicomp es lo que arma <see cref="ServoButtonExample"/>, con su programa; con UNICOMP_REGENERAR=1 se reescribe.</summary>
    [Fact]
    public void The_shipped_servo_button_example_is_the_built_one()
    {
        var (built, files) = ServoButtonExample.Build();
        if (Environment.GetEnvironmentVariable("UNICOMP_REGENERAR") == "1")
        {
            using var fs = File.Create(ShippedPath);
            UnicompFile.Save(fs, built, null, files);
        }
        using var read = File.OpenRead(ShippedPath);
        var shipped = UnicompFile.Load(read);
        Assert.Equal(AssemblyJson.Write(built), AssemblyJson.Write(shipped));
        Assert.Equal("SW1", shipped.Mechanics.Parts.Single(p => p.Id == "P4").Device);
        read.Position = 0;
        using var zip = new System.IO.Compression.ZipArchive(read);
        using var sketch = new StreamReader(zip.GetEntry(ServoButtonExample.Sketch)!.Open());
        // Con core.autocrlf el texto del .cs sale con CRLF; el .unicomp guarda LF.
        Assert.Equal(ServoButtonExample.SketchText.ReplaceLineEndings("\n"), sketch.ReadToEnd());
    }

    /// <summary>La guía no trae posiciones en 3D: al abrirla, ninguna pieza queda «sin sitio» (el servo, sin patas para protoboard, espera suelto en la mesa).</summary>
    [Fact]
    public void Opening_the_shipped_servo_button_example_leaves_every_piece_placed()
    {
        using var read = File.OpenRead(ShippedPath);
        var session = new EditorSession(EstacionMeteoTests.Catalog, UnicompFile.Load(read));
        Assert.Empty(session.Unplaced);
        Assert.Null(session.UnplacedNotice);
        Assert.Equal(session.Views.Circuit.Components.Count, session.Views.Layout.Placements.Count);
        Assert.Null(session.Views.Layout.PlacementOf("M1")!.Anchor);
    }

    /// <summary>
    /// Tercer repaso con ratón (hallazgo 1): la App abre el ejemplo con <c>session.Load</c> (no con el constructor), y ese camino no
    /// completaba las posiciones: las 7 piezas quedaban «sin colocar» y el aviso culpaba a una protoboard vacía. Con el ejemplo de ahora
    /// (con la fuente de 12 V y el regulador), cada pieza queda colocada y la fuente, sin patas para protoboard, suelta en la mesa sin pisar la placa.
    /// </summary>
    [Fact]
    public void Loading_the_shipped_servo_button_example_in_a_session_leaves_every_piece_placed_and_the_supply_off_the_board()
    {
        var session = new EditorSession(EstacionMeteoTests.Catalog);
        using (var read = File.OpenRead(ShippedPath)) session.Load(read);
        Assert.Empty(session.Unplaced);
        Assert.Null(session.UnplacedNotice);
        var views = session.Views;
        Assert.Equal(views.Circuit.Components.Count, views.Layout.Placements.Count);
        Assert.Contains(views.Circuit.Components, c => c.DefinitionId == "Fuente_12V_5A");
        var supply = views.Circuit.Components.Single(c => c.DefinitionId == "Fuente_12V_5A").Reference;
        Assert.Null(views.Layout.PlacementOf(supply)!.Anchor);
        var box = AutoPlace3D.BoxOf(EstacionMeteoTests.Catalog.Get("Fuente_12V_5A"), views.Layout.PlacementOf(supply)!)!.Value;
        foreach (var board in views.Layout.NewBoard()!.Boards.Select(b => b.Bounds))
            Assert.False(box.Min.X < board.Max.X && board.Min.X < box.Max.X && box.Min.Z < board.Max.Z && board.Min.Z < box.Max.Z, "la fuente pisa la protoboard");
    }

    private sealed record Run(ulong Command, List<(ulong T, bool On)> Led, double ServoAngle, IReadOnlyList<PhysicsNotice> Notices, double PaddleAngle, string? Overload);

    /// <summary>Una corrida del ejemplo: el circuito con el micro falso, la escena del montaje acoplada y el reloj de la física.</summary>
    private static Run Scenario(double seconds)
    {
        var (a, _) = ServoButtonExample.Build();
        var catalog = EstacionMeteoTests.Catalog;
        var commercials = MechanicsLibraryTests.Commercials();
        var firmware = new ServoButtonFirmware();
        using var live = new LiveSimulation(catalog) { Micros = new FakeHost().With("U1", () => firmware) };
        live.Set(a.Circuit);
        var m = a.Mechanics;
        using var scene = PhysicsScene.Build(m, new PhysicsSceneOptions
        {
            Materials = MechanicsLibraryTests.Materials(),
            Commercials = commercials,
            Mesh = p => MechanicsMesh.Build(p, m, commercials),
            Frames = AssemblySolver.Solve(m).Frames,
            Threads = 2,
        });
        var devices = PhysicsCoupling.Attach(scene, m, a.Circuit, catalog, commercials);
        var servo = Assert.Single(devices.OfType<ServoDrive>());
        Assert.Single(devices.OfType<ContactSwitch>());
        live.Physics = new PhysicsClock(scene);
        for (double t = 0; t < seconds - 1e-9; t += 0.05) live.Advance(0.05);
        var frame = scene.FrameOf("P3")!.Value;
        var along = frame.Rotate(new Point3d(1, 0, 0));
        return new Run(firmware.CommandNs ?? 0, [.. firmware.LedChanges], servo.Angle, [.. devices.SelectMany(d => d.Notices)], Math.Atan2(-along.Z, along.X), live.Fault?.Message);
    }

    /// <summary>
    /// §5.4: el servo sube de 0° a 90° (un grado cada 5 ms); la paleta toca el émbolo a unos 60°, el botón cierra con más de 1,6 N, G27 baja
    /// y la interrupción enciende el LED entre 0,25 y 0,45 s después de la orden; el servo queda bloqueado contra el botón y avisa. Diez
    /// corridas dan lo mismo hasta el nanosegundo (determinismo de la física, el MNA y el micro).
    /// </summary>
    [JoltFact]
    public void The_servo_button_example_lights_the_led_in_time_ten_times_the_same()
    {
        var first = Scenario(1.0);
        Assert.NotEqual(0UL, first.Command);
        var on = Assert.Single(first.Led, l => l.On);
        Assert.True(on.T > first.Command);
        double delay = (on.T - first.Command) * 1e-9;
        output.WriteLine(string.Create(Inv, $"orden en {first.Command * 1e-9:0.000} s; LED en {on.T * 1e-9:0.0000} s: {delay * 1000:0.0} ms; paleta a {first.PaddleAngle * 180 / Math.PI:0.0}°"));
        Assert.InRange(delay, 0.25, 0.45);
        // La paleta quedó contra el botón, a unos 60°.
        Assert.InRange(first.PaddleAngle * 180 / Math.PI, 55, 62);
        for (int i = 1; i < 10; i++)
        {
            var again = Scenario(1.0);
            Assert.Equal(first.Command, again.Command);
            Assert.Equal(first.Led, again.Led);
            Assert.Equal(first.ServoAngle, again.ServoAngle);
            Assert.Equal(first.PaddleAngle, again.PaddleAngle);
        }
    }

    [JoltFact]
    public void The_blocked_servo_warns_and_the_led_goes_off_when_it_comes_back()
    {
        var run = Scenario(2.9);
        Assert.Contains(run.Notices, n => n.Code == "FISICA_SERVO_TOPE");
        // El servo atascado tira de 650 mA del buck (3 A) y no de la NodeMCU: ninguna sobrecarga detiene la simulación.
        Assert.Null(run.Overload);
        // A los 2,5 s el servo vuelve a 0°: el botón suelta y el LED se apaga (al arrancar, el pull-up da un flanco que deja el LED apagado).
        var after = run.Led.Where(l => l.T > run.Command).ToList();
        Assert.Equal([true, false], after.Select(l => l.On));
        Assert.InRange(after[1].T * 1e-9, 2.5, 2.7);
        Assert.InRange(run.PaddleAngle * 180 / Math.PI, -2, 30);
    }

    /// <summary>Un cilindro de Ø d × h mm (eje y) en metros, como las mallas de MechanicsMesh.</summary>
    private static TriangleMesh Coin(double d, double h, int n = 32)
    {
        float r = (float)(d / 2000), y = (float)(h / 2000);
        var p = new List<Vec3>();
        for (int i = 0; i < n; i++)
        {
            float a0 = 2 * MathF.PI * i / n, a1 = 2 * MathF.PI * (i + 1) / n;
            Vec3 b0 = new(r * MathF.Cos(a0), -y, r * MathF.Sin(a0)), b1 = new(r * MathF.Cos(a1), -y, r * MathF.Sin(a1));
            Vec3 t0 = b0 with { Y = y }, t1 = b1 with { Y = y };
            p.AddRange([new Vec3(0, y, 0), t1, t0, new Vec3(0, -y, 0), b0, b1, b0, t0, t1, b0, t1, b1]);
        }
        var normals = new List<Vec3>();
        for (int t = 0; t < p.Count; t += 3)
        {
            var nn = Vec3.Normalize(Vec3.Cross(p[t + 1] - p[t], p[t + 2] - p[t]));
            normals.AddRange([nn, nn, nn]);
        }
        return new TriangleMesh(p, normals, [.. Enumerable.Repeat(System.Numerics.Vector4.One, p.Count)], [.. Enumerable.Range(0, p.Count).Select(i => (uint)i)]);
    }

    /// <summary>
    /// Una moneda de 1000 COP (Ø 26,7 × 2 mm, latón) cae en una canaleta de 40 mm de ancho con paredes de PLA de 3 mm sobre una banda de goma
    /// de 4 mm a 0,2 m/s (600 mm de largo, paredes de 60 mm para que no salte por encima), lanzada al azar (posición, giro, hasta 1,5 m/s contra una pared y 50 rad/s): en 10 000 corridas de 0,25 s nunca
    /// atraviesa la banda ni las paredes (CCD, §5.5) y acaba siempre dentro. Lo que se mete en un choque violento (la moneda gira y el barrido
    /// lineal del CCD no ve el giro) se mide y se informa. Cuatro escenas en paralelo, cada una con sus corridas (semilla = número de corrida).
    /// </summary>
    [JoltFact]
    public void A_1000_peso_coin_on_a_belt_never_tunnels_through_the_channel_in_10000_runs()
    {
        var m = new MechanicsModel();
        m.Parts.Add(DeviceTests.Part("BANDA", 0, -2, 0, "goma-nbr"));
        m.Parts.Add(DeviceTests.Part("PARED1", 0, 26, 21.5, "pla-fdm"));
        m.Parts.Add(DeviceTests.Part("PARED2", 0, 26, -21.5, "pla-fdm"));
        m.Parts.Add(DeviceTests.Part("MONEDA", 0, 20, 0, "laton-cuzn37"));
        foreach (string id in new[] { "BANDA", "PARED1", "PARED2" }) m.Mates.Add(new Mate("F" + id, MateKind.Fixed, MateRef.AxisY(id)));
        var meshes = new Dictionary<string, TriangleMesh>(StringComparer.Ordinal)
        {
            ["BANDA"] = PhysicsSceneTests.Box(600, 4, 40), ["PARED1"] = PhysicsSceneTests.Box(600, 60, 3), ["PARED2"] = PhysicsSceneTests.Box(600, 60, 3), ["MONEDA"] = Coin(26.7, 2),
        };
        const int Runs = 10_000, Workers = 4;
        var failures = new System.Collections.Concurrent.ConcurrentBag<string>();
        long steps = 0;
        // Lo más bajo que llegó el centro de la moneda (m); empezar en 0 dejaba la cifra del informe siempre en 0.
        double deepest = double.PositiveInfinity;
        var gate = new object();
        var wall = System.Diagnostics.Stopwatch.StartNew();
        Parallel.For(0, Workers, new ParallelOptions { MaxDegreeOfParallelism = Workers }, w =>
        {
            using var s = DeviceTests.Scene(m, meshes);
            s.Add(new ConveyorBelt("BANDA", new Point3d(1, 0, 0)) { Speed = 0.2 });
            var coin = s.BodyOf("MONEDA")!;
            Assert.True(coin.Ccd);
            for (int run = w; run < Runs; run += Workers)
            {
                var r = new Random(run);
                double U(double lo, double hi) => lo + (hi - lo) * r.NextDouble();
                var axis = Vec3.Normalize(new Vec3((float)U(-1, 1), (float)U(-1, 1), (float)U(-1, 1)) + new Vec3(0, 0, 1e-3f));
                s.World.SetPose(coin.Index, new BodyPose(new Vec3((float)U(-0.1, 0.05), (float)U(0.003, 0.025), (float)U(-0.006, 0.006)), Quat.CreateFromAxisAngle(axis, (float)U(0, Math.PI))));
                s.World.SetVelocity(coin.Index, new Vec3((float)U(-0.3, 0.5), (float)U(-1.5, 0), (float)U(-1.5, 1.5)), new Vec3((float)U(-50, 50), (float)U(-50, 50), (float)U(-50, 50)));
                double low = 1;
                for (int k = 0; k < 250; k++)
                {
                    s.Advance(1e-3);
                    var c = s.World.Pose(coin.Index).Position;
                    low = Math.Min(low, c.Y);
                    // Atravesar es salir por fuera: bajo la banda (y < −4 mm) o más allá de la cara de fuera de una pared (|z| > 23 mm).
                    if (Math.Abs(c.Z) > 0.023 || c.Y < -0.004)
                    {
                        failures.Add(string.Create(Inv, $"corrida {run}, paso {k}: ({c.X * 1000:0.0}, {c.Y * 1000:0.0}, {c.Z * 1000:0.0}) mm"));
                        break;
                    }
                }
                var end = s.World.Pose(coin.Index).Position;
                // Al final, dentro: entre las caras de dentro de las paredes (±20 mm) y sobre la banda.
                if (Math.Abs(end.Z) > 0.0201 || end.Y < 0)
                    failures.Add(string.Create(Inv, $"corrida {run} acaba fuera: ({end.X * 1000:0.0}, {end.Y * 1000:0.0}, {end.Z * 1000:0.0}) mm"));
                lock (gate) deepest = Math.Min(deepest, low);
                Interlocked.Add(ref steps, 250);
            }
        });
        output.WriteLine(string.Create(Inv, $"{Runs} corridas, {steps} pasos en {wall.Elapsed.TotalSeconds:0.0} s ({wall.Elapsed.TotalMilliseconds * 1000 * Workers / steps:0.0} µs por paso y escena); el centro bajó hasta {deepest * 1000:0.00} mm (en reposo, +1 mm)"));
        Assert.True(failures.IsEmpty, string.Join("\n", failures.Take(10)));
    }

    /// <summary>El campo más alto que ha leído el 49E en el eje de su sensor (T).</summary>
    private sealed class FieldPeak(MagneticProbe probe) : IPhysicsDevice
    {
        public string Name => "pico";
        public double Tesla { get; private set; }
        public void Attach(PhysicsScene scene) { }
        public void After(PhysicsScene scene, double dt) => Tesla = Math.Max(Tesla, probe.Tesla);
    }

    /// <summary>
    /// El KY-024 de la estación con su rotor en la física: el viento (el estímulo de KY1, 150 km/h) hace girar el rotor en su 608 por el
    /// estudio E1, los tres imanes Ø5 × 3 N42 pasan 3,6 mm sobre el 49E del disco (la pieza de StationMechanics que es KY1 por fuera) y el
    /// campo de dipolo de cada uno, no el estímulo en Hz, mueve AO; DO baja una vez por imán a la frecuencia del estímulo.
    /// </summary>
    [JoltFact]
    public void The_station_KY024_counts_a_physical_rotor_at_the_stimulus_frequency()
    {
        var circuit = EstacionMeteoTests.EstacionConKy024(150);
        var catalog = EstacionMeteoTests.Catalog;
        double hz = MotionRunner.SensorHz(circuit, catalog, "KY1")!.Value;
        var m = StationMechanics.Mdf().Mechanics;
        var start = AssemblySolver.Solve(m).Frames;
        var commercials = MechanicsLibraryTests.Commercials();
        var magnets = m.Parts.Where(p => p.Notes.Contains("norte hacia abajo", StringComparison.Ordinal))
            .Select(p => MagnetOnPart.FromCommercial(p, commercials, northDown: true)).OfType<MagnetOnPart>().ToList();
        Assert.Equal(3, magnets.Count);
        // El 49E de la estación es KY1 por fuera, en el círculo de los imanes y z["gap"] = 3,6 mm por debajo de su base.
        var hall = Assert.Single(m.Parts, p => p.Device == "KY1");
        Assert.Equal(StationMechanics.Heights(StationMechanics.TMdf, StationMechanics.TMdf)["gap"], start[magnets[0].Part].T.Y - Rigid.FromPose(hall.Pose).T.Y, 4);
        using var scene = PhysicsScene.Build(m, new PhysicsSceneOptions
        {
            Materials = MechanicsLibraryTests.Materials(), Commercials = commercials, Frames = start, Threads = 2,
        });
        var devices = PhysicsCoupling.Attach(scene, m, circuit, catalog, commercials);
        Assert.Single(devices.OfType<RotorDrive>());
        var probe = Assert.Single(devices.OfType<MagneticProbe>());
        var peak = new FieldPeak(probe);
        scene.Add(peak);

        using var live = new LiveSimulation(catalog);
        live.Set(circuit);
        // Como en la App: la física se cuelga con la simulación ya en marcha (el reloj del MNA va por 0,2 s y el de la física empieza en 0).
        live.Advance(0.2);
        var clock = new PhysicsClock(scene);
        live.Physics = clock;
        int dout = live.Node(new PinRef("U3", "G27"))!.Value;
        List<double> Falls()
        {
            double[] v = live.Scope.Snapshot(0);
            var falls = new List<double>();
            for (int i = 1; i < v.Length; i++)
                if (v[i - 1] >= 1.65 && v[i] < 1.65) falls.Add((i - 1 + (v[i - 1] - 1.65) / (v[i - 1] - v[i])) * live.Step);
            return falls;
        }
        live.SetScopeNodes(dout);
        var snap = live.Advance(0.45);
        // El 49E lee el campo del instante de la física que corresponde al del MNA (no 0,2 s más allá).
        Assert.Equal(probe.FieldAt(clock.NowNs * 1e-9) / probe.Unit, ((Unicomp.Core.Simulation.IMagneticField)probe).At(snap.Time), 1e-6);
        // Dentro del milisegundo de física el campo sigue al rotor (los imanes giran hacia atrás desde el final del paso): antes salía
        // constante en todo el paso y DO bajaba siempre en el borde de un milisegundo.
        Assert.NotEqual(probe.FieldAt(clock.NowNs * 1e-9), probe.FieldAt(clock.NowNs * 1e-9 - 5e-4));
        // Con un imán encima, el campo apunta hacia abajo (sale del norte): positivo en el eje del sensor.
        output.WriteLine(string.Create(Inv, $"campo con un imán encima: {peak.Tesla * 1000:0.0} mT"));
        Assert.True(peak.Tesla > 0.045, $"{peak.Tesla} T");
        var falls = Falls();
        // Lo que tarda el rotor en llegar a su velocidad no cuenta.
        falls.RemoveAll(t => t < 0.1);
        double doHz = (falls.Count - 1) / (falls[^1] - falls[0]);
        output.WriteLine(string.Create(Inv, $"estímulo {hz:0.000} Hz; DO de la física {doHz:0.000} Hz en {falls.Count} flancos"));
        Assert.Equal(hz, doHz, hz * 0.002);
        // Descolgar la física devuelve el KY-024 a su estímulo (si siguiera con la física, quieta, DO no bajaría).
        live.Physics = null;
        live.SetScopeNodes(dout);
        live.Advance(0.2);
        Assert.InRange(Falls().Count, hz * 0.2 - 2, hz * 0.2 + 2);
    }
}
