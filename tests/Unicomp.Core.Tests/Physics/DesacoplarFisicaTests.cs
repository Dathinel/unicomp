// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Circuit;
using Unicomp.Core.Cosim;
using Unicomp.Core.Devices.BuiltIn;
using Unicomp.Core.Editor;
using Unicomp.Core.Mechanics;
using Unicomp.Core.Physics;
using Unicomp.Core.Tests.Devices;

namespace Unicomp.Core.Tests.Physics;

/// <summary>
/// La revisión ucrev1 (19-nov), hallazgo 4: retirar la física con <c>LiveSimulation.Physics = null</c> devuelve a los modelos de
/// dispositivo a su modo autónomo (el servo y los sensores de reflexión no se quedan en «físico»).
/// </summary>
public sealed class DesacoplarFisicaTests
{
    /// <summary>La cara física de una pieza sin cuerpos: lo que dice la escena de su eje o de lo que tiene delante.</summary>
    private sealed class Axis(string component) : IPhysicsDevice
    {
        public Dictionary<string, double> Readings { get; } = [];

        public string Name => "eje de " + component;

        public string? Component => component;

        public bool TryRead(string quantity, out double value) => Readings.TryGetValue(quantity, out value);

        public void Attach(PhysicsScene scene) { }
    }

    private static PinRef Pin(string text) => new(text.Split('.')[0], text.Split('.')[1]);

    private static PwmDescriptor Pulse(double us) => new(0, 0, true, 20_000_000_000, (ulong)(us * 1e6), 0, 16, 1);

    private static T Model<T>(PhysicsScene scene, string reference) => scene.Circuit!.Devices.For(reference).Select(e => e.Model).OfType<T>().Single();

    [JoltFact]
    public void Un_servo_al_que_se_le_quita_la_fisica_vuelve_a_seguir_los_pulsos_y_suelta_la_carga()
    {
        var c = new Circuit.Circuit();
        c.Components.Add(new ComponentInstance("V1", "Bateria_9V_clip", 5));
        c.Components.Add(new ComponentInstance("M1", "Servo_SG90"));
        c.Connect(Pin("V1.VCC"), Pin("M1.+"));
        c.Connect(Pin("V1.GND"), Pin("M1.-"));
        using var live = new LiveSimulation(F4Catalog.Catalog);
        live.Set(c);
        using var scene = PhysicsScene.Build(new MechanicsModel(), new PhysicsSceneOptions { Threads = 0 });
        // El eje está a 30° y pide 0,3 A de par.
        var axis = new Axis("M1");
        axis.Readings["angle"] = Math.PI / 6;
        axis.Readings["current"] = 0.3;
        scene.Add(axis);
        live.Physics = new PhysicsClock(scene);
        live.Advance(0.05);
        var servo = Model<Servo>(scene, "M1");
        servo.OnPwm("SIG", Pulse(1450));
        live.Advance(0.05);
        Assert.Equal(30, servo.Angle, 6);
        Assert.Equal(0.3, servo.Amps, 6);

        // Sin la física, el servo va hacia el pulso a la velocidad de la hoja (0,1 s cada 60°) y consume lo del reposo.
        live.Physics = null;
        servo.OnPwm("SIG", Pulse(2000));
        live.Advance(0.5);
        Assert.Equal(180 * (2000 - 500) / 1900.0, servo.Angle, 6);
        Assert.Equal(Servo.Sg90.IdleAmps, servo.Amps, 6);
    }

    [JoltFact]
    public void Un_sensor_de_reflexion_al_que_se_le_quita_la_fisica_vuelve_a_seguir_su_distancia()
    {
        var c = new Circuit.Circuit();
        c.Components.Add(new ComponentInstance("V1", "Bateria_9V_clip", 5));
        c.Components.Add(new ComponentInstance("IR1", "FC-51"));
        c.Connect(Pin("V1.VCC"), Pin("IR1.VCC"));
        c.Connect(Pin("V1.GND"), Pin("IR1.GND"));
        using var live = new LiveSimulation(F4Catalog.Catalog);
        live.Set(c);
        using var scene = PhysicsScene.Build(new MechanicsModel(), new PhysicsSceneOptions { Threads = 0 });
        var axis = new Axis("IR1");
        axis.Readings["distance"] = 0.5;
        scene.Add(axis);
        live.Physics = new PhysicsClock(scene);
        live.Advance(0.05);
        var sensor = Model<Fc51>(scene, "IR1");
        // La física lo ve a 50 cm (el alcance es de 10): OUT alto, sin obstáculo.
        Assert.False(sensor.Obstacle);
        Assert.True(live.Snapshot!.Voltage(Pin("IR1.OUT")) > 3);

        // Sin la física, la distancia es la del deslizador: a 4 cm, OUT baja con el siguiente sondeo.
        live.Physics = null;
        Assert.True(live.SetQuantity("IR1", "distancia", 4));
        live.Advance(0.05);
        Assert.True(sensor.Obstacle);
        Assert.True(live.Snapshot!.Voltage(Pin("IR1.OUT")) < 0.5);
    }
}
