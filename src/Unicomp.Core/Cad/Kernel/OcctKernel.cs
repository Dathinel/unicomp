using System.Text;

namespace Unicomp.Core.Cad.Kernel;

/// <summary><see cref="ISolidKernel"/> sobre Open CASCADE, por unicomp_occt.dll (diseno-cad.md §2.3). Sin estado: se puede usar desde varios hilos.</summary>
public sealed class OcctKernel : ISolidKernel
{
    /// <summary>La versión de native\unicomp_occt\unicomp_occt.h con la que casa este código.</summary>
    internal const int ExpectedApiVersion = 1;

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
        Check(OcctNative.StepWrite(shape, path, (int)schema), $"No se pudo exportar {Path.GetFileName(path)} a STEP");

    public Solid ReadStep(string path) =>
        Result(OcctNative.StepRead(path, out Solid s), s, $"No se pudo importar {Path.GetFileName(path)}");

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
