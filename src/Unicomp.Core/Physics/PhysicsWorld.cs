// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text;
using Unicomp.Core.Cad.Kernel;
using Quat = System.Numerics.Quaternion;
using Vec3 = System.Numerics.Vector3;

namespace Unicomp.Core.Physics;

public enum BodyMotion { Static, Kinematic, Dynamic }

public enum MotorMode { Off, Velocity, Position }

/// <summary>Un fallo de unicomp_jolt.dll, con su mensaje en español.</summary>
public sealed class PhysicsException(string message) : Exception(message);

/// <summary>Posición (m) y giro de un cuerpo.</summary>
public readonly record struct BodyPose(Vec3 Position, Quat Rotation);

/// <summary>
/// Un cuerpo nuevo (SI). Mass &gt; 0 la fija (si no, 1000 kg/m³ sobre la forma); CenterOfMass e Inertia (xx, yy, zz, xy, xz, yz en el
/// centro de masa, marco del cuerpo) la completan; Material es el índice en la tabla de pares; Ccd, barrido lineal contra el túnel.
/// </summary>
public sealed record BodySpec(int Shape, BodyMotion Motion, Vec3 Position, Quat Rotation)
{
    public double Mass { get; init; }
    public Vec3? CenterOfMass { get; init; }
    public double[]? Inertia { get; init; }
    public double Friction { get; init; } = 0.5;
    public double Restitution { get; init; }
    public int Material { get; init; } = -1;
    public bool Ccd { get; init; }
    public double LinearDamping { get; init; } = 0.05;
    public double AngularDamping { get; init; } = 0.05;
}

/// <summary>Lo que hizo una unión en el último subpaso: impulsos de posición (N·s), de giro (N·m·s) y del motor.</summary>
public readonly record struct JointImpulse(double Linear, double Angular, double Motor);

/// <summary>
/// Un mundo de Jolt (unicomp_jolt.dll) en unidades del SI. Se usa desde un solo hilo (el del mundo, diseno-micros-fisica.md §8.1);
/// su JobSystem reparte el paso entre <c>threads</c> hilos. Formas, cuerpos, uniones y arrastres son índices desde 0.
/// </summary>
public sealed unsafe class PhysicsWorld : IDisposable
{
    private nint _world;

    private PhysicsWorld(nint world) => _world = world;

    /// <summary>Por qué no se puede crear un mundo (falta la DLL o no es la versión de la API); null si se puede.</summary>
    public static string? Missing => Load.Value;

    private static readonly Lazy<string?> Load = new(() =>
    {
        if (NativeLibraries.Ensure(NativeLibraries.Jolt) is { } error) return error;
        int version = JoltNative.ApiVersion();
        return version == ApiVersion ? null : $"unicomp_jolt.dll tiene la API {version} y Unicomp espera la {ApiVersion}: vuelva a correr build\\compilar-jolt.ps1.";
    });

    public const int ApiVersion = 2;

    public static string JoltVersion()
    {
        if (Missing is { } m) throw new PhysicsException(m);
        byte* buffer = stackalloc byte[32];
        Check(JoltNative.JoltVersion(buffer, 32));
        return Encoding.UTF8.GetString(buffer, new ReadOnlySpan<byte>(buffer, 32).IndexOf((byte)0));
    }

    /// <summary>Un mundo nuevo con gravedad −9,81 m/s² en y; null y el motivo si la DLL no está.</summary>
    public static PhysicsWorld? TryCreate(int maxBodies, int threads, out string? reason)
    {
        reason = Missing;
        if (reason is not null) return null;
        Check(JoltNative.WorldCreate(maxBodies, threads, out nint world));
        return new PhysicsWorld(world);
    }

    public static PhysicsWorld Create(int maxBodies = 1024, int threads = 2) =>
        TryCreate(maxBodies, threads, out string? reason) ?? throw new PhysicsException(reason!);

    private nint W => _world != 0 ? _world : throw new ObjectDisposedException(nameof(PhysicsWorld));

    public int BodyCount { get; private set; }

    public void Dispose()
    {
        if (_world == 0) return;
        JoltNative.WorldFree(_world);
        _world = 0;
    }

    internal static void Check(int status)
    {
        if (status == 0) return;
        byte* buffer = stackalloc byte[1024];
        JoltNative.LastError(buffer, 1024, out int length);
        string text = length is > 0 and < 1024 ? Encoding.UTF8.GetString(buffer, length) : $"error {status}";
        throw new PhysicsException($"Física: {text}");
    }

    public void SetGravity(Vec3 g) => Check(JoltNative.WorldSetGravity(W, g.X, g.Y, g.Z));

    public void SetPair(int materialA, int materialB, double friction, double restitution) =>
        Check(JoltNative.WorldSetPair(W, materialA, materialB, (float)friction, (float)restitution));

    /// <summary>Un paso de <paramref name="dt"/> segundos en <paramref name="collisionSteps"/> subpasos.</summary>
    public void Step(double dt, int collisionSteps = 2) => Check(JoltNative.WorldStep(W, (float)dt, collisionSteps));

    /// <summary>Las poses de todos los cuerpos, 7 floats cada una (posición y cuaternión x, y, z, w).</summary>
    public void ReadPoses(Span<float> poses)
    {
        if (poses.Length < BodyCount * 7) throw new ArgumentException("Hacen falta 7 floats por cuerpo.", nameof(poses));
        // Sin cuerpos no hay nada que leer: un arreglo vacío llegaría como puntero nulo y Jolt lo rechaza.
        if (BodyCount == 0) return;
        fixed (float* p = poses) Check(JoltNative.WorldReadPoses(W, p, BodyCount));
    }

    public void IgnorePair(int a, int b) => Check(JoltNative.WorldIgnorePair(W, a, b));

    public int Box(Vec3 half, double convexRadius = 0)
    {
        Check(JoltNative.ShapeBox(W, half.X, half.Y, half.Z, (float)convexRadius, out int s));
        return s;
    }

    public int Sphere(double radius)
    {
        Check(JoltNative.ShapeSphere(W, (float)radius, out int s));
        return s;
    }

    public int Cylinder(double halfHeight, double radius, double convexRadius = 0)
    {
        Check(JoltNative.ShapeCylinder(W, (float)halfHeight, (float)radius, (float)convexRadius, out int s));
        return s;
    }

    public int Convex(ReadOnlySpan<Vec3> points, double convexRadius = 0)
    {
        int s;
        fixed (Vec3* p = points)
            Check(JoltNative.ShapeConvex(W, (float*)p, points.Length, (float)convexRadius, out s));
        return s;
    }

    public int Mesh(ReadOnlySpan<Vec3> vertices, ReadOnlySpan<int> triangles)
    {
        int s;
        fixed (Vec3* v = vertices)
        fixed (int* t = triangles)
            Check(JoltNative.ShapeMesh(W, (float*)v, vertices.Length, t, triangles.Length / 3, out s));
        return s;
    }

    /// <summary>Un compuesto de <paramref name="shapes"/>, cada una en su posición y giro dentro del compuesto.</summary>
    public int Compound(ReadOnlySpan<int> shapes, ReadOnlySpan<Vec3> positions, ReadOnlySpan<Quat> rotations)
    {
        if (positions.Length != shapes.Length || rotations.Length != shapes.Length) throw new ArgumentException("Una posición y un giro por forma.");
        int s;
        fixed (int* sh = shapes)
        fixed (Vec3* p = positions)
        fixed (Quat* r = rotations)
            Check(JoltNative.ShapeCompound(W, sh, (float*)p, (float*)r, shapes.Length, out s));
        return s;
    }

    /// <summary>Volumen (m³) y centro de masa de una forma, en su marco.</summary>
    public (double Volume, Vec3 Center) ShapeInfo(int shape)
    {
        Vec3 c;
        Check(JoltNative.ShapeInfo(W, shape, out float volume, (float*)&c));
        return (volume, c);
    }

    public int AddBody(BodySpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        var d = new JoltBodyDesc
        {
            Shape = spec.Shape,
            Motion = (int)spec.Motion,
            Mass = (float)spec.Mass,
            HasCom = spec.CenterOfMass is null ? 0 : 1,
            HasInertia = spec.Inertia is null ? 0 : 1,
            Friction = (float)spec.Friction,
            Restitution = (float)spec.Restitution,
            Material = spec.Material,
            Ccd = spec.Ccd ? 1 : 0,
            LinearDamping = (float)spec.LinearDamping,
            AngularDamping = (float)spec.AngularDamping,
        };
        Put(d.Position, spec.Position);
        Put4(d.Rotation, spec.Rotation);
        if (spec.CenterOfMass is { } com) Put(d.Com, com);
        if (spec.Inertia is { } inertia)
        {
            if (inertia.Length != 6) throw new ArgumentException("La inercia va en 6 números: xx, yy, zz, xy, xz, yz.", nameof(spec));
            for (int i = 0; i < 6; i++) d.Inertia[i] = (float)inertia[i];
        }
        Check(JoltNative.BodyAdd(W, &d, out int body));
        BodyCount = body + 1;
        return body;
    }

    private static void Put(float* to, Vec3 v) => (to[0], to[1], to[2]) = (v.X, v.Y, v.Z);

    private static void Put4(float* to, Quat q) => (to[0], to[1], to[2], to[3]) = (q.X, q.Y, q.Z, q.W);

    public BodyPose Pose(int body)
    {
        Vec3 p;
        Quat q;
        Check(JoltNative.BodyPose(W, body, (float*)&p, (float*)&q));
        return new BodyPose(p, q);
    }

    public void SetPose(int body, BodyPose pose)
    {
        var (p, q) = (pose.Position, pose.Rotation);
        Check(JoltNative.BodySetPose(W, body, (float*)&p, (float*)&q));
    }

    public (Vec3 Linear, Vec3 Angular) Velocity(int body)
    {
        Vec3 l, a;
        Check(JoltNative.BodyVelocity(W, body, (float*)&l, (float*)&a));
        return (l, a);
    }

    public void SetVelocity(int body, Vec3 linear, Vec3 angular) => Check(JoltNative.BodySetVelocity(W, body, (float*)&linear, (float*)&angular));

    /// <summary>Centro de masa en el mundo, masa (kg; 0 en uno fijo) y si duerme.</summary>
    public (Vec3 Center, double Mass, bool Sleeping) Mass(int body)
    {
        Vec3 c;
        Check(JoltNative.BodyMass(W, body, (float*)&c, out float mass, out int sleeping));
        return (c, mass, sleeping != 0);
    }

    /// <summary>Fuerza (N) para el próximo paso, en <paramref name="point"/> (mundo) o en el centro de masa.</summary>
    public void AddForce(int body, Vec3 force, Vec3? point = null)
    {
        if (point is { } p) Check(JoltNative.BodyAddForce(W, body, (float*)&force, (float*)&p));
        else Check(JoltNative.BodyAddForce(W, body, (float*)&force, null));
    }

    public void AddTorque(int body, Vec3 torque) => Check(JoltNative.BodyAddTorque(W, body, (float*)&torque));

    public void AddImpulse(int body, Vec3 impulse, Vec3? point = null)
    {
        if (point is { } p) Check(JoltNative.BodyAddImpulse(W, body, (float*)&impulse, (float*)&p));
        else Check(JoltNative.BodyAddImpulse(W, body, (float*)&impulse, null));
    }

    public void MoveKinematic(int body, BodyPose target, double dt)
    {
        var (p, q) = (target.Position, target.Rotation);
        Check(JoltNative.BodyMoveKinematic(W, body, (float*)&p, (float*)&q, (float)dt));
    }

    public void SetCcd(int body, bool ccd) => Check(JoltNative.BodySetCcd(W, body, ccd ? 1 : 0));

    /// <summary>Banda transportadora: lo que toca el cuerpo ve su superficie a <paramref name="velocity"/> (m/s, marco del cuerpo); cero la quita.</summary>
    public void SetSurfaceVelocity(int body, Vec3 velocity)
    {
        // La DLL no la valida: un NaN dentro del ContactListener envenena el paso entero.
        if (!float.IsFinite(velocity.X) || !float.IsFinite(velocity.Y) || !float.IsFinite(velocity.Z)) throw new ArgumentException("Velocidad de superficie no finita.", nameof(velocity));
        Check(JoltNative.BodySetSurfaceVelocity(W, body, (float*)&velocity));
    }

    /// <summary>Unión fija entre a y b (−1: el mundo) tal como están.</summary>
    public int Fixed(int a, int b)
    {
        Check(JoltNative.JointFixed(W, a, b, out int j));
        return j;
    }

    /// <summary>Bisagra por <paramref name="point"/> con su eje; normal ⟂ eje marca el 0; min &lt; max (rad) la limita.</summary>
    public int Hinge(int a, int b, Vec3 point, Vec3 axis, Vec3 normal, double min = 0, double max = 0, double friction = 0)
    {
        Check(JoltNative.JointHinge(W, a, b, (float*)&point, (float*)&axis, (float*)&normal, (float)min, (float)max, (float)friction, out int j));
        return j;
    }

    public int Slider(int a, int b, Vec3 point, Vec3 axis, Vec3 normal, double min = 0, double max = 0, double friction = 0)
    {
        Check(JoltNative.JointSlider(W, a, b, (float*)&point, (float*)&axis, (float*)&normal, (float)min, (float)max, (float)friction, out int j));
        return j;
    }

    /// <summary>
    /// Seis grados en el marco (point, axisX, axisY): por grado (tx, ty, tz, rx, ry, rz) min &gt; max lo fija, ±∞ lo libera y un
    /// intervalo lo limita.
    /// </summary>
    public int SixDof(int a, int b, Vec3 point, Vec3 axisX, Vec3 axisY, ReadOnlySpan<double> min, ReadOnlySpan<double> max)
    {
        if (min.Length != 6 || max.Length != 6) throw new ArgumentException("Seis límites por lado.");
        float* lo = stackalloc float[6];
        float* hi = stackalloc float[6];
        for (int i = 0; i < 6; i++) (lo[i], hi[i]) = ((float)min[i], (float)max[i]);
        Check(JoltNative.JointSixDof(W, a, b, (float*)&point, (float*)&axisX, (float*)&axisY, lo, hi, out int j));
        return j;
    }

    /// <summary>Engranaje: giro de a = −ratio · giro de b, corregido con las bisagras de cada rueda si se dan.</summary>
    public int Gear(int a, int b, Vec3 axisA, Vec3 axisB, double ratio, int hingeA = -1, int hingeB = -1)
    {
        Check(JoltNative.JointGear(W, a, b, (float*)&axisA, (float*)&axisB, (float)ratio, hingeA, hingeB, out int j));
        return j;
    }

    /// <summary>Piñón y cremallera: giro del piñón = ratio (rad/m) · avance de la cremallera.</summary>
    public int RackPinion(int pinion, int rack, Vec3 hingeAxis, Vec3 sliderAxis, double ratio, int hinge = -1, int slider = -1)
    {
        Check(JoltNative.JointRackPinion(W, pinion, rack, (float*)&hingeAxis, (float*)&sliderAxis, (float)ratio, hinge, slider, out int j));
        return j;
    }

    public int Distance(int a, int b, Vec3 pointA, Vec3 pointB, double min = -1, double max = -1, double frequency = 0, double damping = 0)
    {
        Check(JoltNative.JointDistance(W, a, b, (float*)&pointA, (float*)&pointB, (float)min, (float)max, (float)frequency, (float)damping, out int j));
        return j;
    }

    /// <summary>Motor de una bisagra (par, N·m) o deslizadera (fuerza, N); de posición con un resorte de frequency Hz.</summary>
    public void Motor(int joint, MotorMode mode, double target, double limit = double.PositiveInfinity, double frequency = 20, double damping = 1) =>
        Check(JoltNative.JointMotor(W, joint, (int)mode, (float)target, (float)limit, (float)frequency, (float)damping));

    /// <summary>Ángulo de una bisagra (rad) o posición de una deslizadera (m).</summary>
    public double JointValue(int joint)
    {
        Check(JoltNative.JointValue(W, joint, out float v));
        return v;
    }

    public JointImpulse Impulse(int joint)
    {
        Check(JoltNative.JointImpulse(W, joint, out float l, out float a, out float m));
        return new JointImpulse(l, a, m);
    }

    public void EnableJoint(int joint, bool enabled) => Check(JoltNative.JointEnable(W, joint, enabled ? 1 : 0));

    /// <summary>Empieza a arrastrar <paramref name="body"/> por <paramref name="point"/> (mundo) con un resorte de frequency Hz.</summary>
    public int BeginDrag(int body, Vec3 point, double frequency = 5, double damping = 1)
    {
        Check(JoltNative.DragBegin(W, body, (float*)&point, (float)frequency, (float)damping, out int d));
        return d;
    }

    public void MoveDrag(int drag, Vec3 target, double dt) => Check(JoltNative.DragMove(W, drag, (float*)&target, (float)dt));

    public void EndDrag(int drag) => Check(JoltNative.DragEnd(W, drag));

    /// <summary>El primer cuerpo que corta el rayo (origen y dirección con su largo), o null.</summary>
    public (int Body, double Fraction, Vec3 Normal)? Raycast(Vec3 origin, Vec3 direction)
    {
        Vec3 n;
        Check(JoltNative.Raycast(W, (float*)&origin, (float*)&direction, out int body, out float fraction, (float*)&n));
        return body < 0 ? null : (body, fraction, n);
    }
}
