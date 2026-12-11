// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Runtime.InteropServices;
using Unicomp.Core.Cad.Kernel;

namespace Unicomp.Core.Physics;

/// <summary>Cuerpo nuevo para <c>uj_body_add</c>, con la misma disposición que <c>uj_body_desc</c> (native\unicomp_jolt\unicomp_jolt.h).</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct JoltBodyDesc
{
    public int Shape;
    public int Motion;
    public fixed float Position[3];
    public fixed float Rotation[4];
    public float Mass;
    public int HasCom;
    public fixed float Com[3];
    public int HasInertia;
    public fixed float Inertia[6];
    public float Friction;
    public float Restitution;
    public int Material;
    public int Ccd;
    public float LinearDamping;
    public float AngularDamping;
}

/// <summary>Las funciones de unicomp_jolt.dll. Todas (salvo las de información y liberar) devuelven un código UJ_* (0 = bien).</summary>
internal static unsafe partial class JoltNative
{
    private const string Lib = NativeLibraries.Jolt;

    [LibraryImport(Lib, EntryPoint = "uj_api_version")] internal static partial int ApiVersion();
    [LibraryImport(Lib, EntryPoint = "uj_jolt_version")] internal static partial int JoltVersion(byte* buffer, int capacity);
    [LibraryImport(Lib, EntryPoint = "uj_last_error")] internal static partial int LastError(byte* buffer, int capacity, out int length);

    [LibraryImport(Lib, EntryPoint = "uj_world_create")] internal static partial int WorldCreate(int maxBodies, int threads, out nint world);
    [LibraryImport(Lib, EntryPoint = "uj_world_free")] internal static partial void WorldFree(nint world);
    [LibraryImport(Lib, EntryPoint = "uj_world_set_gravity")] internal static partial int WorldSetGravity(nint world, float x, float y, float z);
    [LibraryImport(Lib, EntryPoint = "uj_world_set_pair")] internal static partial int WorldSetPair(nint world, int a, int b, float friction, float restitution);
    [LibraryImport(Lib, EntryPoint = "uj_world_step")] internal static partial int WorldStep(nint world, float dt, int collisionSteps);
    [LibraryImport(Lib, EntryPoint = "uj_world_read_poses")] internal static partial int WorldReadPoses(nint world, float* poses, int count);
    [LibraryImport(Lib, EntryPoint = "uj_world_ignore_pair")] internal static partial int WorldIgnorePair(nint world, int a, int b);

    [LibraryImport(Lib, EntryPoint = "uj_shape_box")] internal static partial int ShapeBox(nint world, float hx, float hy, float hz, float convexRadius, out int shape);
    [LibraryImport(Lib, EntryPoint = "uj_shape_sphere")] internal static partial int ShapeSphere(nint world, float radius, out int shape);
    [LibraryImport(Lib, EntryPoint = "uj_shape_cylinder")] internal static partial int ShapeCylinder(nint world, float halfHeight, float radius, float convexRadius, out int shape);
    [LibraryImport(Lib, EntryPoint = "uj_shape_convex")] internal static partial int ShapeConvex(nint world, float* xyz, int count, float convexRadius, out int shape);
    [LibraryImport(Lib, EntryPoint = "uj_shape_mesh")] internal static partial int ShapeMesh(nint world, float* xyz, int vertexCount, int* tri, int triangleCount, out int shape);
    [LibraryImport(Lib, EntryPoint = "uj_shape_compound")] internal static partial int ShapeCompound(nint world, int* shapes, float* positions, float* rotations, int count, out int shape);
    [LibraryImport(Lib, EntryPoint = "uj_shape_info")] internal static partial int ShapeInfo(nint world, int shape, out float volume, float* com);

    [LibraryImport(Lib, EntryPoint = "uj_body_add")] internal static partial int BodyAdd(nint world, JoltBodyDesc* desc, out int body);
    [LibraryImport(Lib, EntryPoint = "uj_body_pose")] internal static partial int BodyPose(nint world, int body, float* position, float* rotation);
    [LibraryImport(Lib, EntryPoint = "uj_body_set_pose")] internal static partial int BodySetPose(nint world, int body, float* position, float* rotation);
    [LibraryImport(Lib, EntryPoint = "uj_body_velocity")] internal static partial int BodyVelocity(nint world, int body, float* linear, float* angular);
    [LibraryImport(Lib, EntryPoint = "uj_body_set_velocity")] internal static partial int BodySetVelocity(nint world, int body, float* linear, float* angular);
    [LibraryImport(Lib, EntryPoint = "uj_body_mass")] internal static partial int BodyMass(nint world, int body, float* com, out float mass, out int sleeping);
    [LibraryImport(Lib, EntryPoint = "uj_body_add_force")] internal static partial int BodyAddForce(nint world, int body, float* force, float* point);
    [LibraryImport(Lib, EntryPoint = "uj_body_add_torque")] internal static partial int BodyAddTorque(nint world, int body, float* torque);
    [LibraryImport(Lib, EntryPoint = "uj_body_add_impulse")] internal static partial int BodyAddImpulse(nint world, int body, float* impulse, float* point);
    [LibraryImport(Lib, EntryPoint = "uj_body_move_kinematic")] internal static partial int BodyMoveKinematic(nint world, int body, float* position, float* rotation, float dt);
    [LibraryImport(Lib, EntryPoint = "uj_body_set_ccd")] internal static partial int BodySetCcd(nint world, int body, int ccd);
    [LibraryImport(Lib, EntryPoint = "uj_body_set_surface_velocity")] internal static partial int BodySetSurfaceVelocity(nint world, int body, float* velocity);

    [LibraryImport(Lib, EntryPoint = "uj_joint_fixed")] internal static partial int JointFixed(nint world, int a, int b, out int joint);
    [LibraryImport(Lib, EntryPoint = "uj_joint_hinge")] internal static partial int JointHinge(nint world, int a, int b, float* point, float* axis, float* normal, float min, float max, float friction, out int joint);
    [LibraryImport(Lib, EntryPoint = "uj_joint_slider")] internal static partial int JointSlider(nint world, int a, int b, float* point, float* axis, float* normal, float min, float max, float friction, out int joint);
    [LibraryImport(Lib, EntryPoint = "uj_joint_six_dof")] internal static partial int JointSixDof(nint world, int a, int b, float* point, float* axisX, float* axisY, float* limitMin, float* limitMax, out int joint);
    [LibraryImport(Lib, EntryPoint = "uj_joint_gear")] internal static partial int JointGear(nint world, int a, int b, float* axisA, float* axisB, float ratio, int hingeA, int hingeB, out int joint);
    [LibraryImport(Lib, EntryPoint = "uj_joint_rack_pinion")] internal static partial int JointRackPinion(nint world, int pinion, int rack, float* hingeAxis, float* sliderAxis, float ratio, int hinge, int slider, out int joint);
    [LibraryImport(Lib, EntryPoint = "uj_joint_distance")] internal static partial int JointDistance(nint world, int a, int b, float* pointA, float* pointB, float min, float max, float frequency, float damping, out int joint);
    [LibraryImport(Lib, EntryPoint = "uj_joint_motor")] internal static partial int JointMotor(nint world, int joint, int state, float target, float limit, float frequency, float damping);
    [LibraryImport(Lib, EntryPoint = "uj_joint_value")] internal static partial int JointValue(nint world, int joint, out float value);
    [LibraryImport(Lib, EntryPoint = "uj_joint_impulse")] internal static partial int JointImpulse(nint world, int joint, out float linear, out float angular, out float motor);
    [LibraryImport(Lib, EntryPoint = "uj_joint_enable")] internal static partial int JointEnable(nint world, int joint, int enabled);

    [LibraryImport(Lib, EntryPoint = "uj_drag_begin")] internal static partial int DragBegin(nint world, int body, float* point, float frequency, float damping, out int drag);
    [LibraryImport(Lib, EntryPoint = "uj_drag_move")] internal static partial int DragMove(nint world, int drag, float* target, float dt);
    [LibraryImport(Lib, EntryPoint = "uj_drag_end")] internal static partial int DragEnd(nint world, int drag);

    [LibraryImport(Lib, EntryPoint = "uj_raycast")] internal static partial int Raycast(nint world, float* origin, float* direction, out int body, out float fraction, float* normal);
}
