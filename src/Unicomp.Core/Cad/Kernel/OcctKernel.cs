// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text;

namespace Unicomp.Core.Cad.Kernel;

/// <summary><see cref="ISolidKernel"/> sobre Open CASCADE, por unicomp_occt.dll (diseno-cad.md §2.3). Sin estado: se puede usar desde varios hilos.</summary>
public sealed class OcctKernel : ISolidKernel
{
    /// <summary>La versión de native\unicomp_occt\unicomp_occt.h con la que casa este código.</summary>
    internal const int ExpectedApiVersion = 6;

    private OcctKernel(string version) => Version = version;

    public string Version { get; }

    /// <summary>Carga la DLL y comprueba su versión. Devuelve null y el motivo en español si el kernel no está disponible.</summary>
    public static OcctKernel? TryCreate(out string? reason)
    {
        reason = NativeLibraries.Ensure(NativeLibraries.Occt);
        if (reason is not null) return null;
        try
        {
            int api = OcctNative.ApiVersion();
            if (api != ExpectedApiVersion)
            {
                reason = $"unicomp_occt.dll tiene la API {api} y la app espera la {ExpectedApiVersion}: vuelve a correr build\\compilar-occt.ps1.";
                return null;
            }
            return new OcctKernel("OCCT " + ReadVersion());
        }
        catch (EntryPointNotFoundException e)
        {
            reason = "unicomp_occt.dll es de otra versión: " + e.Message;
            return null;
        }
    }

    /// <summary>Lo mismo que <see cref="TryCreate"/>, pero lanza <see cref="KernelException"/> si no está.</summary>
    public static OcctKernel Create() =>
        TryCreate(out string? reason) ?? throw new KernelException(KernelStatus.NotAvailable, reason ?? "El kernel no está disponible.", "");

    /// <summary>Tiempo de la primera carga de unicomp_occt.dll y sus TK*.dll, o null si aún no se cargó.</summary>
    public static TimeSpan? LoadTime => NativeLibraries.LoadTimes.TryGetValue(NativeLibraries.Occt, out TimeSpan t) ? t : null;

    private static unsafe string ReadVersion()
    {
        byte* buffer = stackalloc byte[64];
        return OcctNative.OcctVersion(buffer, 64) == 0 ? System.Runtime.InteropServices.Marshal.PtrToStringUTF8((nint)buffer) ?? "?" : "?";
    }

    public Solid Box(Point3d origin, double dx, double dy, double dz) =>
        Result(OcctNative.MakeBox(origin.X, origin.Y, origin.Z, dx, dy, dz, out Solid s), s, "No se pudo crear la caja");

    public Solid Cylinder(Point3d basePoint, Point3d axis, double radius, double height) =>
        Result(OcctNative.MakeCylinder(basePoint.X, basePoint.Y, basePoint.Z, axis.X, axis.Y, axis.Z, radius, height, out Solid s), s, "No se pudo crear el cilindro");

    public Solid Sphere(Point3d center, double radius) =>
        Result(OcctNative.MakeSphere(center.X, center.Y, center.Z, radius, out Solid s), s, "No se pudo crear la esfera");

    public Solid PolygonFace(ReadOnlySpan<Point3d> points)
    {
        double[] xyz = new double[points.Length * 3];
        for (int i = 0; i < points.Length; i++) (xyz[3 * i], xyz[3 * i + 1], xyz[3 * i + 2]) = (points[i].X, points[i].Y, points[i].Z);
        return Result(OcctNative.MakePolygonFace(xyz, points.Length, out Solid s), s, "No se pudo crear el perfil");
    }

    public Solid Combine(BooleanOp op, Solid a, Solid b) =>
        Result(OcctNative.Boolean((int)op, a, b, out Solid s), s, op switch
        {
            BooleanOp.Fuse => "No se pudieron unir los sólidos",
            BooleanOp.Cut => "No se pudo restar el sólido",
            _ => "No se pudo intersecar los sólidos",
        });

    public Solid Prism(Solid profile, Point3d direction) =>
        Result(OcctNative.Prism(profile, direction.X, direction.Y, direction.Z, out Solid s), s, "No se pudo extruir");

    public Solid Revolve(Solid profile, Point3d axisPoint, Point3d axisDirection, double angleRadians) =>
        Result(OcctNative.Revolve(profile, axisPoint.X, axisPoint.Y, axisPoint.Z, axisDirection.X, axisDirection.Y, axisDirection.Z, angleRadians, out Solid s), s, "No se pudo hacer la revolución");

    public Solid Fillet(Solid shape, ReadOnlySpan<int> edges, double radius) =>
        Result(OcctNative.Fillet(shape, edges, edges.Length, radius, out Solid s), s, $"No se pudo redondear con radio {radius:0.###} mm");

    public Solid Chamfer(Solid shape, ReadOnlySpan<int> edges, double distance) =>
        Result(OcctNative.Chamfer(shape, edges, edges.Length, distance, out Solid s), s, $"No se pudo achaflanar {distance:0.###} mm");

    public Solid Shell(Solid shape, ReadOnlySpan<int> facesToRemove, double thickness) =>
        Result(OcctNative.Shell(shape, facesToRemove, facesToRemove.Length, thickness, out Solid s), s, $"No se pudo vaciar con pared de {thickness:0.###} mm");

    public Solid Translate(Solid shape, Point3d offset)
    {
        ReadOnlySpan<double> m = [1, 0, 0, offset.X, 0, 1, 0, offset.Y, 0, 0, 1, offset.Z];
        return Result(OcctNative.Transform(shape, m, out Solid s), s, "No se pudo mover el sólido");
    }

    public Solid Copy(Solid shape) => Result(OcctNative.ShapeCopy(shape, out Solid s), s, "No se pudo copiar el sólido");

    public int Count(Solid shape, SubshapeKind kind)
    {
        Check(OcctNative.Count(shape, (int)kind, out int count), "No se pudieron contar las subformas");
        return count;
    }

    public Bounds3d Bounds(Solid shape)
    {
        Span<double> b = stackalloc double[6];
        Check(OcctNative.Bounds(shape, b), "No se pudo medir el sólido");
        return ToBounds(b);
    }

    public Bounds3d SubshapeBounds(Solid shape, SubshapeKind kind, int index)
    {
        Span<double> b = stackalloc double[6];
        Check(OcctNative.SubshapeBounds(shape, (int)kind, index, b), "No se pudo medir la subforma");
        return ToBounds(b);
    }

    public bool IsValid(Solid shape)
    {
        Check(OcctNative.IsValid(shape, out int valid), "No se pudo comprobar el sólido");
        return valid != 0;
    }

    public MassProperties MassProperties(Solid shape)
    {
        Span<double> v = stackalloc double[11];
        Check(OcctNative.MassProperties(shape, v), "No se pudieron calcular las propiedades de masa");
        return new MassProperties(v[0], v[1], new Point3d(v[2], v[3], v[4]), v[5], v[6], v[7], v[8], v[9], v[10]);
    }

    public SolidMesh Mesh(Solid shape, double linearDeflection = 0.05, double angularDeflection = 0.35)
    {
        Check(OcctNative.MeshCreate(shape, linearDeflection, angularDeflection, out nint mesh, out int vertices, out int triangles), "No se pudo teselar el sólido");
        try
        {
            var result = new SolidMesh(new float[vertices * 3], new float[vertices * 3], new int[triangles * 3], new int[triangles]);
            Check(OcctNative.MeshRead(mesh, result.Positions, result.Normals, result.Indices, result.TriangleFaces), "No se pudo leer la teselación");
            return result;
        }
        finally
        {
            OcctNative.MeshFree(mesh);
        }
    }

    public void WriteStep(Solid shape, string path, StepSchema schema = StepSchema.Ap214) =>
        Check(OcctNative.StepWrite(shape, path, (int)schema), $"No se pudo exportar {System.IO.Path.GetFileName(path)} a STEP");

    public Solid ReadStep(string path) =>
        Result(OcctNative.StepRead(path, out Solid s), s, $"No se pudo importar {System.IO.Path.GetFileName(path)}");

    // --- API 2 (ronda C2) ---

    public (Solid Shape, KernelHistory History) CombineTracked(BooleanOp op, Solid a, Solid b) =>
        Tracked(OcctNative.Boolean2((int)op, a, b, out Solid s, out KernelHistory h), s, h, op switch
        {
            BooleanOp.Fuse => "No se pudieron unir los sólidos",
            BooleanOp.Cut => "No se pudo restar el sólido",
            _ => "No se pudo intersecar los sólidos",
        });

    public (Solid Shape, KernelHistory History) PrismTracked(Solid profile, Point3d direction) =>
        Tracked(OcctNative.Prism2(profile, direction.X, direction.Y, direction.Z, out Solid s, out KernelHistory h), s, h, "No se pudo extruir");

    public (Solid Shape, KernelHistory History) RevolveTracked(Solid profile, Point3d axisPoint, Point3d axisDirection, double angleRadians) =>
        Tracked(OcctNative.Revolve2(profile, axisPoint.X, axisPoint.Y, axisPoint.Z, axisDirection.X, axisDirection.Y, axisDirection.Z, angleRadians, out Solid s, out KernelHistory h), s, h, "No se pudo hacer la revolución");

    public (Solid Shape, KernelHistory History) FilletTracked(Solid shape, ReadOnlySpan<int> edges, double r1, double r2) =>
        Tracked(OcctNative.Fillet2(shape, edges, edges.Length, r1, r2, out Solid s, out KernelHistory h), s, h, $"No cabe el redondeo de {r1:0.###} mm en las aristas elegidas");

    public (Solid Shape, KernelHistory History) ChamferTracked(Solid shape, ReadOnlySpan<int> edges, ChamferMode mode, double d1, double d2) =>
        Tracked(OcctNative.Chamfer2(shape, edges, edges.Length, (int)mode, d1, d2, out Solid s, out KernelHistory h), s, h, $"No cabe el chaflán de {d1:0.###} mm en las aristas elegidas");

    public (Solid Shape, KernelHistory History) ShellTracked(Solid shape, ReadOnlySpan<int> facesToRemove, double thickness, ReadOnlySpan<int> faces, ReadOnlySpan<double> thicknesses)
    {
        if (faces.Length != thicknesses.Length) throw new ArgumentException("Cada cara con espesor propio necesita su espesor.", nameof(thicknesses));
        return Tracked(OcctNative.Shell2(shape, facesToRemove, facesToRemove.Length, thickness, faces, thicknesses, faces.Length, out Solid s, out KernelHistory h), s, h, $"No se pudo vaciar con pared de {Math.Abs(thickness):0.###} mm");
    }

    public (Solid Shape, KernelHistory History) Draft(Solid shape, ReadOnlySpan<int> faces, Point3d pullDirection, double angleRadians, Point3d neutralPoint, Point3d neutralNormal) =>
        Tracked(OcctNative.Draft(shape, faces, faces.Length, pullDirection.X, pullDirection.Y, pullDirection.Z, angleRadians, neutralPoint.X, neutralPoint.Y, neutralPoint.Z, neutralNormal.X, neutralNormal.Y, neutralNormal.Z, out Solid s, out KernelHistory h), s, h, "No se pudo dar el ángulo de salida");

    public Solid Mirror(Solid shape, Point3d point, Point3d normal) => Result(OcctNative.Mirror(shape, point.X, point.Y, point.Z, normal.X, normal.Y, normal.Z, out Solid s), s, "No se pudo hacer la simetría");

    public Solid Transform(Solid shape, ReadOnlySpan<double> matrix12) => Result(OcctNative.Transform(shape, matrix12, out Solid s), s, "No se pudo mover el sólido");

    public Solid Profile(Frame3d frame, IReadOnlyList<ProfileLoop> loops, out int[] segmentEdges)
    {
        ArgumentNullException.ThrowIfNull(loops);
        var segments = loops.SelectMany(l => l.Segments).ToList();
        double[] data = Segments(segments);
        int[] sizes = [.. loops.Select(l => l.Segments.Count)];
        int[] parents = [.. loops.Select(l => l.Parent)];
        segmentEdges = new int[segments.Count];
        return Result(OcctNative.MakeProfile(FrameData(frame), data, segments.Count, sizes, parents, loops.Count, out Solid result, segmentEdges), result, "No se pudo hacer el perfil del boceto");
    }

    private static double[] FrameData(Frame3d f) => [f.Origin.X, f.Origin.Y, f.Origin.Z, f.XDir.X, f.XDir.Y, f.XDir.Z, f.Normal.X, f.Normal.Y, f.Normal.Z];

    /// <summary>Los tramos en filas de 7 valores, como los lee unicomp_occt.</summary>
    private static double[] Segments(IReadOnlyList<ProfileSegment> segments)
    {
        double[] data = new double[segments.Count * 7];
        for (int i = 0; i < segments.Count; i++)
        {
            var s = segments[i];
            ReadOnlySpan<double> row = s.Kind switch
            {
                ProfileSegmentKind.Line => [0, s.X1, s.Y1, s.X2, s.Y2, 0, 0],
                ProfileSegmentKind.Arc => [1, s.X1, s.Y1, s.X2, s.Y2, s.Cx, s.Cy],
                _ => [2, s.Cx, s.Cy, s.R, 0, 0, 0],
            };
            row.CopyTo(data.AsSpan(7 * i));
        }
        return data;
    }

    public Solid Compound(IReadOnlyList<Solid> shapes) =>
        WithHandles(shapes, handles => Result(OcctNative.Compound(handles, handles.Length, out Solid s), s, "No se pudo agrupar los sólidos"));

    /// <summary>Llama con las asas de las formas, sujetas mientras dura la llamada.</summary>
    private static T WithHandles<T>(IReadOnlyList<Solid> shapes, Func<nint[], T> call)
    {
        ArgumentNullException.ThrowIfNull(shapes);
        var handles = new nint[shapes.Count];
        bool[] added = new bool[shapes.Count];
        try
        {
            for (int i = 0; i < shapes.Count; i++)
            {
                shapes[i].DangerousAddRef(ref added[i]);
                handles[i] = shapes[i].DangerousGetHandle();
            }
            return call(handles);
        }
        finally
        {
            for (int i = 0; i < shapes.Count; i++) if (added[i]) shapes[i].DangerousRelease();
        }
    }

    // --- API 3 (ronda C3) ---

    public Solid Path(Frame3d frame, IReadOnlyList<ProfileSegment> segments, out int[] segmentEdges)
    {
        ArgumentNullException.ThrowIfNull(segments);
        double[] data = Segments(segments);
        segmentEdges = new int[segments.Count];
        return Result(OcctNative.MakePath(FrameData(frame), data, segments.Count, out Solid result, segmentEdges), result, "No se pudo hacer la trayectoria del boceto");
    }

    public Solid Wire(Solid edges) => Result(OcctNative.MakeWire(edges, out Solid s), s, "No se pudo unir la trayectoria");

    public Solid Vertex(Point3d point) => Result(OcctNative.MakeVertex(point.X, point.Y, point.Z, out Solid s), s, "No se pudo hacer el punto");

    public Solid Helix(Point3d axisPoint, Point3d axisDirection, Point3d start, double pitch, double height, double taperRadians, bool leftHanded) =>
        Result(OcctNative.MakeHelix(axisPoint.X, axisPoint.Y, axisPoint.Z, axisDirection.X, axisDirection.Y, axisDirection.Z, start.X, start.Y, start.Z, pitch, height, taperRadians, leftHanded ? 1 : 0, out Solid s), s, "No se pudo hacer la hélice");

    public (Solid Shape, KernelHistory History) Sweep(Solid profile, Solid path, SweepOrientation orientation, Point3d binormal, SweepTransition transition, double endScale,
        Solid? guide = null, SweepGuideContact contact = SweepGuideContact.Orient, double twistRadians = 0) =>
        WithHandles(guide is null ? [] : [guide], handles =>
            Tracked(OcctNative.Sweep(profile, path, (int)orientation, binormal.X, binormal.Y, binormal.Z, (int)transition, endScale, handles.Length > 0 ? handles[0] : 0, (int)contact, twistRadians, out Solid s, out KernelHistory h), s, h, "No se pudo hacer el barrido"));

    public (Solid Shape, KernelHistory History) Loft(IReadOnlyList<Solid> sections, bool ruled) =>
        WithHandles(sections, handles => Tracked(OcctNative.Loft(handles, handles.Length, ruled ? 1 : 0, out Solid s, out KernelHistory h), s, h, "No se pudo hacer el recubrimiento"));

    public Solid Subshape(Solid shape, SubshapeKind kind, int index) => Result(OcctNative.Subshape(shape, (int)kind, index, out Solid s), s, "No se pudo separar la subforma");

    public HistoryRelation Modified(KernelHistory history, Solid input, SubshapeKind kind, int index, Solid output, out int[] indices)
    {
        int relation = 0;
        indices = Indices((Span<int> buffer, out int count) => OcctNative.HistoryModified(history, input, (int)kind, index, output, out relation, buffer, buffer.Length, out count), "No se pudo leer el historial");
        return (HistoryRelation)relation;
    }

    public int[] Generated(KernelHistory history, Solid input, SubshapeKind kind, int index, Solid output, SubshapeKind outputKind) =>
        Indices((Span<int> buffer, out int count) => OcctNative.HistoryGenerated(history, input, (int)kind, index, output, (int)outputKind, buffer, buffer.Length, out count), "No se pudo leer el historial");

    public int[] Caps(KernelHistory history, Solid output, bool last) =>
        Indices((Span<int> buffer, out int count) => OcctNative.HistoryCaps(history, output, last ? 1 : 0, buffer, buffer.Length, out count), "No se pudo leer el historial");

    public FaceInfo Face(Solid shape, int index)
    {
        Span<double> v = stackalloc double[16];
        Check(OcctNative.FaceInfo(shape, index, v), "No se pudo leer la cara");
        return new FaceInfo((SurfaceType)(int)v[0], v[1], new Point3d(v[2], v[3], v[4]), new Point3d(v[5], v[6], v[7]), new Point3d(v[8], v[9], v[10]), new Point3d(v[11], v[12], v[13]), v[14]);
    }

    public EdgeInfo Edge(Solid shape, int index)
    {
        Span<double> v = stackalloc double[20];
        Check(OcctNative.EdgeInfo(shape, index, v), "No se pudo leer la arista");
        return new EdgeInfo((CurveType)(int)v[0], v[1], new Point3d(v[2], v[3], v[4]), new Point3d(v[5], v[6], v[7]), new Point3d(v[8], v[9], v[10]),
            new Point3d(v[11], v[12], v[13]), new Point3d(v[14], v[15], v[16]), v[17], v[18] != 0, v[19] != 0);
    }

    public int[] Adjacent(Solid shape, SubshapeKind kind, int index, SubshapeKind other) =>
        Indices((Span<int> buffer, out int count) => OcctNative.Adjacent(shape, (int)kind, index, (int)other, buffer, buffer.Length, out count), "No se pudo leer la topología");

    public PointState Classify(Solid shape, Point3d point)
    {
        Check(OcctNative.Classify(shape, point.X, point.Y, point.Z, out int state), "No se pudo clasificar el punto");
        return (PointState)state;
    }

    public (int Face, double T)[] Ray(Solid shape, Point3d origin, Point3d direction)
    {
        var d = Vec.Normalize(direction);
        int capacity = 64;
        while (true)
        {
            int[] faces = new int[capacity];
            double[] ts = new double[capacity];
            Check(OcctNative.Ray(shape, origin.X, origin.Y, origin.Z, d.X, d.Y, d.Z, faces, ts, capacity, out int count), "No se pudo trazar el rayo");
            if (count <= capacity) return [.. Enumerable.Range(0, count).Select(i => (faces[i], ts[i]))];
            capacity = count;
        }
    }

    public Solid HalfSpace(Solid shape, int face, Point3d reference, double extent) =>
        Result(OcctNative.HalfspaceFace(shape, face, reference.X, reference.Y, reference.Z, extent, out Solid s), s, "No se pudo extender la cara de destino");

    public Solid HalfSpace(Point3d point, Point3d normal) => Result(OcctNative.HalfspacePlane(point.X, point.Y, point.Z, normal.X, normal.Y, normal.Z, out Solid s), s, "No se pudo hacer el semiespacio");

    public Solid Section(Solid shape, Point3d point, Point3d normal) => Result(OcctNative.Section(shape, point.X, point.Y, point.Z, normal.X, normal.Y, normal.Z, out Solid s), s, "No se pudo cortar la pieza por ese plano");

    public AreaProperties AreaProperties(Solid faces)
    {
        Span<double> v = stackalloc double[10];
        Check(OcctNative.SurfaceProperties(faces, v), "No se pudieron medir las caras");
        return new AreaProperties(v[0], new Point3d(v[1], v[2], v[3]), v[4], v[5], v[6], v[7], v[8], v[9]);
    }

    public (double Distance, Point3d A, Point3d B) Distance(Solid a, SubshapeKind kindA, int indexA, Solid b, SubshapeKind kindB, int indexB)
    {
        Span<double> v = stackalloc double[7];
        Check(OcctNative.Distance(a, (int)kindA, indexA, b, (int)kindB, indexB, v), "No se pudo medir la distancia");
        return (v[0], new Point3d(v[1], v[2], v[3]), new Point3d(v[4], v[5], v[6]));
    }

    public IReadOnlyList<HlrSegment> HiddenLines(Solid shape, Point3d viewDirection, Point3d paperX, double deflection = 0.01)
    {
        Check(OcctNative.Hlr(shape, viewDirection.X, viewDirection.Y, viewDirection.Z, paperX.X, paperX.Y, paperX.Z, deflection, out nint blob, out int count), "No se pudo proyectar la vista");
        double[] data = new double[count];
        try
        {
            Check(OcctNative.BlobRead(blob, System.Runtime.InteropServices.MemoryMarshal.AsBytes(data.AsSpan())), "No se pudo proyectar la vista");
        }
        finally
        {
            OcctNative.BlobFree(blob);
        }

        var segments = new List<HlrSegment>();
        for (int i = 0; i + 3 <= data.Length;)
        {
            int n = (int)data[i + 2];
            segments.Add(new HlrSegment(data[i] != 0, (HlrSegmentKind)(int)data[i + 1], data.AsSpan(i + 3, n).ToArray()));
            i += 3 + n;
        }
        return segments;
    }

    public byte[] SaveBrep(Solid shape)
    {
        Check(OcctNative.BrepSave(shape, out nint blob, out int size), "No se pudo guardar la forma");
        try
        {
            byte[] data = new byte[size];
            Check(OcctNative.BlobRead(blob, data), "No se pudo guardar la forma");
            return data;
        }
        finally
        {
            OcctNative.BlobFree(blob);
        }
    }

    public Solid LoadBrep(ReadOnlySpan<byte> data) => Result(OcctNative.BrepLoad(data, data.Length, out Solid s), s, "No se pudo leer la forma de la caché");

    // --- API 6 (ronda C8) ---

    public StepTree ReadStepTree(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        string what = $"No se pudo importar {System.IO.Path.GetFileName(path)}";
        Check(OcctNative.XdocReadStep(path, out nint doc, out int count), what);
        var nodes = new List<StepNode>(count);
        try
        {
            Span<double> m = stackalloc double[12];
            for (int i = 0; i < count; i++)
            {
                Check(OcctNative.XdocNode(doc, i, out int parent, out int prototype, out int kind, out int color, m), what);
                var (material, density) = XdocMaterial(doc, i, what);
                Solid? shape = null;
                int[]? faces = null;
                if (kind == 1 && prototype == i)
                {
                    shape = Result(OcctNative.XdocShape(doc, i, out Solid s), s, what);
                    faces = Indices((Span<int> buffer, out int n) => OcctNative.XdocFaceColors(doc, i, buffer, buffer.Length, out n), what);
                }
                nodes.Add(new StepNode(parent, kind == 1, XdocName(doc, i, 0, what), m.ToArray())
                {
                    Prototype = prototype, Color = color, PartName = XdocName(doc, i, 1, what), Material = material, Density = density, Shape = shape,
                    FaceColors = faces is not null && faces.Any(c => c >= 0) ? faces : null,
                });
            }
            return new StepTree(nodes);
        }
        catch
        {
            foreach (var n in nodes) n.Shape?.Dispose();
            throw;
        }
        finally
        {
            OcctNative.XdocFree(doc);
        }
    }

    private static unsafe string XdocName(nint doc, int index, int which, string what)
    {
        byte* small = stackalloc byte[256];
        int status = OcctNative.XdocName(doc, index, which, small, 256, out int length);
        if (status == 0) return Encoding.UTF8.GetString(small, length);
        if (status != (int)KernelStatus.BufferTooSmall) throw Error(status, what);
        byte[] big = new byte[length + 1];
        fixed (byte* p = big)
        {
            Check(OcctNative.XdocName(doc, index, which, p, big.Length, out length), what);
            return Encoding.UTF8.GetString(p, length);
        }
    }

    private static unsafe (string Name, double Density) XdocMaterial(nint doc, int index, string what)
    {
        byte* small = stackalloc byte[256];
        int status = OcctNative.XdocMaterial(doc, index, small, 256, out int length, out double density);
        if (status == 0) return (Encoding.UTF8.GetString(small, length), density);
        if (status != (int)KernelStatus.BufferTooSmall) throw Error(status, what);
        byte[] big = new byte[length + 1];
        fixed (byte* p = big)
        {
            Check(OcctNative.XdocMaterial(doc, index, p, big.Length, out length, out density), what);
            return (Encoding.UTF8.GetString(p, length), density);
        }
    }

    public void WriteStepTree(IReadOnlyList<StepNode> nodes, string path, StepSchema schema = StepSchema.Ap214)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        ArgumentNullException.ThrowIfNull(path);
        string what = $"No se pudo exportar {System.IO.Path.GetFileName(path)} a STEP";
        Check(OcctNative.XdocNew(out nint doc), what);
        try
        {
            for (int i = 0; i < nodes.Count; i++)
            {
                var n = nodes[i];
                if (n.Parent >= i) throw new ArgumentException($"El nodo {i} tiene que ir detrás de su padre.", nameof(nodes));
                if (n.IsPart != n.Shape is not null) throw new ArgumentException($"El nodo {i}: una pieza lleva forma y un subensamblaje no.", nameof(nodes));
                double[] matrix = [.. n.Matrix12];
                if (matrix.Length != 12) throw new ArgumentException($"El nodo {i} no trae una matriz 3×4.", nameof(nodes));
                // Una forma libre de XCAF no lleva ubicación propia: lo que se mueve va dentro de un subensamblaje.
                if (n.Parent < 0 && !matrix.SequenceEqual(StepNode.Identity)) throw new ArgumentException($"El nodo {i} es una raíz: va en el origen (póngalo dentro de un subensamblaje).", nameof(nodes));
                int index = WithHandles(n.Shape is { } s ? [s] : [], h =>
                {
                    Check(OcctNative.XdocAdd(doc, n.Parent, h.Length > 0 ? h[0] : 0, n.Name, n.Color, matrix, out int at), what);
                    return at;
                });
                if (n.IsPart && n.Material.Length > 0) Check(OcctNative.XdocSetMaterial(doc, index, n.Material, n.Density), what);
                for (int f = 0; f < (n.FaceColors?.Count ?? 0); f++)
                    if (n.FaceColors![f] >= 0) Check(OcctNative.XdocFaceColor(doc, index, f + 1, n.FaceColors[f]), what);
            }
            Check(OcctNative.XdocWriteStep(doc, path, (int)schema), what);
        }
        finally
        {
            OcctNative.XdocFree(doc);
        }
    }

    public Solid MeshShape(ReadOnlySpan<double> xyz, ReadOnlySpan<int> triangles, bool tessellated) =>
        Result(OcctNative.MakeMeshShape(xyz, xyz.Length / 3, triangles, triangles.Length / 3, tessellated ? 1 : 0, out Solid s), s, "No se pudo pasar la malla a forma");

    private delegate int IndexQuery(Span<int> buffer, out int count);

    private static int[] Indices(IndexQuery query, string what)
    {
        int[] buffer = new int[32];
        while (true)
        {
            Check(query(buffer, out int count), what);
            if (count <= buffer.Length) return buffer[..count];
            buffer = new int[count];
        }
    }

    private static (Solid, KernelHistory) Tracked(int status, Solid solid, KernelHistory history, string what)
    {
        if (status == 0 && !solid.IsInvalid && !history.IsInvalid) return (solid, history);
        solid.Dispose();
        history.Dispose();
        throw Error(status == 0 ? (int)KernelStatus.InvalidResult : status, what);
    }

    /// <summary>Solo para las pruebas de contención: provoca un acceso indebido dentro de la DLL, que debe volver como <see cref="KernelStatus.Crash"/>.</summary>
    internal static void DebugCrash() => Check(OcctNative.DebugCrash(), "Fallo provocado");

    private static Bounds3d ToBounds(ReadOnlySpan<double> b) => new(new Point3d(b[0], b[1], b[2]), new Point3d(b[3], b[4], b[5]));

    private static Solid Result(int status, Solid solid, string what)
    {
        if (status == 0 && !solid.IsInvalid) return solid;
        solid.Dispose();
        throw Error(status == 0 ? (int)KernelStatus.InvalidResult : status, what);
    }

    private static void Check(int status, string what)
    {
        if (status != 0) throw Error(status, what);
    }

    private static KernelException Error(int status, string what)
    {
        var kind = Enum.IsDefined((KernelStatus)status) ? (KernelStatus)status : KernelStatus.Unknown;
        string detail = LastError();
        string why = kind switch
        {
            KernelStatus.InvalidArgument => "los datos no son válidos",
            KernelStatus.OperationFailed => "el kernel no encontró solución",
            KernelStatus.InvalidResult => "el resultado no es un sólido válido",
            KernelStatus.IoError => "no se pudo leer o escribir el archivo",
            KernelStatus.OutOfMemory => "no hay memoria suficiente",
            KernelStatus.Crash => "el kernel tuvo un fallo interno; conviene guardar y reiniciar Unicomp",
            _ => "error inesperado del kernel",
        };
        return new KernelException(kind, $"{what}: {why}.", detail);
    }

    private static unsafe string LastError()
    {
        byte* small = stackalloc byte[512];
        if (OcctNative.LastError(small, 512, out int length) == 0) return Encoding.UTF8.GetString(small, length);
        byte[] big = new byte[length + 1];
        fixed (byte* p = big) return OcctNative.LastError(p, big.Length, out length) == 0 ? Encoding.UTF8.GetString(p, length) : "";
    }
}
