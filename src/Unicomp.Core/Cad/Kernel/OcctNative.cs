using System.Runtime.InteropServices;

namespace Unicomp.Core.Cad.Kernel;

/// <summary>Las funciones de unicomp_occt.dll (native\unicomp_occt\unicomp_occt.h). Todas devuelven un <see cref="KernelStatus"/>.</summary>
internal static partial class OcctNative
{
    private const string Lib = NativeLibraries.Occt;

    [LibraryImport(Lib, EntryPoint = "uo_api_version")] internal static partial int ApiVersion();
    [LibraryImport(Lib, EntryPoint = "uo_occt_version")] internal static unsafe partial int OcctVersion(byte* buffer, int capacity);
    [LibraryImport(Lib, EntryPoint = "uo_last_error")] internal static unsafe partial int LastError(byte* buffer, int capacity, out int length);

    [LibraryImport(Lib, EntryPoint = "uo_shape_free")] internal static partial void ShapeFree(nint shape);
    [LibraryImport(Lib, EntryPoint = "uo_shape_copy")] internal static partial int ShapeCopy(Solid shape, out Solid result);

    [LibraryImport(Lib, EntryPoint = "uo_make_box")] internal static partial int MakeBox(double x, double y, double z, double dx, double dy, double dz, out Solid result);
    [LibraryImport(Lib, EntryPoint = "uo_make_cylinder")] internal static partial int MakeCylinder(double px, double py, double pz, double ax, double ay, double az, double radius, double height, out Solid result);
    [LibraryImport(Lib, EntryPoint = "uo_make_sphere")] internal static partial int MakeSphere(double cx, double cy, double cz, double radius, out Solid result);
    [LibraryImport(Lib, EntryPoint = "uo_make_polygon_face")] internal static partial int MakePolygonFace(ReadOnlySpan<double> xyz, int count, out Solid result);

    [LibraryImport(Lib, EntryPoint = "uo_boolean")] internal static partial int Boolean(int op, Solid a, Solid b, out Solid result);
    [LibraryImport(Lib, EntryPoint = "uo_prism")] internal static partial int Prism(Solid profile, double dx, double dy, double dz, out Solid result);
    [LibraryImport(Lib, EntryPoint = "uo_revolve")] internal static partial int Revolve(Solid profile, double px, double py, double pz, double ax, double ay, double az, double angle, out Solid result);
    [LibraryImport(Lib, EntryPoint = "uo_fillet")] internal static partial int Fillet(Solid shape, ReadOnlySpan<int> edges, int count, double radius, out Solid result);
    [LibraryImport(Lib, EntryPoint = "uo_chamfer")] internal static partial int Chamfer(Solid shape, ReadOnlySpan<int> edges, int count, double distance, out Solid result);
    [LibraryImport(Lib, EntryPoint = "uo_shell")] internal static partial int Shell(Solid shape, ReadOnlySpan<int> faces, int count, double thickness, out Solid result);
    [LibraryImport(Lib, EntryPoint = "uo_transform")] internal static partial int Transform(Solid shape, ReadOnlySpan<double> matrix12, out Solid result);

    [LibraryImport(Lib, EntryPoint = "uo_count")] internal static partial int Count(Solid shape, int kind, out int count);
    [LibraryImport(Lib, EntryPoint = "uo_bounds")] internal static partial int Bounds(Solid shape, Span<double> box6);
    [LibraryImport(Lib, EntryPoint = "uo_subshape_bounds")] internal static partial int SubshapeBounds(Solid shape, int kind, int index, Span<double> box6);
    [LibraryImport(Lib, EntryPoint = "uo_is_valid")] internal static partial int IsValid(Solid shape, out int valid);
    [LibraryImport(Lib, EntryPoint = "uo_mass_properties")] internal static partial int MassProperties(Solid shape, Span<double> values11);

    [LibraryImport(Lib, EntryPoint = "uo_mesh_create")] internal static partial int MeshCreate(Solid shape, double linear, double angular, out nint mesh, out int vertexCount, out int triangleCount);
    [LibraryImport(Lib, EntryPoint = "uo_mesh_read")] internal static partial int MeshRead(nint mesh, Span<float> positions, Span<float> normals, Span<int> indices, Span<int> triangleFaces);
    [LibraryImport(Lib, EntryPoint = "uo_mesh_free")] internal static partial void MeshFree(nint mesh);

    [LibraryImport(Lib, EntryPoint = "uo_step_write", StringMarshalling = StringMarshalling.Utf8)] internal static partial int StepWrite(Solid shape, string path, int schema);
    [LibraryImport(Lib, EntryPoint = "uo_step_read", StringMarshalling = StringMarshalling.Utf8)] internal static partial int StepRead(string path, out Solid result);

    [LibraryImport(Lib, EntryPoint = "uo_debug_crash")] internal static partial int DebugCrash();
}
