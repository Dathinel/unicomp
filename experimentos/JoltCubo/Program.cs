using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace JoltCubo;

// Un cubo de 1 m cae desde 10 m sobre un plano; se compara su altura a 1 s (60 pasos de 1/60 s) con la caída analítica.
internal static unsafe class Program
{
    private const uint NonMoving = 0, Moving = 1;
    private const float Dt = 1f / 60f, Y0 = 10f, G = 9.81f;

    private static int Main()
    {
        var total = Stopwatch.StartNew();
        if (!Jolt.Init()) { Console.WriteLine("JPH_Init falló"); return 1; }
        double initMs = total.Elapsed.TotalMilliseconds; // incluye cargar joltc.dll

        nint jobs = Jolt.JobSystemThreadPoolCreate(null);
        nint pairs = Jolt.ObjectLayerPairFilterTableCreate(2);
        Jolt.ObjectLayerPairFilterTableEnableCollision(pairs, NonMoving, Moving);
        Jolt.ObjectLayerPairFilterTableEnableCollision(pairs, Moving, Moving);
        nint bp = Jolt.BroadPhaseLayerInterfaceTableCreate(2, 2);
        Jolt.MapObjectToBroadPhaseLayer(bp, NonMoving, 0);
        Jolt.MapObjectToBroadPhaseLayer(bp, Moving, 1);
        nint objVsBp = Jolt.ObjectVsBroadPhaseLayerFilterTableCreate(bp, 2, pairs, 2);

        var settings = new PhysicsSystemSettings
        {
            MaxBodies = 1024, MaxBodyPairs = 1024, MaxContactConstraints = 1024,
            BroadPhaseLayerInterface = bp, ObjectLayerPairFilter = pairs, ObjectVsBroadPhaseLayerFilter = objVsBp,
        };
        nint system = Jolt.PhysicsSystemCreate(&settings);
        nint bodies = Jolt.PhysicsSystemGetBodyInterface(system);
        Vec3 gravity;
        Jolt.PhysicsSystemGetGravity(system, &gravity);

        // Plano: caja estática con la cara de arriba en y = 0.
        var floorHalf = new Vec3(50f, 0.5f, 50f);
        var floorPos = new Vec3(0f, -0.5f, 0f);
        nint floorShape = Jolt.BoxShapeCreate(&floorHalf, 0.05f);
        nint floorSettings = Jolt.BodyCreationSettingsCreate3(floorShape, &floorPos, null, 0 /* Static */, NonMoving);
        uint floor = Jolt.CreateAndAddBody(bodies, floorSettings, 1 /* DontActivate */);
        Jolt.BodyCreationSettingsDestroy(floorSettings);

        var cubeHalf = new Vec3(0.5f, 0.5f, 0.5f);
        var cubePos = new Vec3(0f, Y0, 0f);
        nint cubeShape = Jolt.BoxShapeCreate(&cubeHalf, 0.05f);
        nint cubeSettings = Jolt.BodyCreationSettingsCreate3(cubeShape, &cubePos, null, 2 /* Dynamic */, Moving);
        Jolt.BodyCreationSettingsSetLinearDamping(cubeSettings, 0f); // de serie 0,05: frenaría la caída libre
        uint cube = Jolt.CreateAndAddBody(bodies, cubeSettings, 0 /* Activate */);
        Jolt.BodyCreationSettingsDestroy(cubeSettings);
        Jolt.PhysicsSystemOptimizeBroadPhase(system);

        var sim = Stopwatch.StartNew();
        Vec3 p;
        for (int i = 0; i < 60; i++) Check(Jolt.PhysicsSystemUpdate(system, Dt, 1, jobs));
        double stepMs = sim.Elapsed.TotalMilliseconds / 60;
        Jolt.GetPosition(bodies, cube, &p);
        float y1 = p.Y;

        // Dos segundos más: tiene que quedar apoyado (centro a 0,5 m) y dormirse.
        for (int i = 0; i < 120; i++) Check(Jolt.PhysicsSystemUpdate(system, Dt, 1, jobs));
        Jolt.GetPosition(bodies, cube, &p);
        float y3 = p.Y;
        bool asleep = !Jolt.IsActive(bodies, cube);

        double analytic = Y0 - 0.5 * G * 1.0 * 1.0;
        double euler = Y0 - G * Dt * Dt * 60 * 61 / 2; // Euler semiimplícito: v += g·dt; y += v·dt
        var c = CultureInfo.InvariantCulture;
        Console.WriteLine(string.Create(c, $"gravedad        {gravity.Y:0.000} m/s2"));
        Console.WriteLine(string.Create(c, $"y(1 s) Jolt     {y1:0.00000} m"));
        Console.WriteLine(string.Create(c, $"y(1 s) analitica {analytic:0.00000} m (error {y1 - analytic:+0.00000;-0.00000} m)"));
        Console.WriteLine(string.Create(c, $"y(1 s) Euler semiimplicito {euler:0.00000} m (error {y1 - euler:+0.00000;-0.00000} m)"));
        Console.WriteLine(string.Create(c, $"y(3 s) apoyado  {y3:0.00000} m, dormido {asleep}"));
        Console.WriteLine(string.Create(c, $"init+carga dll  {initMs:0.00} ms; paso {stepMs * 1000:0.0} us; total {total.Elapsed.TotalMilliseconds:0.00} ms"));

        Jolt.RemoveAndDestroyBody(bodies, cube);
        Jolt.RemoveAndDestroyBody(bodies, floor);
        Jolt.PhysicsSystemDestroy(system);
        Jolt.JobSystemDestroy(jobs);
        Jolt.Shutdown();

        bool ok = Math.Abs(y1 - euler) < 1e-3 && Math.Abs(y3 - 0.5f) < 0.02f && asleep;
        Console.WriteLine(ok ? "OK" : "FALLA");
        return ok ? 0 : 1;
    }

    private static void Check(int error)
    {
        if (error != 0) throw new InvalidOperationException($"JPH_PhysicsSystem_Update: {error}");
    }
}

[StructLayout(LayoutKind.Sequential)]
internal struct Vec3(float x, float y, float z)
{
    public float X = x, Y = y, Z = z;
}

[StructLayout(LayoutKind.Sequential)]
internal struct PhysicsSystemSettings
{
    public uint MaxBodies, NumBodyMutexes, MaxBodyPairs, MaxContactConstraints, Padding;
    public nint BroadPhaseLayerInterface, ObjectLayerPairFilter, ObjectVsBroadPhaseLayerFilter;
}

// Lo que se usa de joltc.h (commit 2bbcf73).
internal static unsafe partial class Jolt
{
    private const string Lib = "joltc";

    [LibraryImport(Lib, EntryPoint = "JPH_Init")][return: MarshalAs(UnmanagedType.U1)] internal static partial bool Init();
    [LibraryImport(Lib, EntryPoint = "JPH_Shutdown")] internal static partial void Shutdown();
    [LibraryImport(Lib, EntryPoint = "JPH_JobSystemThreadPool_Create")] internal static partial nint JobSystemThreadPoolCreate(void* config);
    [LibraryImport(Lib, EntryPoint = "JPH_JobSystem_Destroy")] internal static partial void JobSystemDestroy(nint jobSystem);
    [LibraryImport(Lib, EntryPoint = "JPH_ObjectLayerPairFilterTable_Create")] internal static partial nint ObjectLayerPairFilterTableCreate(uint numObjectLayers);
    [LibraryImport(Lib, EntryPoint = "JPH_ObjectLayerPairFilterTable_EnableCollision")] internal static partial void ObjectLayerPairFilterTableEnableCollision(nint filter, uint layer1, uint layer2);
    [LibraryImport(Lib, EntryPoint = "JPH_BroadPhaseLayerInterfaceTable_Create")] internal static partial nint BroadPhaseLayerInterfaceTableCreate(uint numObjectLayers, uint numBroadPhaseLayers);
    [LibraryImport(Lib, EntryPoint = "JPH_BroadPhaseLayerInterfaceTable_MapObjectToBroadPhaseLayer")] internal static partial void MapObjectToBroadPhaseLayer(nint bpInterface, uint objectLayer, byte broadPhaseLayer);
    [LibraryImport(Lib, EntryPoint = "JPH_ObjectVsBroadPhaseLayerFilterTable_Create")] internal static partial nint ObjectVsBroadPhaseLayerFilterTableCreate(nint bpInterface, uint numBroadPhaseLayers, nint pairFilter, uint numObjectLayers);
    [LibraryImport(Lib, EntryPoint = "JPH_PhysicsSystem_Create")] internal static partial nint PhysicsSystemCreate(PhysicsSystemSettings* settings);
    [LibraryImport(Lib, EntryPoint = "JPH_PhysicsSystem_Destroy")] internal static partial void PhysicsSystemDestroy(nint system);
    [LibraryImport(Lib, EntryPoint = "JPH_PhysicsSystem_GetBodyInterface")] internal static partial nint PhysicsSystemGetBodyInterface(nint system);
    [LibraryImport(Lib, EntryPoint = "JPH_PhysicsSystem_GetGravity")] internal static partial void PhysicsSystemGetGravity(nint system, Vec3* result);
    [LibraryImport(Lib, EntryPoint = "JPH_PhysicsSystem_OptimizeBroadPhase")] internal static partial void PhysicsSystemOptimizeBroadPhase(nint system);
    [LibraryImport(Lib, EntryPoint = "JPH_PhysicsSystem_Update")] internal static partial int PhysicsSystemUpdate(nint system, float deltaTime, int collisionSteps, nint jobSystem);
    [LibraryImport(Lib, EntryPoint = "JPH_BoxShape_Create")] internal static partial nint BoxShapeCreate(Vec3* halfExtent, float convexRadius);
    [LibraryImport(Lib, EntryPoint = "JPH_BodyCreationSettings_Create3")] internal static partial nint BodyCreationSettingsCreate3(nint shape, Vec3* position, void* rotation, int motionType, uint objectLayer);
    [LibraryImport(Lib, EntryPoint = "JPH_BodyCreationSettings_SetLinearDamping")] internal static partial void BodyCreationSettingsSetLinearDamping(nint settings, float value);
    [LibraryImport(Lib, EntryPoint = "JPH_BodyCreationSettings_Destroy")] internal static partial void BodyCreationSettingsDestroy(nint settings);
    [LibraryImport(Lib, EntryPoint = "JPH_BodyInterface_CreateAndAddBody")] internal static partial uint CreateAndAddBody(nint bodyInterface, nint settings, int activation);
    [LibraryImport(Lib, EntryPoint = "JPH_BodyInterface_RemoveAndDestroyBody")] internal static partial void RemoveAndDestroyBody(nint bodyInterface, uint bodyId);
    [LibraryImport(Lib, EntryPoint = "JPH_BodyInterface_GetPosition")] internal static partial void GetPosition(nint bodyInterface, uint bodyId, Vec3* result);
    [LibraryImport(Lib, EntryPoint = "JPH_BodyInterface_IsActive")][return: MarshalAs(UnmanagedType.U1)] internal static partial bool IsActive(nint bodyInterface, uint bodyId);
}
