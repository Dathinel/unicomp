// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Runtime.InteropServices;

namespace Unicomp.Core.Cad.Kernel;

/// <summary>Las funciones de unicomp_occt.dll (native\unicomp_occt\unicomp_occt.h). Todas devuelven un <see cref="KernelStatus"/>.</summary>
internal static partial class OcctNative
{
    private const string Lib = NativeLibraries.Occt;

    /// <summary>
    /// El único turno del kernel: una llamada a la vez, de cualquier hilo (el estudio de movimiento, FEA, la exportación, la
    /// regeneración de piezas y el finalizador que suelta formas). OCCT no es seguro entre hilos en todo (STEP y XCAF usan estado
    /// global): con dos a la vez, una exportación a STEP salía con «el kernel tuvo un fallo interno» (modo caos, semilla 101).
    /// El error de la DLL es por hilo, así que leerlo después, fuera del turno, sigue valiendo.
    /// </summary>
    internal static readonly Lock Gate = new();

    [LibraryImport(Lib, EntryPoint = "uo_api_version")] private static partial int ApiVersionRaw();

    internal static int ApiVersion() { lock (Gate) return ApiVersionRaw(); }
    [LibraryImport(Lib, EntryPoint = "uo_occt_version")] private static unsafe partial int OcctVersionRaw(byte* buffer, int capacity);
    internal static unsafe int OcctVersion(byte* buffer, int capacity) { lock (Gate) return OcctVersionRaw(buffer, capacity); }
    [LibraryImport(Lib, EntryPoint = "uo_last_error")] private static unsafe partial int LastErrorRaw(byte* buffer, int capacity, out int length);
    internal static unsafe int LastError(byte* buffer, int capacity, out int length) { lock (Gate) return LastErrorRaw(buffer, capacity, out length); }

    [LibraryImport(Lib, EntryPoint = "uo_shape_free")] private static partial void ShapeFreeRaw(nint shape);

    internal static void ShapeFree(nint shape) { lock (Gate) ShapeFreeRaw(shape); }
    [LibraryImport(Lib, EntryPoint = "uo_shape_copy")] private static partial int ShapeCopyRaw(Solid shape, out Solid result);
    internal static int ShapeCopy(Solid shape, out Solid result) { lock (Gate) return ShapeCopyRaw(shape, out result); }

    [LibraryImport(Lib, EntryPoint = "uo_make_box")] private static partial int MakeBoxRaw(double x, double y, double z, double dx, double dy, double dz, out Solid result);

    internal static int MakeBox(double x, double y, double z, double dx, double dy, double dz, out Solid result) { lock (Gate) return MakeBoxRaw(x, y, z, dx, dy, dz, out result); }
    [LibraryImport(Lib, EntryPoint = "uo_make_cylinder")] private static partial int MakeCylinderRaw(double px, double py, double pz, double ax, double ay, double az, double radius, double height, out Solid result);
    internal static int MakeCylinder(double px, double py, double pz, double ax, double ay, double az, double radius, double height, out Solid result) { lock (Gate) return MakeCylinderRaw(px, py, pz, ax, ay, az, radius, height, out result); }
    [LibraryImport(Lib, EntryPoint = "uo_make_sphere")] private static partial int MakeSphereRaw(double cx, double cy, double cz, double radius, out Solid result);
    internal static int MakeSphere(double cx, double cy, double cz, double radius, out Solid result) { lock (Gate) return MakeSphereRaw(cx, cy, cz, radius, out result); }
    [LibraryImport(Lib, EntryPoint = "uo_make_polygon_face")] private static partial int MakePolygonFaceRaw(ReadOnlySpan<double> xyz, int count, out Solid result);
    internal static int MakePolygonFace(ReadOnlySpan<double> xyz, int count, out Solid result) { lock (Gate) return MakePolygonFaceRaw(xyz, count, out result); }

    [LibraryImport(Lib, EntryPoint = "uo_boolean")] private static partial int BooleanRaw(int op, Solid a, Solid b, out Solid result);

    internal static int Boolean(int op, Solid a, Solid b, out Solid result) { lock (Gate) return BooleanRaw(op, a, b, out result); }
    [LibraryImport(Lib, EntryPoint = "uo_prism")] private static partial int PrismRaw(Solid profile, double dx, double dy, double dz, out Solid result);
    internal static int Prism(Solid profile, double dx, double dy, double dz, out Solid result) { lock (Gate) return PrismRaw(profile, dx, dy, dz, out result); }
    [LibraryImport(Lib, EntryPoint = "uo_revolve")] private static partial int RevolveRaw(Solid profile, double px, double py, double pz, double ax, double ay, double az, double angle, out Solid result);
    internal static int Revolve(Solid profile, double px, double py, double pz, double ax, double ay, double az, double angle, out Solid result) { lock (Gate) return RevolveRaw(profile, px, py, pz, ax, ay, az, angle, out result); }
    [LibraryImport(Lib, EntryPoint = "uo_fillet")] private static partial int FilletRaw(Solid shape, ReadOnlySpan<int> edges, int count, double radius, out Solid result);
    internal static int Fillet(Solid shape, ReadOnlySpan<int> edges, int count, double radius, out Solid result) { lock (Gate) return FilletRaw(shape, edges, count, radius, out result); }
    [LibraryImport(Lib, EntryPoint = "uo_chamfer")] private static partial int ChamferRaw(Solid shape, ReadOnlySpan<int> edges, int count, double distance, out Solid result);
    internal static int Chamfer(Solid shape, ReadOnlySpan<int> edges, int count, double distance, out Solid result) { lock (Gate) return ChamferRaw(shape, edges, count, distance, out result); }
    [LibraryImport(Lib, EntryPoint = "uo_shell")] private static partial int ShellRaw(Solid shape, ReadOnlySpan<int> faces, int count, double thickness, out Solid result);
    internal static int Shell(Solid shape, ReadOnlySpan<int> faces, int count, double thickness, out Solid result) { lock (Gate) return ShellRaw(shape, faces, count, thickness, out result); }
    [LibraryImport(Lib, EntryPoint = "uo_transform")] private static partial int TransformRaw(Solid shape, ReadOnlySpan<double> matrix12, out Solid result);
    internal static int Transform(Solid shape, ReadOnlySpan<double> matrix12, out Solid result) { lock (Gate) return TransformRaw(shape, matrix12, out result); }

    [LibraryImport(Lib, EntryPoint = "uo_count")] private static partial int CountRaw(Solid shape, int kind, out int count);

    internal static int Count(Solid shape, int kind, out int count) { lock (Gate) return CountRaw(shape, kind, out count); }
    [LibraryImport(Lib, EntryPoint = "uo_bounds")] private static partial int BoundsRaw(Solid shape, Span<double> box6);
    internal static int Bounds(Solid shape, Span<double> box6) { lock (Gate) return BoundsRaw(shape, box6); }
    [LibraryImport(Lib, EntryPoint = "uo_subshape_bounds")] private static partial int SubshapeBoundsRaw(Solid shape, int kind, int index, Span<double> box6);
    internal static int SubshapeBounds(Solid shape, int kind, int index, Span<double> box6) { lock (Gate) return SubshapeBoundsRaw(shape, kind, index, box6); }
    [LibraryImport(Lib, EntryPoint = "uo_is_valid")] private static partial int IsValidRaw(Solid shape, out int valid);
    internal static int IsValid(Solid shape, out int valid) { lock (Gate) return IsValidRaw(shape, out valid); }
    [LibraryImport(Lib, EntryPoint = "uo_mass_properties")] private static partial int MassPropertiesRaw(Solid shape, Span<double> values11);
    internal static int MassProperties(Solid shape, Span<double> values11) { lock (Gate) return MassPropertiesRaw(shape, values11); }

    [LibraryImport(Lib, EntryPoint = "uo_mesh_create")] private static partial int MeshCreateRaw(Solid shape, double linear, double angular, out nint mesh, out int vertexCount, out int triangleCount);

    internal static int MeshCreate(Solid shape, double linear, double angular, out nint mesh, out int vertexCount, out int triangleCount) { lock (Gate) return MeshCreateRaw(shape, linear, angular, out mesh, out vertexCount, out triangleCount); }
    [LibraryImport(Lib, EntryPoint = "uo_mesh_read")] private static partial int MeshReadRaw(nint mesh, Span<float> positions, Span<float> normals, Span<int> indices, Span<int> triangleFaces);
    internal static int MeshRead(nint mesh, Span<float> positions, Span<float> normals, Span<int> indices, Span<int> triangleFaces) { lock (Gate) return MeshReadRaw(mesh, positions, normals, indices, triangleFaces); }
    [LibraryImport(Lib, EntryPoint = "uo_mesh_free")] private static partial void MeshFreeRaw(nint mesh);
    internal static void MeshFree(nint mesh) { lock (Gate) MeshFreeRaw(mesh); }

    [LibraryImport(Lib, EntryPoint = "uo_step_write", StringMarshalling = StringMarshalling.Utf8)] private static partial int StepWriteRaw(Solid shape, string path, int schema);

    internal static int StepWrite(Solid shape, string path, int schema) { lock (Gate) return StepWriteRaw(shape, path, schema); }
    [LibraryImport(Lib, EntryPoint = "uo_step_read", StringMarshalling = StringMarshalling.Utf8)] private static partial int StepReadRaw(string path, out Solid result);
    internal static int StepRead(string path, out Solid result) { lock (Gate) return StepReadRaw(path, out result); }

    // API 2 (ronda C2): historial para los nombres topológicos, perfiles, consultas y caché.
    [LibraryImport(Lib, EntryPoint = "uo_history_free")] private static partial void HistoryFreeRaw(nint history);
    internal static void HistoryFree(nint history) { lock (Gate) HistoryFreeRaw(history); }
    [LibraryImport(Lib, EntryPoint = "uo_history_modified")] private static partial int HistoryModifiedRaw(KernelHistory history, Solid input, int kind, int index, Solid output, out int relation, Span<int> output_indices, int capacity, out int count);
    internal static int HistoryModified(KernelHistory history, Solid input, int kind, int index, Solid output, out int relation, Span<int> output_indices, int capacity, out int count) { lock (Gate) return HistoryModifiedRaw(history, input, kind, index, output, out relation, output_indices, capacity, out count); }
    [LibraryImport(Lib, EntryPoint = "uo_history_generated")] private static partial int HistoryGeneratedRaw(KernelHistory history, Solid input, int kind, int index, Solid output, int outKind, Span<int> output_indices, int capacity, out int count);
    internal static int HistoryGenerated(KernelHistory history, Solid input, int kind, int index, Solid output, int outKind, Span<int> output_indices, int capacity, out int count) { lock (Gate) return HistoryGeneratedRaw(history, input, kind, index, output, outKind, output_indices, capacity, out count); }
    [LibraryImport(Lib, EntryPoint = "uo_history_caps")] private static partial int HistoryCapsRaw(KernelHistory history, Solid output, int which, Span<int> output_indices, int capacity, out int count);
    internal static int HistoryCaps(KernelHistory history, Solid output, int which, Span<int> output_indices, int capacity, out int count) { lock (Gate) return HistoryCapsRaw(history, output, which, output_indices, capacity, out count); }

    [LibraryImport(Lib, EntryPoint = "uo_boolean2")] private static partial int Boolean2Raw(int op, Solid a, Solid b, out Solid result, out KernelHistory history);

    internal static int Boolean2(int op, Solid a, Solid b, out Solid result, out KernelHistory history) { lock (Gate) return Boolean2Raw(op, a, b, out result, out history); }
    [LibraryImport(Lib, EntryPoint = "uo_prism2")] private static partial int Prism2Raw(Solid profile, double dx, double dy, double dz, out Solid result, out KernelHistory history);
    internal static int Prism2(Solid profile, double dx, double dy, double dz, out Solid result, out KernelHistory history) { lock (Gate) return Prism2Raw(profile, dx, dy, dz, out result, out history); }
    [LibraryImport(Lib, EntryPoint = "uo_revolve2")] private static partial int Revolve2Raw(Solid profile, double px, double py, double pz, double ax, double ay, double az, double angle, out Solid result, out KernelHistory history);
    internal static int Revolve2(Solid profile, double px, double py, double pz, double ax, double ay, double az, double angle, out Solid result, out KernelHistory history) { lock (Gate) return Revolve2Raw(profile, px, py, pz, ax, ay, az, angle, out result, out history); }
    [LibraryImport(Lib, EntryPoint = "uo_fillet2")] private static partial int Fillet2Raw(Solid shape, ReadOnlySpan<int> edges, int count, double r1, double r2, out Solid result, out KernelHistory history);
    internal static int Fillet2(Solid shape, ReadOnlySpan<int> edges, int count, double r1, double r2, out Solid result, out KernelHistory history) { lock (Gate) return Fillet2Raw(shape, edges, count, r1, r2, out result, out history); }
    [LibraryImport(Lib, EntryPoint = "uo_chamfer2")] private static partial int Chamfer2Raw(Solid shape, ReadOnlySpan<int> edges, int count, int mode, double d1, double d2, out Solid result, out KernelHistory history);
    internal static int Chamfer2(Solid shape, ReadOnlySpan<int> edges, int count, int mode, double d1, double d2, out Solid result, out KernelHistory history) { lock (Gate) return Chamfer2Raw(shape, edges, count, mode, d1, d2, out result, out history); }
    [LibraryImport(Lib, EntryPoint = "uo_shell2")] private static partial int Shell2Raw(Solid shape, ReadOnlySpan<int> faces, int count, double thickness, ReadOnlySpan<int> faceIndex, ReadOnlySpan<double> faceThickness, int faceCount, out Solid result, out KernelHistory history);
    internal static int Shell2(Solid shape, ReadOnlySpan<int> faces, int count, double thickness, ReadOnlySpan<int> faceIndex, ReadOnlySpan<double> faceThickness, int faceCount, out Solid result, out KernelHistory history) { lock (Gate) return Shell2Raw(shape, faces, count, thickness, faceIndex, faceThickness, faceCount, out result, out history); }
    [LibraryImport(Lib, EntryPoint = "uo_draft")] private static partial int DraftRaw(Solid shape, ReadOnlySpan<int> faces, int count, double dx, double dy, double dz, double angle, double px, double py, double pz, double nx, double ny, double nz, out Solid result, out KernelHistory history);
    internal static int Draft(Solid shape, ReadOnlySpan<int> faces, int count, double dx, double dy, double dz, double angle, double px, double py, double pz, double nx, double ny, double nz, out Solid result, out KernelHistory history) { lock (Gate) return DraftRaw(shape, faces, count, dx, dy, dz, angle, px, py, pz, nx, ny, nz, out result, out history); }
    [LibraryImport(Lib, EntryPoint = "uo_mirror")] private static partial int MirrorRaw(Solid shape, double px, double py, double pz, double nx, double ny, double nz, out Solid result);
    internal static int Mirror(Solid shape, double px, double py, double pz, double nx, double ny, double nz, out Solid result) { lock (Gate) return MirrorRaw(shape, px, py, pz, nx, ny, nz, out result); }
    [LibraryImport(Lib, EntryPoint = "uo_make_profile")] private static partial int MakeProfileRaw(ReadOnlySpan<double> frame9, ReadOnlySpan<double> segments, int segmentCount, ReadOnlySpan<int> loopSizes, ReadOnlySpan<int> loopParents, int loopCount, out Solid result, Span<int> segEdges);
    internal static int MakeProfile(ReadOnlySpan<double> frame9, ReadOnlySpan<double> segments, int segmentCount, ReadOnlySpan<int> loopSizes, ReadOnlySpan<int> loopParents, int loopCount, out Solid result, Span<int> segEdges) { lock (Gate) return MakeProfileRaw(frame9, segments, segmentCount, loopSizes, loopParents, loopCount, out result, segEdges); }
    [LibraryImport(Lib, EntryPoint = "uo_compound")] private static partial int CompoundRaw(ReadOnlySpan<nint> shapes, int count, out Solid result);
    internal static int Compound(ReadOnlySpan<nint> shapes, int count, out Solid result) { lock (Gate) return CompoundRaw(shapes, count, out result); }
    [LibraryImport(Lib, EntryPoint = "uo_subshape")] private static partial int SubshapeRaw(Solid shape, int kind, int index, out Solid result);
    internal static int Subshape(Solid shape, int kind, int index, out Solid result) { lock (Gate) return SubshapeRaw(shape, kind, index, out result); }

    [LibraryImport(Lib, EntryPoint = "uo_face_info")] private static partial int FaceInfoRaw(Solid shape, int index, Span<double> values16);

    internal static int FaceInfo(Solid shape, int index, Span<double> values16) { lock (Gate) return FaceInfoRaw(shape, index, values16); }
    [LibraryImport(Lib, EntryPoint = "uo_edge_info")] private static partial int EdgeInfoRaw(Solid shape, int index, Span<double> values20);
    internal static int EdgeInfo(Solid shape, int index, Span<double> values20) { lock (Gate) return EdgeInfoRaw(shape, index, values20); }
    [LibraryImport(Lib, EntryPoint = "uo_adjacent")] private static partial int AdjacentRaw(Solid shape, int kind, int index, int otherKind, Span<int> output_indices, int capacity, out int count);
    internal static int Adjacent(Solid shape, int kind, int index, int otherKind, Span<int> output_indices, int capacity, out int count) { lock (Gate) return AdjacentRaw(shape, kind, index, otherKind, output_indices, capacity, out count); }
    [LibraryImport(Lib, EntryPoint = "uo_classify")] private static partial int ClassifyRaw(Solid shape, double x, double y, double z, out int state);
    internal static int Classify(Solid shape, double x, double y, double z, out int state) { lock (Gate) return ClassifyRaw(shape, x, y, z, out state); }
    [LibraryImport(Lib, EntryPoint = "uo_ray")] private static partial int RayRaw(Solid shape, double ox, double oy, double oz, double dx, double dy, double dz, Span<int> faces, Span<double> parameters, int capacity, out int count);
    internal static int Ray(Solid shape, double ox, double oy, double oz, double dx, double dy, double dz, Span<int> faces, Span<double> parameters, int capacity, out int count) { lock (Gate) return RayRaw(shape, ox, oy, oz, dx, dy, dz, faces, parameters, capacity, out count); }
    [LibraryImport(Lib, EntryPoint = "uo_halfspace_face")] private static partial int HalfspaceFaceRaw(Solid shape, int face, double rx, double ry, double rz, double extent, out Solid result);
    internal static int HalfspaceFace(Solid shape, int face, double rx, double ry, double rz, double extent, out Solid result) { lock (Gate) return HalfspaceFaceRaw(shape, face, rx, ry, rz, extent, out result); }
    [LibraryImport(Lib, EntryPoint = "uo_halfspace_plane")] private static partial int HalfspacePlaneRaw(double px, double py, double pz, double nx, double ny, double nz, out Solid result);
    internal static int HalfspacePlane(double px, double py, double pz, double nx, double ny, double nz, out Solid result) { lock (Gate) return HalfspacePlaneRaw(px, py, pz, nx, ny, nz, out result); }
    [LibraryImport(Lib, EntryPoint = "uo_section")] private static partial int SectionRaw(Solid shape, double px, double py, double pz, double nx, double ny, double nz, out Solid result);
    internal static int Section(Solid shape, double px, double py, double pz, double nx, double ny, double nz, out Solid result) { lock (Gate) return SectionRaw(shape, px, py, pz, nx, ny, nz, out result); }
    [LibraryImport(Lib, EntryPoint = "uo_surface_properties")] private static partial int SurfacePropertiesRaw(Solid shape, Span<double> values10);
    internal static int SurfaceProperties(Solid shape, Span<double> values10) { lock (Gate) return SurfacePropertiesRaw(shape, values10); }
    [LibraryImport(Lib, EntryPoint = "uo_distance")] private static partial int DistanceRaw(Solid a, int kindA, int indexA, Solid b, int kindB, int indexB, Span<double> values7);
    internal static int Distance(Solid a, int kindA, int indexA, Solid b, int kindB, int indexB, Span<double> values7) { lock (Gate) return DistanceRaw(a, kindA, indexA, b, kindB, indexB, values7); }

    [LibraryImport(Lib, EntryPoint = "uo_brep_save")] private static partial int BrepSaveRaw(Solid shape, out nint blob, out int size);

    internal static int BrepSave(Solid shape, out nint blob, out int size) { lock (Gate) return BrepSaveRaw(shape, out blob, out size); }
    [LibraryImport(Lib, EntryPoint = "uo_blob_read")] private static partial int BlobReadRaw(nint blob, Span<byte> buffer);
    internal static int BlobRead(nint blob, Span<byte> buffer) { lock (Gate) return BlobReadRaw(blob, buffer); }
    [LibraryImport(Lib, EntryPoint = "uo_blob_free")] private static partial void BlobFreeRaw(nint blob);
    internal static void BlobFree(nint blob) { lock (Gate) BlobFreeRaw(blob); }
    [LibraryImport(Lib, EntryPoint = "uo_brep_load")] private static partial int BrepLoadRaw(ReadOnlySpan<byte> data, int size, out Solid result);
    internal static int BrepLoad(ReadOnlySpan<byte> data, int size, out Solid result) { lock (Gate) return BrepLoadRaw(data, size, out result); }

    // API 3 (ronda C3): barrido, recubrimiento y hélice.
    [LibraryImport(Lib, EntryPoint = "uo_make_path")] private static partial int MakePathRaw(ReadOnlySpan<double> frame9, ReadOnlySpan<double> segments, int segmentCount, out Solid result, Span<int> segEdges);
    internal static int MakePath(ReadOnlySpan<double> frame9, ReadOnlySpan<double> segments, int segmentCount, out Solid result, Span<int> segEdges) { lock (Gate) return MakePathRaw(frame9, segments, segmentCount, out result, segEdges); }
    [LibraryImport(Lib, EntryPoint = "uo_make_wire")] private static partial int MakeWireRaw(Solid edges, out Solid result);
    internal static int MakeWire(Solid edges, out Solid result) { lock (Gate) return MakeWireRaw(edges, out result); }
    [LibraryImport(Lib, EntryPoint = "uo_make_vertex")] private static partial int MakeVertexRaw(double x, double y, double z, out Solid result);
    internal static int MakeVertex(double x, double y, double z, out Solid result) { lock (Gate) return MakeVertexRaw(x, y, z, out result); }
    [LibraryImport(Lib, EntryPoint = "uo_make_helix")] private static partial int MakeHelixRaw(double px, double py, double pz, double ax, double ay, double az, double sx, double sy, double sz, double pitch, double height, double taper, int left, out Solid result);
    internal static int MakeHelix(double px, double py, double pz, double ax, double ay, double az, double sx, double sy, double sz, double pitch, double height, double taper, int left, out Solid result) { lock (Gate) return MakeHelixRaw(px, py, pz, ax, ay, az, sx, sy, sz, pitch, height, taper, left, out result); }
    [LibraryImport(Lib, EntryPoint = "uo_sweep")] private static partial int SweepRaw(Solid profile, Solid path, int mode, double bx, double by, double bz, int transition, double endScale, nint guide, int contact, double twist, out Solid result, out KernelHistory history);
    internal static int Sweep(Solid profile, Solid path, int mode, double bx, double by, double bz, int transition, double endScale, nint guide, int contact, double twist, out Solid result, out KernelHistory history) { lock (Gate) return SweepRaw(profile, path, mode, bx, by, bz, transition, endScale, guide, contact, twist, out result, out history); }
    [LibraryImport(Lib, EntryPoint = "uo_loft")] private static partial int LoftRaw(ReadOnlySpan<nint> sections, int count, int ruled, out Solid result, out KernelHistory history);
    internal static int Loft(ReadOnlySpan<nint> sections, int count, int ruled, out Solid result, out KernelHistory history) { lock (Gate) return LoftRaw(sections, count, ruled, out result, out history); }
    // API 5 (ronda M3): vistas con líneas ocultas para los planos.
    [LibraryImport(Lib, EntryPoint = "uo_hlr")] private static partial int HlrRaw(Solid shape, double dx, double dy, double dz, double xx, double xy, double xz, double deflection, out nint blob, out int count);
    internal static int Hlr(Solid shape, double dx, double dy, double dz, double xx, double xy, double xz, double deflection, out nint blob, out int count) { lock (Gate) return HlrRaw(shape, dx, dy, dz, xx, xy, xz, deflection, out blob, out count); }

    // API 6 (ronda C8): STEP con ensamblaje, nombres, colores y materiales; mallas como forma.
    [LibraryImport(Lib, EntryPoint = "uo_xdoc_new")] private static partial int XdocNewRaw(out nint doc);
    internal static int XdocNew(out nint doc) { lock (Gate) return XdocNewRaw(out doc); }
    [LibraryImport(Lib, EntryPoint = "uo_xdoc_free")] private static partial void XdocFreeRaw(nint doc);
    internal static void XdocFree(nint doc) { lock (Gate) XdocFreeRaw(doc); }
    [LibraryImport(Lib, EntryPoint = "uo_xdoc_read_step", StringMarshalling = StringMarshalling.Utf8)] private static partial int XdocReadStepRaw(string path, out nint doc, out int count);
    internal static int XdocReadStep(string path, out nint doc, out int count) { lock (Gate) return XdocReadStepRaw(path, out doc, out count); }
    [LibraryImport(Lib, EntryPoint = "uo_xdoc_node")] private static partial int XdocNodeRaw(nint doc, int index, out int parent, out int prototype, out int kind, out int color, Span<double> matrix12);
    internal static int XdocNode(nint doc, int index, out int parent, out int prototype, out int kind, out int color, Span<double> matrix12) { lock (Gate) return XdocNodeRaw(doc, index, out parent, out prototype, out kind, out color, matrix12); }
    [LibraryImport(Lib, EntryPoint = "uo_xdoc_name")] private static unsafe partial int XdocNameRaw(nint doc, int index, int which, byte* buffer, int capacity, out int length);
    internal static unsafe int XdocName(nint doc, int index, int which, byte* buffer, int capacity, out int length) { lock (Gate) return XdocNameRaw(doc, index, which, buffer, capacity, out length); }
    [LibraryImport(Lib, EntryPoint = "uo_xdoc_material")] private static unsafe partial int XdocMaterialRaw(nint doc, int index, byte* buffer, int capacity, out int length, out double density);
    internal static unsafe int XdocMaterial(nint doc, int index, byte* buffer, int capacity, out int length, out double density) { lock (Gate) return XdocMaterialRaw(doc, index, buffer, capacity, out length, out density); }
    [LibraryImport(Lib, EntryPoint = "uo_xdoc_shape")] private static partial int XdocShapeRaw(nint doc, int index, out Solid result);
    internal static int XdocShape(nint doc, int index, out Solid result) { lock (Gate) return XdocShapeRaw(doc, index, out result); }
    [LibraryImport(Lib, EntryPoint = "uo_xdoc_face_colors")] private static partial int XdocFaceColorsRaw(nint doc, int index, Span<int> colors, int capacity, out int count);
    internal static int XdocFaceColors(nint doc, int index, Span<int> colors, int capacity, out int count) { lock (Gate) return XdocFaceColorsRaw(doc, index, colors, capacity, out count); }
    [LibraryImport(Lib, EntryPoint = "uo_xdoc_add", StringMarshalling = StringMarshalling.Utf8)] private static partial int XdocAddRaw(nint doc, int parent, nint shape, string name, int color, ReadOnlySpan<double> matrix12, out int index);
    internal static int XdocAdd(nint doc, int parent, nint shape, string name, int color, ReadOnlySpan<double> matrix12, out int index) { lock (Gate) return XdocAddRaw(doc, parent, shape, name, color, matrix12, out index); }
    [LibraryImport(Lib, EntryPoint = "uo_xdoc_face_color")] private static partial int XdocFaceColorRaw(nint doc, int index, int face, int color);
    internal static int XdocFaceColor(nint doc, int index, int face, int color) { lock (Gate) return XdocFaceColorRaw(doc, index, face, color); }
    [LibraryImport(Lib, EntryPoint = "uo_xdoc_set_material", StringMarshalling = StringMarshalling.Utf8)] private static partial int XdocSetMaterialRaw(nint doc, int index, string name, double density);
    internal static int XdocSetMaterial(nint doc, int index, string name, double density) { lock (Gate) return XdocSetMaterialRaw(doc, index, name, density); }
    [LibraryImport(Lib, EntryPoint = "uo_xdoc_write_step", StringMarshalling = StringMarshalling.Utf8)] private static partial int XdocWriteStepRaw(nint doc, string path, int schema);
    internal static int XdocWriteStep(nint doc, string path, int schema) { lock (Gate) return XdocWriteStepRaw(doc, path, schema); }
    [LibraryImport(Lib, EntryPoint = "uo_make_mesh_shape")] private static partial int MakeMeshShapeRaw(ReadOnlySpan<double> xyz, int vertexCount, ReadOnlySpan<int> triangles, int triangleCount, int mode, out Solid result);
    internal static int MakeMeshShape(ReadOnlySpan<double> xyz, int vertexCount, ReadOnlySpan<int> triangles, int triangleCount, int mode, out Solid result) { lock (Gate) return MakeMeshShapeRaw(xyz, vertexCount, triangles, triangleCount, mode, out result); }

    [LibraryImport(Lib, EntryPoint = "uo_debug_crash")] private static partial int DebugCrashRaw();

    internal static int DebugCrash() { lock (Gate) return DebugCrashRaw(); }
}
