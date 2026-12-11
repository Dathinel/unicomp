// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Cad.Kernel;
using Unicomp.Core.Circuit;
using Unicomp.Core.Editor;
using Unicomp.Core.Mechanics;
using Unicomp.Core.Physics;
using Unicomp.Core.Sync;
using Unicomp.Core.Tests.Physics;
using Xunit.Abstractions;

namespace Unicomp.Core.Tests.Avr;

/// <summary>
/// El ejemplo de Daniel (§5.4, guias\servo-boton.unicomp) con una placa Uno en lugar del ESP32: el mismo montaje y la misma mecánica,
/// el sketch con Servo.h (D9), el botón en D2 por INT0 y el LED en D13, compilado con arduino-cli y corrido en el ATmega328P propio
/// con la física de Jolt acoplada. Es el criterio de terminado de F9 («el ejemplo de Daniel corre con un Uno»).
/// </summary>
public sealed class AvrServoBotonTests(ITestOutputHelper output)
{
    public const string SketchText = """
        // Servo, paleta y botón (diseno-micros-fisica.md §5.4) con una placa Uno: el servo va de 0° a 90° y vuelve cada 2 s, un grado
        // cada 5 ms; la paleta pulsa el botón de D2 y el LED de D13 se enciende mientras está pulsado (por interrupción).
        #include <Servo.h>

        const int PIN_SERVO = 9, PIN_BOTON = 2, PIN_LED = 13;
        Servo servo;

        void boton() {
          digitalWrite(PIN_LED, !digitalRead(PIN_BOTON));
        }

        void setup() {
          pinMode(PIN_LED, OUTPUT);
          pinMode(PIN_BOTON, INPUT_PULLUP);
          attachInterrupt(digitalPinToInterrupt(PIN_BOTON), boton, CHANGE);
          servo.attach(PIN_SERVO, 500, 2400);              // el recorrido del SG90: 0° = 0,5 ms, 180° = 2,4 ms
          servo.write(0);
          delay(500);
        }

        void loop() {
          for (int g = 0; g <= 90; g++) { servo.write(g); delay(5); }
          delay(2000 - 91 * 5);
          for (int g = 90; g >= 0; g--) { servo.write(g); delay(5); }
          delay(2000 - 91 * 5);
        }
        """;

    /// <summary>De los pines del ESP32 del ejemplo a los del Uno.</summary>
    private static readonly Dictionary<string, string> UnoPins = new() { ["G13"] = "D9", ["G27"] = "D2", ["G2"] = "D13", ["GND"] = "GND" };

    /// <summary>El montaje del ejemplo con U1 cambiado por la placa Uno y sus cables llevados a D9, D2 y D13.</summary>
    public static Circuit.Circuit WithUno(Circuit.Circuit esp)
    {
        var c = esp.Copy();
        int i = c.Components.FindIndex(x => x.Reference == "U1");
        c.Components[i] = c.Components[i] with { DefinitionId = "Placa_Uno_R3", Firmware = null };
        PinRef Map(PinRef p) => p.Component == "U1" ? new PinRef("U1", UnoPins[p.Pin]) : p;
        for (int w = 0; w < c.Wires.Count; w++) c.Wires[w] = c.Wires[w] with { A = Map(c.Wires[w].A), B = Map(c.Wires[w].B) };
        return c;
    }

    private sealed class Watch(ServoDrive servo, int led) : IPhysicsDevice
    {
        private CircuitSimulation? _circuit;
        public string Name => "orden";
        public double? Command { get; private set; }
        public double? LedOn { get; private set; }

        public void Attach(PhysicsScene scene) => (Command, LedOn) = (null, null);

        public void Couple(CircuitSimulation? circuit) => _circuit = circuit;

        private bool _atZero;

        // Servo.h saca un primer pulso de 1500 µs (90°) entre attach() y write(0), como en la placa: la orden que cuenta es la primera
        // subida desde 0° (la rampa del loop, tras el delay(500)).
        public void After(PhysicsScene scene, double dt)
        {
            // Medio grado: el pulso de 0° sale con el redondeo del tic del Timer1 (0,5 µs) y no da 0 exacto.
            const double Half = Math.PI / 360;
            if (servo.Target < Half) _atZero = true;
            else if (Command is null && _atZero) Command = scene.Time - dt;
        }

        public void BeforeCircuitStep(double time, double dt)
        {
            if (Command is not null && LedOn is null && _circuit?.Simulator.Voltage(led) > 2.5) LedOn = time;
        }
    }

    [JoltFact]
    public void El_ejemplo_del_servo_y_el_boton_corre_con_un_Uno()
    {
        if (AvrBench.Cli is null) return;
        var (a, _) = ServoButtonExample.Build();
        var circuit = WithUno(a.Circuit);
        var catalog = AvrCosimTests.Catalog.Value;
        var commercials = MechanicsLibraryTests.Commercials();
        var host = new AvrHost().With("U1", AvrBench.Hex("servo_boton_uno", SketchText));
        using var live = new LiveSimulation(catalog) { Micros = host };
        live.Set(circuit);
        var m = a.Mechanics;
        using var scene = PhysicsScene.Build(m, new PhysicsSceneOptions
        {
            Materials = MechanicsLibraryTests.Materials(),
            Commercials = commercials,
            Mesh = p => MechanicsMesh.Build(p, m, commercials),
            Frames = AssemblySolver.Solve(m).Frames,
            Threads = 2,
        });
        var devices = PhysicsCoupling.Attach(scene, m, circuit, catalog, commercials);
        var servo = Assert.Single(devices.OfType<ServoDrive>());
        var button = Assert.Single(devices.OfType<ContactSwitch>());
        var watch = new Watch(servo, live.Node(new PinRef("U1", "D13"))!.Value);
        scene.Add(watch);
        live.Physics = new PhysicsClock(scene);
        while (watch.LedOn is null && (live.Snapshot?.Time ?? 0) < 3) live.Advance(0.05);
        Assert.Null(host.Opened[0].Fault);
        Assert.True(watch.Command is not null, $"el servo no recibió pulsos (a {live.Snapshot!.Time:0.000} s)");
        Assert.True(watch.LedOn is not null, $"el LED no se encendió (botón: {string.Join(", ", button.History)})");
        double delay = watch.LedOn!.Value - watch.Command!.Value;
        var along = scene.FrameOf("P3")!.Value.Rotate(new Point3d(1, 0, 0));
        double paddle = Math.Atan2(-along.Z, along.X) * 180 / Math.PI;
        output.WriteLine($"orden en {watch.Command:0.000} s, botón en {button.History.First(e => e.Level).Time:0.0000} s, LED en {watch.LedOn:0.0000} s: {delay * 1000:0.0} ms; paleta a {paddle:0.0}°");
        // Lo mismo que con el ESP32 (ServoBotonQemuTests): la paleta toca el botón hacia los 60° y el LED se enciende 0,25–0,45 s después de la orden.
        Assert.InRange(delay, 0.25, 0.45);
        Assert.InRange(paddle, 55, 62);
    }
}
