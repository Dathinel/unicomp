// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using Unicomp.Core.Cad.Kernel;
using Unicomp.Core.Mechanics;
using Unicomp.Core.Sync;
using Quat = System.Numerics.Quaternion;
using Vec3 = System.Numerics.Vector3;

namespace Unicomp.Core.Physics;

/// <summary>
/// Un actuador o sensor entre la física y la electrónica (diseno-micros-fisica.md §5.3, ronda F5). La escena lo llama siempre en el
/// mismo orden (el de <see cref="PhysicsScene.Devices"/>) y desde el hilo del mundo: <see cref="Before"/> pone fuerzas y motores con lo
/// que salió del circuito en el milisegundo anterior, <see cref="After"/> lee el mundo y fecha dentro del paso lo que cambió, y
/// <see cref="BeforeCircuitStep"/> lo entrega al MNA en el paso de 100 µs que le toca. Con <see cref="Component"/>, el dispositivo es la
/// cara física (§4.2) de los <c>IDeviceModel</c> de esa pieza del circuito: tras cada paso la escena les pasa lo que mide
/// (<see cref="TryRead"/>, <see cref="Edges"/>) y les deja pedir lo que mueve (<see cref="Apply"/>). Un solo modelo del servo o del paso
/// a paso: el de F4 entiende el pulso y este hace el par contra el eje.
/// </summary>
public interface IPhysicsDevice
{
    string Name { get; }

    /// <summary>La pieza del circuito cuyos modelos de dispositivo usan este como cara física; null si no hay modelo.</summary>
    string? Component => null;

    /// <summary>Lo que mide ahora, en el SI (<c>angle</c> en rad, <c>distance</c> en m, <c>acceleration.x</c> en m/s²).</summary>
    bool TryRead(string quantity, out double value)
    {
        value = 0;
        return false;
    }

    /// <summary>Lo que pide el modelo para el próximo paso (<c>target</c>: el ángulo objetivo en rad; NaN lo suelta).</summary>
    void Apply(string output, double value) { }

    /// <summary>Los cambios de la señal dentro del último paso, con el instante de la física.</summary>
    IReadOnlyList<SensorEdge> Edges(string signal) => [];

    /// <summary>Se ata a la escena recién armada (o rearmada): busca sus cuerpos y uniones y crea los suyos.</summary>
    void Attach(PhysicsScene scene);

    /// <summary>El circuito simulado al que se acopla (null sin circuito); cambia cada vez que se rearma.</summary>
    void Couple(CircuitSimulation? circuit) { }

    void Before(PhysicsScene scene, double dt) { }

    void After(PhysicsScene scene, double dt) { }

    void BeforeCircuitStep(double time, double dt) { }

    /// <summary>Lo que el dispositivo tiene que decir (un servo bloqueado, pasos perdidos), con código FISICA_*.</summary>
    IReadOnlyList<PhysicsNotice> Notices => [];
}

/// <summary>Auxiliares de los dispositivos: unidades, uniones de una pieza y avisos.</summary>
public static class PhysicsDevice
{
    internal static readonly CultureInfo Es = SpanishNumbers.Culture;

    public static Vec3 Meters(Point3d mm) => new((float)(mm.X * 1e-3), (float)(mm.Y * 1e-3), (float)(mm.Z * 1e-3));

    public static Point3d Millimeters(Vec3 m) => new(m.X * 1e3, m.Y * 1e3, m.Z * 1e3);

    public static Vec3 Unit(Point3d v) => Vec3.Normalize(new Vec3((float)v.X, (float)v.Y, (float)v.Z));

    /// <summary>La unión de tipo <paramref name="kind"/> que lleva el cuerpo de la pieza; null si no hay ninguna (o la pieza no está).</summary>
    public static SceneJoint? JointOf(PhysicsScene scene, string partId, SceneJointKind kind)
    {
        ArgumentNullException.ThrowIfNull(scene);
        return scene.BodyOf(partId) is { } body ? scene.Joints.FirstOrDefault(j => j.Kind == kind && (j.BodyA == body.Key || j.BodyB == body.Key)) : null;
    }

    /// <summary>El giro que lleva un vector unitario del eje Y a <paramref name="to"/>.</summary>
    public static Quat FromY(Vec3 to)
    {
        var y = Vec3.UnitY;
        float d = Vec3.Dot(y, to);
        if (d > 0.999999f) return Quat.Identity;
        if (d < -0.999999f) return Quat.CreateFromAxisAngle(Vec3.UnitX, MathF.PI);
        return Quat.CreateFromAxisAngle(Vec3.Normalize(Vec3.Cross(y, to)), MathF.Acos(d));
    }

    /// <summary>Un vector unitario perpendicular a <paramref name="v"/>.</summary>
    public static Vec3 Normal(Vec3 v) => Vec3.Normalize(Vec3.Cross(v, MathF.Abs(v.X) < 0.9f ? Vec3.UnitX : Vec3.UnitY));

    /// <summary>
    /// Par constante τ en una bisagra (o fuerza en una deslizadera) con su reacción en el otro cuerpo: un motor de velocidad que nunca
    /// llega a su objetivo entrega exactamente su límite. Lo usan el motor DC y el paso a paso.
    /// </summary>
    public static void Torque(PhysicsWorld world, int joint, double torque)
    {
        ArgumentNullException.ThrowIfNull(world);
        if (Math.Abs(torque) < 1e-12) world.Motor(joint, MotorMode.Off, 0);
        else world.Motor(joint, MotorMode.Velocity, Math.Sign(torque) * 1e4, Math.Abs(torque));
    }
}

/// <summary>Un cambio de un sensor fechado dentro del paso de física, que se entrega al MNA cuando su reloj llega.</summary>
public readonly record struct SensorEdge(double Time, bool Level);

/// <summary>Cola de flancos fechados: el sensor los pone al final del paso y salen, en orden, antes del paso del MNA que los contiene.</summary>
internal sealed class EdgeQueue
{
    private readonly Queue<SensorEdge> _queue = new();

    public void Add(double time, bool level) => _queue.Enqueue(new SensorEdge(time, level));

    public void Clear() => _queue.Clear();

    /// <summary>Los flancos que caen más cerca del principio que del final del paso del MNA de <paramref name="dt"/> que empieza en <paramref name="time"/>.</summary>
    public IEnumerable<SensorEdge> Due(double time, double dt)
    {
        while (_queue.Count > 0 && _queue.Peek().Time < time + dt / 2) yield return _queue.Dequeue();
    }
}
