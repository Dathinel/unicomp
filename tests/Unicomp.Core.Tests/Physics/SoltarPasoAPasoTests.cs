// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Cosim;
using Unicomp.Core.Devices;
using Unicomp.Core.Devices.BuiltIn;
using Unicomp.Core.Physics;
using Unicomp.Core.Tests.Devices;
using Vec3 = System.Numerics.Vector3;

namespace Unicomp.Core.Tests.Physics;

/// <summary>La revisión ucrev1 (19-nov), hallazgo 5: un driver de pasos deshabilitado (EN alto, SLEEP bajo) suelta el eje.</summary>
public sealed class SoltarPasoAPasoTests
{
    /// <summary>Un par constante sobre una pieza, en cada paso: una carga pequeña que el par de retención aguanta.</summary>
    private sealed class Push(string part, Vec3 torque) : IPhysicsDevice
    {
        public string Name => "carga";

        public void Attach(PhysicsScene scene) { }

        public void Before(PhysicsScene scene, double dt) => scene.World.AddTorque(scene.BodyOf(part)!.Index, torque);
    }

    /// <summary>Lo que el driver pide al eje: el último <c>target</c> que puso.</summary>
    private sealed class Shaft : IPhysicsContext
    {
        public double Requested { get; private set; } = 12345;

        public double Time => 0;

        public bool TryRead(string quantity, out double value)
        {
            value = 0;
            return false;
        }

        public void Apply(string output, double value) => Requested = value;
    }

    [Fact]
    public void Un_driver_deshabilitado_pide_soltar_el_eje_y_habilitado_pide_su_angulo()
    {
        var shaft = new Shaft();
        var tmc = new StepDriver(StepDriver.Tmc2208, F4Catalog.Catalog.Get("TMC2208"));
        tmc.Attach(new TestDeviceHost());
        for (int i = 0; i < 8; i++)
        {
            tmc.OnPin(new PinEvent("STEP", true, i * 1e-3));
            tmc.OnPin(new PinEvent("STEP", false, i * 1e-3 + 5e-4));
        }
        tmc.Physics(shaft, 1e-3);
        Assert.Equal(-1.8 * Math.PI / 180, shaft.Requested, 1e-12);
        tmc.OnPin(new PinEvent("EN", true, 0));
        tmc.Physics(shaft, 1e-3);
        Assert.True(double.IsNaN(shaft.Requested), "con EN alto pide el ángulo en vez de soltar");
        tmc.OnPin(new PinEvent("EN", false, 0));
        tmc.Physics(shaft, 1e-3);
        Assert.Equal(-1.8 * Math.PI / 180, shaft.Requested, 1e-12);

        // A4988: RESET al aire (bajo) o SLEEP bajo también lo sueltan.
        var a4988 = new StepDriver(StepDriver.A4988, F4Catalog.Catalog.Get("A4988"));
        a4988.Attach(new TestDeviceHost());
        a4988.Physics(shaft, 1e-3);
        Assert.True(double.IsNaN(shaft.Requested));
        a4988.OnPin(new PinEvent("RST", true, 0));
        a4988.Physics(shaft, 1e-3);
        Assert.Equal(0, shaft.Requested);
        a4988.OnPin(new PinEvent("SLP", false, 0));
        a4988.Physics(shaft, 1e-3);
        Assert.True(double.IsNaN(shaft.Requested));
    }

    /// <summary>Ucrev2, hallazgo 5: el 28BYJ-48 con las cuatro bobinas apagadas está desenergizado: es el «deshabilitado» del ULN2003.</summary>
    [Fact]
    public void Un_ULN2003_con_las_cuatro_bobinas_apagadas_suelta_el_eje()
    {
        var shaft = new Shaft();
        var uln = new Uln2003Stepper();
        uln.Attach(new TestDeviceHost());
        // Sin ninguna entrada a nivel alto (las del ULN2003 sin conectar leen bajo): nada energiza el motor.
        uln.Physics(shaft, 1e-3);
        Assert.True(double.IsNaN(shaft.Requested), "sin bobinas energizadas pide un ángulo en vez de soltar");
        uln.OnPin(new PinEvent("IN1", true, 0));
        uln.Physics(shaft, 1e-3);
        Assert.Equal(0, shaft.Requested);
        uln.OnPin(new PinEvent("IN1", false, 1e-3));
        uln.Physics(shaft, 1e-3);
        Assert.True(double.IsNaN(shaft.Requested), "con las cuatro bobinas apagadas sigue pidiendo el ángulo");
        uln.OnPin(new PinEvent("IN2", true, 2e-3));
        uln.Physics(shaft, 1e-3);
        Assert.False(double.IsNaN(shaft.Requested));
    }

    /// <summary>Ucrev2, hallazgo 11: reiniciar la escena vuelve el motor a su estado de partida, con el driver sin soltar el eje.</summary>
    [JoltFact]
    public void Reiniciar_la_escena_vuelve_a_enganchar_un_paso_a_paso_soltado()
    {
        var m = DeviceTests.Arm(out var meshes);
        using var s = DeviceTests.Scene(m, meshes);
        var stepper = new StepperDrive("CAJA", holdingTorque: 0.4, stepsPerTurn: 200);
        s.Add(stepper);
        stepper.Apply("target", double.NaN);
        Assert.True(stepper.Released);
        s.Restart();
        Assert.False(stepper.Released, "tras reiniciar sigue soltando el eje hasta el próximo Apply");
    }

    [JoltFact]
    public void Un_paso_a_paso_que_el_driver_suelta_deja_de_retener_el_eje()
    {
        var m = DeviceTests.Arm(out var meshes);
        using var s = DeviceTests.Scene(m, meshes);
        var stepper = new StepperDrive("CAJA", holdingTorque: 0.4, stepsPerTurn: 200);
        s.Add(stepper);
        // 1 mN·m en la paleta: el par de retención (0,4 N·m) lo aguanta con una fracción de grado...
        s.Add(new Push("PALETA", new Vec3(0, 0.001f, 0)));
        DeviceTests.Run(s, 0.3);
        double held = stepper.Angle;
        Assert.InRange(Math.Abs(held), 0, 0.01);
        // ...pero con el driver deshabilitado (NaN: sin par) la misma carga gira el eje con la inercia de la paleta.
        stepper.Apply("target", double.NaN);
        DeviceTests.Run(s, 0.3);
        Assert.True(Math.Abs(stepper.Angle - held) > 0.5, $"el eje giró {stepper.Angle - held} rad: sigue con par de retención");
    }
}
