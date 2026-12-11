// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.IO.Compression;
using System.Runtime.Versioning;
using Unicomp.App.Services.Micros;
using Unicomp.App.Tests.Theme;
using Unicomp.Core.Circuit;
using Unicomp.Core.Editor;
using Unicomp.Core.Mechanics;
using Unicomp.Core.Physics;
using Unicomp.Core.Serialization;
using Unicomp.Core.Sync;
using Xunit.Abstractions;

namespace Unicomp.App.Tests.Micros;

/// <summary>
/// El ejemplo de §5.4 (guias\servo-boton.unicomp) con su sketch de verdad: servo_boton.ino compilado con arduino-cli y corrido en QEMU,
/// con la física de Jolt acoplada por el reloj virtual. Es el mismo escenario que AcceptanceTests corre con el micro falso.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class ServoBotonQemuTests(ITestOutputHelper output)
{
    /// <summary>Cuándo pide el servo su primer grado (paso de física) y cuándo se enciende el LED (paso del MNA, 100 µs).</summary>
    private sealed class Watch(ServoDrive servo, int led) : IPhysicsDevice
    {
        private CircuitSimulation? _circuit;
        public string Name => "orden";
        public double? Command { get; private set; }
        public double? LedOn { get; private set; }

        public void Attach(PhysicsScene scene) => (Command, LedOn) = (null, null);

        public void Couple(CircuitSimulation? circuit) => _circuit = circuit;

        /// <summary>Cómo ve el MNA el pin del servo (para el mensaje de un fallo).</summary>
        public string Servo(int gpio) => _circuit?.Elements.Values.OfType<Core.Simulation.McuPins>().FirstOrDefault() is { } pins && pins.IndexOf(gpio) is >= 0 and int i
            ? $"G{gpio}: {pins.State(i)}, objetivo {servo.Target?.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture) ?? "ninguno"} rad" : "sin micro";

        public void After(PhysicsScene scene, double dt)
        {
            if (Command is null && servo.Target > 0) Command = scene.Time - dt;
        }

        // Lo que se lee antes del paso del MNA que empieza en «time» es como quedó el anterior.
        public void BeforeCircuitStep(double time, double dt)
        {
            if (Command is not null && LedOn is null && _circuit?.Simulator.Voltage(led) > 1.65) LedOn = time;
        }
    }

    [QemuFact]
    public void El_sketch_del_servo_y_el_boton_enciende_el_LED_a_tiempo_en_QEMU()
    {
        Assert.Null(PhysicsScene.Missing);
        string root = NoLooseColorsTest.RepositoryRoot();
        string file = Path.Combine(root, "guias", "servo-boton.unicomp");
        Assembly a;
        using (var stream = File.OpenRead(file)) a = UnicompFile.Load(stream);
        string folder = Path.Combine(Path.GetTempPath(), "unicomp-pruebas", "servo_boton");
        Directory.CreateDirectory(folder);
        using (var zip = ZipFile.OpenRead(file))
        using (var sketch = zip.GetEntry("codigo/U1/servo_boton/servo_boton.ino")!.Open())
        using (var out_ = File.Create(Path.Combine(folder, "servo_boton.ino")))
            sketch.CopyTo(out_);
        var catalog = QemuBench.Catalog;
        string fqbn = ArduinoCli.Fqbn(catalog.Find(a.Circuit.Components.Single(c => c.Reference == "U1").DefinitionId)!);
        var build = new ArduinoCli(QemuBench.Cli!, Path.Combine(Path.GetTempPath(), "unicomp-pruebas", "arduino")).BuildAsync(folder, fqbn).GetAwaiter().GetResult();
        Assert.True(build.Ok, $"No compiló servo_boton.ino: {build.Message}\n{build.Log}");

        string library = Path.Combine(root, "build");
        var materials = MechanicsLibraryJson.ReadMaterials(File.ReadAllText(Path.Combine(library, "materiales.json")));
        var commercials = MechanicsLibraryJson.ReadCommercials(File.ReadAllText(Path.Combine(library, "comerciales.json")));
        var m = a.Mechanics;
        using var scene = PhysicsScene.Build(m, new PhysicsSceneOptions
        {
            Materials = materials, Commercials = commercials, Mesh = p => MechanicsMesh.Build(p, m, commercials), Frames = AssemblySolver.Solve(m).Frames, Threads = 2,
        });
        var devices = PhysicsCoupling.Attach(scene, m, a.Circuit, catalog, commercials);
        var servo = Assert.Single(devices.OfType<ServoDrive>());
        var button = Assert.Single(devices.OfType<ContactSwitch>());

        using var host = new ModuleMcuHost(() => QemuBench.Module);
        host.Load("U1", build.Image!, Path.Combine(Path.GetTempPath(), "unicomp-pruebas", "flash-servo"));
        using var live = new LiveSimulation(catalog) { Micros = host };
        live.Set(a.Circuit);
        var watch = new Watch(servo, live.Node(new PinRef("U1", "G2"))!.Value);
        scene.Add(watch);
        live.Physics = new PhysicsClock(scene);
        while (watch.LedOn is null && (live.Snapshot?.Time ?? 0) < 3) live.Advance(0.05);
        Assert.Null(host.Micro("U1")!.Fault);
        Assert.True(watch.Command is not null, $"el servo no recibió pulsos del LEDC ({watch.Servo(13)}; {watch.Servo(2)}; {watch.Servo(27)}; a {live.Snapshot!.Time:0.000} s; serie: «{live.Serial("U1")}»; avisos: {string.Join(" | ", live.Snapshot!.Warnings.Select(w => w.Message))})");
        Assert.True(watch.LedOn is not null, $"el LED no se encendió (botón: {string.Join(", ", button.History)}; {watch.Servo(27)}, {live.Snapshot!.Voltage(new PinRef("U1", "G27")):0.000} V; {watch.Servo(2)}, {live.Snapshot!.Voltage(new PinRef("U1", "G2")):0.000} V; serie: «{live.Serial("U1")}»)");
        double delay = watch.LedOn!.Value - watch.Command!.Value;
        var along = scene.FrameOf("P3")!.Value.Rotate(new Core.Cad.Kernel.Point3d(1, 0, 0));
        double paddle = Math.Atan2(-along.Z, along.X) * 180 / Math.PI;
        output.WriteLine($"orden en {watch.Command:0.000} s, botón en {button.History.First(e => e.Level).Time:0.0000} s, LED en {watch.LedOn:0.0000} s: {delay * 1000:0.0} ms; paleta a {paddle:0.0}°");
        Assert.InRange(delay, 0.25, 0.45);
        // La paleta se mide al encenderse el LED, aún empujando: con ESP32Servo y el recorrido del SG90 (500–2400 µs) cada grado pedido es uno.
        Assert.InRange(paddle, 55, 62);
    }
}
