// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Numerics;
using Unicomp.Core.Physics;

namespace Unicomp.Core.Tests.Physics;

/// <summary>Prueba contra unicomp_jolt.dll: si no está compilada (build\compilar-jolt.ps1), xUnit la da por omitida.</summary>
public sealed class JoltFactAttribute : FactAttribute
{
    public JoltFactAttribute() => Skip = PhysicsWorld.Missing;
}

/// <summary>La API de unicomp_jolt.dll (ronda F5): caída, determinismo, uniones, motores, CCD, arrastre y rayos, contra la física de libro.</summary>
public sealed class PhysicsWorldTests
{
    private const double Dt = 1e-3;

    private static int Floor(PhysicsWorld w, double y = 0)
    {
        int s = w.Box(new Vector3(1, 0.01f, 1), 0.001);
        return w.AddBody(new BodySpec(s, BodyMotion.Static, new Vector3(0, (float)y - 0.01f, 0), Quaternion.Identity));
    }

    [JoltFact]
    public void Loads_jolt_5_7()
    {
        Assert.Equal("5.7.0", PhysicsWorld.JoltVersion());
    }

    /// <summary>
    /// Modo caos, semilla 103 (paso 559): con la física encendida y el montaje cerrado, el reloj de la vista leía las poses de un mundo
    /// sin cuerpos y saltaba «Lectura de poses no válida» (un arreglo vacío llega como puntero nulo).
    /// </summary>
    [JoltFact]
    public void Reading_the_poses_of_an_empty_world_reads_nothing()
    {
        using var w = PhysicsWorld.Create(threads: 0);
        w.ReadPoses([]);
        Assert.Equal(0, w.BodyCount);
    }

    [JoltFact]
    public void Free_fall_follows_semi_implicit_euler()
    {
        using var w = PhysicsWorld.Create(threads: 0);
        int s = w.Sphere(0.01);
        int b = w.AddBody(new BodySpec(s, BodyMotion.Dynamic, new Vector3(0, 10, 0), Quaternion.Identity) { Mass = 0.1, LinearDamping = 0, AngularDamping = 0 });
        for (int i = 0; i < 1000; i++) w.Step(Dt, 1);
        // Euler semiimplícito: y(n) = y0 − g·dt²·n(n+1)/2.
        double expected = 10 - 9.81 * Dt * Dt * 1000 * 1001 / 2;
        Assert.Equal(expected, w.Pose(b).Position.Y, 3);
        Assert.Equal(-9.81, w.Velocity(b).Linear.Y, 2);
        Assert.Equal(0.1, w.Mass(b).Mass, 5);
    }

    [JoltFact]
    public void Bad_input_comes_back_as_exception_in_spanish()
    {
        using var w = PhysicsWorld.Create(threads: 0);
        var e = Assert.Throws<PhysicsException>(() => w.Box(new Vector3(-1, 1, 1)));
        Assert.Contains("Caja no válida", e.Message, StringComparison.Ordinal);
        Assert.Throws<PhysicsException>(() => w.Pose(3));
        int mesh = w.Mesh([new(0, 0, 0), new(1, 0, 0), new(0, 0, 1)], [0, 1, 2]);
        Assert.Contains("malla", Assert.Throws<PhysicsException>(() => w.AddBody(new BodySpec(mesh, BodyMotion.Dynamic, default, Quaternion.Identity))).Message, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Una pila de cajas que caen y chocan; devuelve la traza de poses de todos los pasos.</summary>
    private static float[] Pile(int threads, int steps = 600)
    {
        using var w = PhysicsWorld.Create(threads: threads);
        Floor(w);
        int box = w.Box(new Vector3(0.01f, 0.005f, 0.008f), 0.0005);
        for (int i = 0; i < 12; i++)
        {
            var rot = Quaternion.CreateFromYawPitchRoll(i * 0.3f, i * 0.1f, i * 0.05f);
            w.AddBody(new BodySpec(box, BodyMotion.Dynamic, new Vector3(i % 3 * 0.004f, 0.02f + i * 0.012f, i % 2 * 0.003f), rot) { Mass = 0.02, Friction = 0.5, Restitution = 0.2 });
        }
        var trace = new float[steps * w.BodyCount * 7];
        for (int k = 0; k < steps; k++)
        {
            w.Step(Dt);
            w.ReadPoses(trace.AsSpan(k * w.BodyCount * 7, w.BodyCount * 7));
        }
        return trace;
    }

    [JoltFact]
    public void Same_calls_give_the_same_trace_bit_for_bit_with_and_without_threads()
    {
        var one = Pile(0);
        Assert.Equal(one, Pile(0));
        Assert.Equal(one, Pile(2));
        Assert.Equal(one, Pile(4));
    }

    [JoltFact]
    public void Pendulum_on_a_hinge_has_the_book_period()
    {
        // Péndulo compuesto: varilla delgada de 0,2 m colgada de un extremo, T = 2π·√(2L/(3g)) en pequeñas oscilaciones.
        using var w = PhysicsWorld.Create(threads: 0);
        const float L = 0.2f;
        int rod = w.Box(new Vector3(0.002f, L / 2, 0.002f));
        int b = w.AddBody(new BodySpec(rod, BodyMotion.Dynamic, new Vector3(0, -L / 2, 0), Quaternion.Identity) { Mass = 0.05, LinearDamping = 0, AngularDamping = 0 });
        int h = w.Hinge(-1, b, Vector3.Zero, Vector3.UnitZ, Vector3.UnitX);
        // Se suelta a 5°.
        var start = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 5 * MathF.PI / 180);
        w.SetPose(b, new BodyPose(Vector3.Transform(new Vector3(0, -L / 2, 0), start), start));
        var crossings = new List<double>();
        double last = w.JointValue(h);
        for (int i = 1; i <= 3000; i++)
        {
            w.Step(Dt, 1);
            double a = w.JointValue(h);
            if (last > 0 && a <= 0) crossings.Add(i * Dt - Dt * a / (a - last));
            last = a;
        }
        double period = (crossings[^1] - crossings[0]) / (crossings.Count - 1);
        double book = 2 * Math.PI * Math.Sqrt(2 * L / (3 * 9.81));
        Assert.InRange(period, book * 0.99, book * 1.01);
    }

    [JoltFact]
    public void Hinge_velocity_motor_reaches_its_speed_and_limits_hold()
    {
        using var w = PhysicsWorld.Create(threads: 0);
        w.SetGravity(Vector3.Zero);
        int disk = w.Cylinder(0.002, 0.02);
        int b = w.AddBody(new BodySpec(disk, BodyMotion.Dynamic, Vector3.Zero, Quaternion.Identity) { Mass = 0.01 });
        int h = w.Hinge(-1, b, Vector3.Zero, Vector3.UnitY, Vector3.UnitX);
        w.Motor(h, MotorMode.Velocity, 10, limit: 1);
        for (int i = 0; i < 200; i++) w.Step(Dt);
        Assert.Equal(10, w.Velocity(b).Angular.Y, 1);

        int arm = w.Box(new Vector3(0.03f, 0.002f, 0.002f));
        int c = w.AddBody(new BodySpec(arm, BodyMotion.Dynamic, new Vector3(0.03f, 0.1f, 0), Quaternion.Identity) { Mass = 0.01 });
        int lim = w.Hinge(-1, c, new Vector3(0, 0.1f, 0), Vector3.UnitZ, Vector3.UnitX, -0.5, 0.5);
        w.Motor(lim, MotorMode.Velocity, 20, limit: 5);
        for (int i = 0; i < 500; i++) w.Step(Dt);
        Assert.InRange(w.JointValue(lim), 0.48, 0.52);
    }

    [JoltFact]
    public void Small_parts_keep_their_own_inertia()
    {
        // Con metros y kg, Jolt da por nula una inercia < 1e-6 kg·m² y pone la de una esfera de 1 m: la DLL trabaja en mm y g.
        using var w = PhysicsWorld.Create(threads: 0);
        w.SetGravity(Vector3.Zero);
        foreach (float half in new[] { 0.001f, 0.005f, 0.05f })
        {
            int s = w.Box(new Vector3(half, half, half));
            int b = w.AddBody(new BodySpec(s, BodyMotion.Dynamic, new Vector3(half * 10, 0, 0), Quaternion.Identity) { Mass = 0.005, AngularDamping = 0 });
            w.AddTorque(b, new Vector3(0, 0, 1e-6f));
            w.Step(Dt);
            double book = 0.005 * 8 * half * half / 12;
            Assert.Equal(1e-6 * Dt / book, w.Velocity(b).Angular.Z, 1e-6 * Dt / book * 1e-3);
        }
    }

    [JoltFact]
    public void Position_motor_of_a_servo_reaches_the_angle()
    {
        using var w = PhysicsWorld.Create(threads: 0);
        int arm = w.Box(new Vector3(0.015f, 0.002f, 0.003f));
        int b = w.AddBody(new BodySpec(arm, BodyMotion.Dynamic, new Vector3(0.015f, 0, 0), Quaternion.Identity) { Mass = 0.005 });
        int h = w.Hinge(-1, b, Vector3.Zero, Vector3.UnitZ, Vector3.UnitX);
        w.SetGravity(Vector3.Zero);
        w.Motor(h, MotorMode.Position, Math.PI / 2, limit: 0.18, frequency: 20, damping: 1);
        for (int i = 0; i < 500; i++) w.Step(Dt);
        Assert.Equal(Math.PI / 2, w.JointValue(h), 2);
    }

    [JoltFact]
    public void Block_on_an_incline_slides_with_the_pair_friction()
    {
        // Plano a 30° con μ = 0,3 (par de materiales 0–1): a = g·(sin θ − μ·cos θ) a lo largo del plano.
        using var w = PhysicsWorld.Create(threads: 0);
        w.SetPair(0, 1, 0.3, 0);
        var tilt = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -MathF.PI / 6);
        int plane = w.Box(new Vector3(1, 0.01f, 0.2f));
        w.AddBody(new BodySpec(plane, BodyMotion.Static, Vector3.Zero, tilt) { Material = 0, Friction = 1 });
        int block = w.Box(new Vector3(0.01f, 0.005f, 0.01f), 0.0005);
        var up = Vector3.Transform(Vector3.UnitY, tilt);
        var down = Vector3.Transform(Vector3.UnitX, tilt);
        int b = w.AddBody(new BodySpec(block, BodyMotion.Dynamic, up * 0.0151f, tilt) { Mass = 0.01, Material = 1, Friction = 1, LinearDamping = 0, AngularDamping = 0 });
        for (int i = 0; i < 100; i++) w.Step(Dt);
        var p0 = w.Pose(b).Position;
        double v0 = Vector3.Dot(w.Velocity(b).Linear, down);
        for (int i = 0; i < 300; i++) w.Step(Dt);
        double v1 = Vector3.Dot(w.Velocity(b).Linear, down);
        double a = (v1 - v0) / 0.3;
        double book = 9.81 * (Math.Sin(Math.PI / 6) - 0.3 * Math.Cos(Math.PI / 6));
        Assert.InRange(a, book * 0.97, book * 1.03);
        Assert.True(Vector3.Dot(w.Pose(b).Position - p0, down) > 0);
    }

    [JoltFact]
    public void Material_pair_sets_restitution()
    {
        using var w = PhysicsWorld.Create(threads: 0);
        w.SetPair(0, 1, 0.5, 0.8);
        int s = w.Box(new Vector3(1, 0.01f, 1), 0.001);
        w.AddBody(new BodySpec(s, BodyMotion.Static, new Vector3(0, -0.01f, 0), Quaternion.Identity) { Material = 0 });
        int ball = w.Sphere(0.005);
        int b = w.AddBody(new BodySpec(ball, BodyMotion.Dynamic, new Vector3(0, 0.105f, 0), Quaternion.Identity) { Mass = 0.004, Material = 1, LinearDamping = 0 });
        double top = 0;
        bool bounced = false;
        for (int i = 0; i < 500; i++)
        {
            w.Step(Dt);
            if (w.Velocity(b).Linear.Y > 0) bounced = true;
            else if (bounced) break;
            if (bounced) top = Math.Max(top, w.Pose(b).Position.Y - 0.005);
        }
        // Rebota a e²·h = 0,64·0,1 m.
        Assert.InRange(top, 0.064 * 0.9, 0.064 * 1.1);
    }

    [JoltFact]
    public void Gear_turns_the_other_wheel_by_the_ratio()
    {
        using var w = PhysicsWorld.Create(threads: 0);
        w.SetGravity(Vector3.Zero);
        int small = w.Cylinder(0.002, 0.01), big = w.Cylinder(0.002, 0.02);
        int a = w.AddBody(new BodySpec(small, BodyMotion.Dynamic, Vector3.Zero, Quaternion.Identity) { Mass = 0.002, AngularDamping = 0 });
        int b = w.AddBody(new BodySpec(big, BodyMotion.Dynamic, new Vector3(0.03f, 0, 0), Quaternion.Identity) { Mass = 0.008, AngularDamping = 0 });
        int ha = w.Hinge(-1, a, Vector3.Zero, Vector3.UnitY, Vector3.UnitX);
        int hb = w.Hinge(-1, b, new Vector3(0.03f, 0, 0), Vector3.UnitY, Vector3.UnitX);
        // 10 dientes contra 20: la grande gira la mitad y al revés (giro_b = −0,5·giro_a  ⇔  giro_a = −2·giro_b).
        w.Gear(a, b, Vector3.UnitY, Vector3.UnitY, 2, ha, hb);
        w.Motor(ha, MotorMode.Velocity, 4, limit: 1);
        for (int i = 0; i < 500; i++) w.Step(Dt);
        Assert.Equal(-0.5, w.JointValue(hb) / w.JointValue(ha), 2);
    }

    [JoltFact]
    public void Slider_and_rack_pinion_move_together()
    {
        using var w = PhysicsWorld.Create(threads: 0);
        w.SetGravity(Vector3.Zero);
        int pin = w.Cylinder(0.002, 0.01), bar = w.Box(new Vector3(0.05f, 0.002f, 0.002f));
        int p = w.AddBody(new BodySpec(pin, BodyMotion.Dynamic, Vector3.Zero, Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 2)) { Mass = 0.002 });
        int r = w.AddBody(new BodySpec(bar, BodyMotion.Dynamic, new Vector3(0, -0.012f, 0), Quaternion.Identity) { Mass = 0.01 });
        int h = w.Hinge(-1, p, Vector3.Zero, Vector3.UnitZ, Vector3.UnitX);
        int s = w.Slider(-1, r, new Vector3(0, -0.012f, 0), Vector3.UnitX, Vector3.UnitY);
        // Radio primitivo 10 mm: 100 rad por metro.
        w.RackPinion(p, r, Vector3.UnitZ, Vector3.UnitX, 100, h, s);
        // La cremallera a 10 mm/s durante 1 s: avanza 10 mm y el piñón gira 1 rad.
        w.Motor(s, MotorMode.Velocity, 0.01, limit: 10);
        for (int i = 0; i < 1000; i++) w.Step(Dt);
        Assert.Equal(0.01, w.JointValue(s), 3);
        Assert.Equal(100, w.JointValue(h) / w.JointValue(s), 0);
    }

    [JoltFact]
    public void Ccd_keeps_a_fast_coin_from_crossing_a_thin_wall()
    {
        static bool Crosses(bool ccd)
        {
            using var w = PhysicsWorld.Create(threads: 0);
            w.SetGravity(Vector3.Zero);
            int wall = w.Box(new Vector3(0.0005f, 0.05f, 0.05f));
            w.AddBody(new BodySpec(wall, BodyMotion.Static, Vector3.Zero, Quaternion.Identity));
            // Moneda de 1000 COP: Ø 26,7 mm y 2 mm de canto; de canto contra la pared a 40 m/s recorre 40 mm por paso.
            int coin = w.Cylinder(0.001, 0.01335, 0.0002);
            int b = w.AddBody(new BodySpec(coin, BodyMotion.Dynamic, new Vector3(-0.02f, 0, 0), Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2)) { Mass = 0.0095, Ccd = ccd });
            w.SetVelocity(b, new Vector3(40, 0, 0), Vector3.Zero);
            for (int i = 0; i < 3; i++) w.Step(Dt, 1);
            return w.Pose(b).Position.X > 0;
        }

        Assert.True(Crosses(false));
        Assert.False(Crosses(true));
    }

    [JoltFact]
    public void Drag_spring_pulls_the_body_to_the_mouse_and_lets_it_go()
    {
        using var w = PhysicsWorld.Create(threads: 0);
        Floor(w);
        int box = w.Box(new Vector3(0.01f, 0.01f, 0.01f), 0.001);
        int b = w.AddBody(new BodySpec(box, BodyMotion.Dynamic, new Vector3(0, 0.01f, 0), Quaternion.Identity) { Mass = 0.05 });
        for (int i = 0; i < 100; i++) w.Step(Dt);
        int d = w.BeginDrag(b, new Vector3(0, 0.02f, 0), frequency: 5, damping: 1);
        var target = new Vector3(0.05f, 0.08f, 0);
        for (int i = 0; i < 1500; i++)
        {
            w.MoveDrag(d, target, Dt);
            w.Step(Dt);
        }
        // Colgado del punto agarrado: ese punto queda en el ratón (el resorte apenas cede con 50 g a 5 Hz: g/ω² ≈ 1 cm).
        Assert.InRange(w.Pose(b).Position.X, 0.03, 0.07);
        Assert.True(w.Pose(b).Position.Y > 0.04);
        w.EndDrag(d);
        for (int i = 0; i < 1000; i++) w.Step(Dt);
        Assert.InRange(w.Pose(b).Position.Y, 0.008, 0.012);
        // El ancla se reutiliza.
        Assert.Equal(d, w.BeginDrag(b, w.Pose(b).Position));
    }

    [JoltFact]
    public void Raycast_finds_the_first_body()
    {
        using var w = PhysicsWorld.Create(threads: 0);
        int floor = Floor(w);
        int box = w.Box(new Vector3(0.01f, 0.01f, 0.01f));
        int b = w.AddBody(new BodySpec(box, BodyMotion.Dynamic, new Vector3(0, 0.05f, 0), Quaternion.Identity));
        var hit = w.Raycast(new Vector3(0, 0.2f, 0), new Vector3(0, -1, 0));
        Assert.NotNull(hit);
        Assert.Equal(b, hit.Value.Body);
        Assert.Equal(0.14, hit.Value.Fraction, 3);
        Assert.Equal(1, hit.Value.Normal.Y, 3);
        Assert.Equal(floor, w.Raycast(new Vector3(0.5f, 0.2f, 0), new Vector3(0, -1, 0))!.Value.Body);
        Assert.Null(w.Raycast(new Vector3(5, 0.2f, 0), new Vector3(0, -1, 0)));
    }
}
