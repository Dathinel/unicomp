using System.Runtime.InteropServices;

namespace Unicomp.Core.Cad.Kernel;

/// <summary>Una forma B-rep del kernel (sólido, cara de perfil...). Inmutable: las operaciones dan formas nuevas.</summary>
/// <remarks>Una misma forma no se usa desde dos hilos a la vez (diseno-cad.md §2.3); para pasarla a otro hilo, <see cref="ISolidKernel.Copy"/>.</remarks>
public sealed class Solid : SafeHandle
{
    public Solid() : base(0, ownsHandle: true) { }

    public override bool IsInvalid => handle == 0;

    protected override bool ReleaseHandle()
    {
        OcctNative.ShapeFree(handle);
        return true;
    }
}

/// <summary>Los códigos que devuelve el envoltorio nativo (uo_status).</summary>
public enum KernelStatus
{
    Ok = 0,
    InvalidArgument = 1,
    OperationFailed = 2,
    InvalidResult = 3,
    IoError = 4,
    OutOfMemory = 5,
    /// <summary>Acceso indebido u otra excepción del sistema dentro de OCCT, contenida: la app sigue, pero conviene guardar y reiniciar.</summary>
    Crash = 6,
    BufferTooSmall = 7,
    /// <summary>La DLL del kernel no está o no se pudo cargar.</summary>
    NotAvailable = 98,
    Unknown = 99,
}

/// <summary>Una operación del kernel que no se pudo hacer. <see cref="Exception.Message"/> va en español; <see cref="Detail"/> es lo que dijo OCCT.</summary>
public sealed class KernelException : Exception
{
    public KernelException() : this(KernelStatus.Unknown, "Fallo del kernel.", "") { }
    public KernelException(string message) : this(KernelStatus.Unknown, message, "") { }
    public KernelException(string message, Exception inner) : base(message, inner) { Detail = ""; }

    public KernelException(KernelStatus status, string message, string detail) : base(message)
    {
        Status = status;
        Detail = detail;
    }

    public KernelStatus Status { get; }
    public string Detail { get; }
}

public enum SubshapeKind { Solid = 0, Face = 1, Edge = 2, Vertex = 3, Shell = 4, Wire = 5 }

public enum BooleanOp { Fuse = 0, Cut = 1, Common = 2 }

public enum StepSchema { Ap214 = 0, Ap242 = 1 }

/// <summary>Punto o vector en milímetros.</summary>
public readonly record struct Point3d(double X, double Y, double Z);

public readonly record struct Bounds3d(Point3d Min, Point3d Max)
{
    public Point3d Size => new(Max.X - Min.X, Max.Y - Min.Y, Max.Z - Min.Z);
}

/// <summary>Propiedades de masa por unidad de densidad (mm³, mm², mm y mm⁵); <see cref="Mass"/> las pasa a gramos.</summary>
public readonly record struct MassProperties(double Volume, double Area, Point3d Center, double Ixx, double Iyy, double Izz, double Ixy, double Ixz, double Iyz)
{
    /// <summary>Masa en gramos para una densidad en g/cm³.</summary>
    public double Mass(double densityGramsPerCm3) => Volume / 1000 * densityGramsPerCm3;
}

/// <summary>Teselación para el visor: vértices por cara (3 floats por posición y por normal), triángulos antihorarios y la cara (desde 1) de cada triángulo.</summary>
public sealed record SolidMesh(float[] Positions, float[] Normals, int[] Indices, int[] TriangleFaces)
{
    public int VertexCount => Positions.Length / 3;
    public int TriangleCount => TriangleFaces.Length;
}

/// <summary>
/// El kernel B-rep detrás del CAD (diseno-cad.md decisión 4): construye y consulta sólidos y nada más.
/// Los fallos llegan como <see cref="KernelException"/>, nunca como un cierre del proceso. Índices de subformas desde 1.
/// </summary>
public interface ISolidKernel
{
    /// <summary>Versión del kernel, por ejemplo «OCCT 8.0.1».</summary>
    string Version { get; }

    Solid Box(Point3d origin, double dx, double dy, double dz);
    Solid Cylinder(Point3d basePoint, Point3d axis, double radius, double height);
    Solid Sphere(Point3d center, double radius);
    /// <summary>Cara plana de un polígono cerrado (perfil para extruir o revolucionar).</summary>
    Solid PolygonFace(ReadOnlySpan<Point3d> points);

    Solid Combine(BooleanOp op, Solid a, Solid b);
    Solid Prism(Solid profile, Point3d direction);
    Solid Revolve(Solid profile, Point3d axisPoint, Point3d axisDirection, double angleRadians);
    Solid Fillet(Solid shape, ReadOnlySpan<int> edges, double radius);
    Solid Chamfer(Solid shape, ReadOnlySpan<int> edges, double distance);
    /// <summary>Vaciado: quita las caras dadas y deja paredes de <paramref name="thickness"/> hacia dentro.</summary>
    Solid Shell(Solid shape, ReadOnlySpan<int> facesToRemove, double thickness);
    Solid Translate(Solid shape, Point3d offset);
    /// <summary>Copia profunda, para regenerar en otro hilo.</summary>
    Solid Copy(Solid shape);

    int Count(Solid shape, SubshapeKind kind);
    Bounds3d Bounds(Solid shape);
    Bounds3d SubshapeBounds(Solid shape, SubshapeKind kind, int index);
    bool IsValid(Solid shape);
    MassProperties MassProperties(Solid shape);
    SolidMesh Mesh(Solid shape, double linearDeflection = 0.05, double angularDeflection = 0.35);

    void WriteStep(Solid shape, string path, StepSchema schema = StepSchema.Ap214);
    Solid ReadStep(string path);
}

public static class SolidKernelExtensions
{
    /// <summary>Índices (desde 1) de las subformas cuya caja cabe en <paramref name="region"/> con una holgura de 1e-6 mm.</summary>
    public static int[] Find(this ISolidKernel kernel, Solid shape, SubshapeKind kind, Bounds3d region)
    {
        ArgumentNullException.ThrowIfNull(kernel);
        const double Tol = 1e-6;
        var found = new List<int>();
        int count = kernel.Count(shape, kind);
        for (int i = 1; i <= count; i++)
        {
            Bounds3d b = kernel.SubshapeBounds(shape, kind, i);
            if (b.Min.X >= region.Min.X - Tol && b.Min.Y >= region.Min.Y - Tol && b.Min.Z >= region.Min.Z - Tol
                && b.Max.X <= region.Max.X + Tol && b.Max.Y <= region.Max.Y + Tol && b.Max.Z <= region.Max.Z + Tol)
                found.Add(i);
        }
        return [.. found];
    }
}
