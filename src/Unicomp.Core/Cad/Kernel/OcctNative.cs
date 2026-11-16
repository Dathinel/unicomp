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

    // API 2 (ronda C2): historial para los nombres topológicos, perfiles, consultas y caché.
    [LibraryImport(Lib, EntryPoint = "uo_history_free")] internal static partial void HistoryFree(nint history);
    [LibraryImport(Lib, EntryPoint = "uo_history_modified")] internal static partial int HistoryModified(KernelHistory history, Solid input, int kind, int index, Solid output, out int relation, Span<int> output_indices, int capacity, out int count);
    [LibraryImport(Lib, EntryPoint = "uo_history_generated")] internal static partial int HistoryGenerated(KernelHistory history, Solid input, int kind, int index, Solid output, int outKind, Span<int> output_indices, int capacity, out int count);
    [LibraryImport(Lib, EntryPoint = "uo_history_caps")] internal static partial int HistoryCaps(KernelHistory history, Solid output, int which, Span<int> output_indices, int capacity, out int count);

    [LibraryImport(Lib, EntryPoint = "uo_boolean2")] internal static partial int Boolean2(int op, Solid a, Solid b, out Solid result, out KernelHistory history);
    [LibraryImport(Lib, EntryPoint = "uo_prism2")] internal static partial int Prism2(Solid profile, double dx, double dy, double dz, out Solid result, out KernelHistory history);
    [LibraryImport(Lib, EntryPoint = "uo_revolve2")] internal static partial int Revolve2(Solid profile, double px, double py, double pz, double ax, double ay, double az, double angle, out Solid result, out KernelHistory history);
    [LibraryImport(Lib, EntryPoint = "uo_fillet2")] internal static partial int Fillet2(Solid shape, ReadOnlySpan<int> edges, int count, double r1, double r2, out Solid result, out KernelHistory history);
    [LibraryImport(Lib, EntryPoint = "uo_chamfer2")] internal static partial int Chamfer2(Solid shape, ReadOnlySpan<int> edges, int count, int mode, double d1, double d2, out Solid result, out KernelHistory history);
    [LibraryImport(Lib, EntryPoint = "uo_shell2")] internal static partial int Shell2(Solid shape, ReadOnlySpan<int> faces, int count, double thickness, ReadOnlySpan<int> faceIndex, ReadOnlySpan<double> faceThickness, int faceCount, out Solid result, out KernelHistory history);
    [LibraryImport(Lib, EntryPoint = "uo_draft")] internal static partial int Draft(Solid shape, ReadOnlySpan<int> faces, int count, double dx, double dy, double dz, double angle, double px, double py, double pz, double nx, double ny, double nz, out Solid result, out KernelHistory history);
    [LibraryImport(Lib, EntryPoint = "uo_mirror")] internal static partial int Mirror(Solid shape, double px, double py, double pz, double nx, double ny, double nz, out Solid result);
    [LibraryImport(Lib, EntryPoint = "uo_make_profile")] internal static partial int MakeProfile(ReadOnlySpan<double> frame9, ReadOnlySpan<double> segments, int segmentCount, ReadOnlySpan<int> loopSizes, ReadOnlySpan<int> loopParents, int loopCount, out Solid result, Span<int> segEdges);
    [LibraryImport(Lib, EntryPoint = "uo_compound")] internal static partial int Compound(ReadOnlySpan<nint> shapes, int count, out Solid result);
    [LibraryImport(Lib, EntryPoint = "uo_subshape")] internal static partial int Subshape(Solid shape, int kind, int index, out Solid result);

    [LibraryImport(Lib, EntryPoint = "uo_face_info")] internal static partial int FaceInfo(Solid shape, int index, Span<double> values16);
    [LibraryImport(Lib, EntryPoint = "uo_edge_info")] internal static partial int EdgeInfo(Solid shape, int index, Span<double> values20);
    [LibraryImport(Lib, EntryPoint = "uo_adjacent")] internal static partial int Adjacent(Solid shape, int kind, int index, int otherKind, Span<int> output_indices, int capacity, out int count);
    [LibraryImport(Lib, EntryPoint = "uo_classify")] internal static partial int Classify(Solid shape, double x, double y, double z, out int state);
    [LibraryImport(Lib, EntryPoint = "uo_ray")] internal static partial int Ray(Solid shape, double ox, double oy, double oz, double dx, double dy, double dz, Span<int> faces, Span<double> parameters, int capacity, out int count);
    [LibraryImport(Lib, EntryPoint = "uo_halfspace_face")] internal static partial int HalfspaceFace(Solid shape, int face, double rx, double ry, double rz, double extent, out Solid result);
    [LibraryImport(Lib, EntryPoint = "uo_halfspace_plane")] internal static partial int HalfspacePlane(double px, double py, double pz, double nx, double ny, double nz, out Solid result);
    [LibraryImport(Lib, EntryPoint = "uo_section")] internal static partial int Section(Solid shape, double px, double py, double pz, double nx, double ny, double nz, out Solid result);
    [LibraryImport(Lib, EntryPoint = "uo_surface_properties")] internal static partial int SurfaceProperties(Solid shape, Span<double> values10);
    [LibraryImport(Lib, EntryPoint = "uo_distance")] internal static partial int Distance(Solid a, int kindA, int indexA, Solid b, int kindB, int indexB, Span<double> values7);

    [LibraryImport(Lib, EntryPoint = "uo_brep_save")] internal static partial int BrepSave(Solid shape, out nint blob, out int size);
    [LibraryImport(Lib, EntryPoint = "uo_blob_read")] internal static partial int BlobRead(nint blob, Span<byte> buffer);
    [LibraryImport(Lib, EntryPoint = "uo_blob_free")] internal static partial void BlobFree(nint blob);
    [LibraryImport(Lib, EntryPoint = "uo_brep_load")] internal static partial int BrepLoad(ReadOnlySpan<byte> data, int size, out Solid result);

    // API 3 (ronda C3): barrido, recubrimiento y hélice.
    [LibraryImport(Lib, EntryPoint = "uo_make_path")] internal static partial int MakePath(ReadOnlySpan<double> frame9, ReadOnlySpan<double> segments, int segmentCount, out Solid result, Span<int> segEdges);
    [LibraryImport(Lib, EntryPoint = "uo_make_wire")] internal static partial int MakeWire(Solid edges, out Solid result);
    [LibraryImport(Lib, EntryPoint = "uo_make_vertex")] internal static partial int MakeVertex(double x, double y, double z, out Solid result);
    [LibraryImport(Lib, EntryPoint = "uo_make_helix")] internal static partial int MakeHelix(double px, double py, double pz, double ax, double ay, double az, double sx, double sy, double sz, double pitch, double height, double taper, int left, out Solid result);
    [LibraryImport(Lib, EntryPoint = "uo_sweep")] internal static partial int Sweep(Solid profile, Solid path, int mode, double bx, double by, double bz, int transition, double endScale, nint guide, int contact, double twist, out Solid result, out KernelHistory history);
    [LibraryImport(Lib, EntryPoint = "uo_loft")] internal static partial int Loft(ReadOnlySpan<nint> sections, int count, int ruled, out Solid result, out KernelHistory history);
    // API 5 (ronda M3): vistas con líneas ocultas para los planos.
    [LibraryImport(Lib, EntryPoint = "uo_hlr")] internal static partial int Hlr(Solid shape, double dx, double dy, double dz, double xx, double xy, double xz, double deflection, out nint blob, out int count);

    [LibraryImport(Lib, EntryPoint = "uo_debug_crash")] internal static partial int DebugCrash();
}
