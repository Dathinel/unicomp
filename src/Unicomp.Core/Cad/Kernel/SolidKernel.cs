// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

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

public enum HlrSegmentKind { Line = 0, Arc = 1, Polyline = 2 }

/// <summary>
/// Un tramo de una vista con líneas ocultas, en mm del papel (x a la derecha, y arriba): una recta (x1 y1 x2 y2), un arco antihorario
/// (cx cy r a0 a1, en radianes; una circunferencia si barre 2π) o una curva aplanada (x y por punto).
/// </summary>
public sealed record HlrSegment(bool Visible, HlrSegmentKind Kind, double[] Values);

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

    // --- API 2 (ronda C2): operaciones con historial, perfiles y consultas ---

    (Solid Shape, KernelHistory History) CombineTracked(BooleanOp op, Solid a, Solid b);
    (Solid Shape, KernelHistory History) PrismTracked(Solid profile, Point3d direction);
    (Solid Shape, KernelHistory History) RevolveTracked(Solid profile, Point3d axisPoint, Point3d axisDirection, double angleRadians);
    /// <summary>Redondeo de radio <paramref name="r1"/> a <paramref name="r2"/> a lo largo de cada arista.</summary>
    (Solid Shape, KernelHistory History) FilletTracked(Solid shape, ReadOnlySpan<int> edges, double r1, double r2);
    (Solid Shape, KernelHistory History) ChamferTracked(Solid shape, ReadOnlySpan<int> edges, ChamferMode mode, double d1, double d2);
    /// <summary>Vaciado: <paramref name="thickness"/> &gt; 0 hacia dentro, &lt; 0 hacia fuera; las caras de <paramref name="faces"/> llevan su propio espesor.</summary>
    (Solid Shape, KernelHistory History) ShellTracked(Solid shape, ReadOnlySpan<int> facesToRemove, double thickness, ReadOnlySpan<int> faces, ReadOnlySpan<double> thicknesses);
    (Solid Shape, KernelHistory History) Draft(Solid shape, ReadOnlySpan<int> faces, Point3d pullDirection, double angleRadians, Point3d neutralPoint, Point3d neutralNormal);
    /// <summary>Simetría respecto a un plano; conserva el orden de las subformas.</summary>
    Solid Mirror(Solid shape, Point3d point, Point3d normal);
    /// <summary>Matriz 3×4 por filas (giro y traslación); conserva el orden de las subformas.</summary>
    Solid Transform(Solid shape, ReadOnlySpan<double> matrix12);
    /// <summary>Perfil plano de lazos cerrados; <paramref name="segmentEdges"/> da la arista (desde 1) de cada tramo, en orden.</summary>
    Solid Profile(Frame3d frame, IReadOnlyList<ProfileLoop> loops, out int[] segmentEdges);
    Solid Compound(IReadOnlyList<Solid> shapes);
    Solid Subshape(Solid shape, SubshapeKind kind, int index);

    HistoryRelation Modified(KernelHistory history, Solid input, SubshapeKind kind, int index, Solid output, out int[] indices);
    int[] Generated(KernelHistory history, Solid input, SubshapeKind kind, int index, Solid output, SubshapeKind outputKind);
    /// <summary>Las tapas de una extrusión o revolución en <paramref name="output"/>: la inicial o la final.</summary>
    int[] Caps(KernelHistory history, Solid output, bool last);

    FaceInfo Face(Solid shape, int index);
    EdgeInfo Edge(Solid shape, int index);
    /// <summary>Subformas de <paramref name="other"/> dentro de la dada o, si <paramref name="other"/> es de rango mayor (cara frente a arista), las que la contienen.</summary>
    int[] Adjacent(Solid shape, SubshapeKind kind, int index, SubshapeKind other);
    PointState Classify(Solid shape, Point3d point);
    /// <summary>Caras que corta la semirrecta, con su parámetro (mm a lo largo de la dirección unitaria), ordenadas.</summary>
    (int Face, double T)[] Ray(Solid shape, Point3d origin, Point3d direction);
    /// <summary>Semiespacio limitado por la superficie de la cara, extendida, del lado del punto de referencia.</summary>
    Solid HalfSpace(Solid shape, int face, Point3d reference, double extent);
    /// <summary>Semiespacio del lado contrario a la normal del plano.</summary>
    Solid HalfSpace(Point3d point, Point3d normal);
    /// <summary>Sección exacta: las caras del sólido en el plano, con sus agujeros.</summary>
    Solid Section(Solid shape, Point3d point, Point3d normal);
    AreaProperties AreaProperties(Solid faces);
    /// <summary>Distancia mínima entre dos subformas (índice 0: la forma entera) y los puntos donde se da.</summary>
    (double Distance, Point3d A, Point3d B) Distance(Solid a, SubshapeKind kindA, int indexA, Solid b, SubshapeKind kindB, int indexB);

    // --- API 3 (ronda C3): barrido, recubrimiento y hélice ---

    /// <summary>Trayectoria plana (abierta o cerrada) de tramos unidos en orden; <paramref name="segmentEdges"/> da la arista de cada uno.</summary>
    Solid Path(Frame3d frame, IReadOnlyList<ProfileSegment> segments, out int[] segmentEdges);
    /// <summary>Un alambre con las aristas de <paramref name="edges"/> (en cualquier orden), si forman una sola cadena.</summary>
    Solid Wire(Solid edges);
    Solid Vertex(Point3d point);
    /// <summary>Hélice alrededor del eje que empieza en <paramref name="start"/>: paso y alto en mm, conicidad en radianes.</summary>
    Solid Helix(Point3d axisPoint, Point3d axisDirection, Point3d start, double pitch, double height, double taperRadians, bool leftHanded);
    /// <summary>
    /// Barrido del lazo exterior de la cara por la trayectoria, sin mover el perfil: una abierta empieza por el extremo más cercano,
    /// que tiene que estar en el plano del perfil; una cerrada, en el punto más cercano a su centro. <paramref name="guide"/> es una
    /// curva guía (espina auxiliar) y <paramref name="twistRadians"/> una torsión; las dos mandan sobre la orientación. Las tapas
    /// salen en <see cref="Caps"/>.
    /// </summary>
    (Solid Shape, KernelHistory History) Sweep(Solid profile, Solid path, SweepOrientation orientation, Point3d binormal, SweepTransition transition, double endScale,
        Solid? guide = null, SweepGuideContact contact = SweepGuideContact.Orient, double twistRadians = 0);
    /// <summary>Recubrimiento sólido por las secciones (caras, lazos o puntos al principio o al final).</summary>
    (Solid Shape, KernelHistory History) Loft(IReadOnlyList<Solid> sections, bool ruled);

    // --- API 5 (ronda M3): planos ---

    /// <summary>
    /// Vista exacta con líneas ocultas (HLRBRep): el observador mira en <paramref name="viewDirection"/> y <paramref name="paperX"/> es el eje
    /// x del papel. Salen las aristas vivas y los contornos aparentes, visibles y ocultos, con los arcos y las circunferencias como tales.
    /// </summary>
    IReadOnlyList<HlrSegment> HiddenLines(Solid shape, Point3d viewDirection, Point3d paperX, double deflection = 0.01);

    /// <summary>La forma en el formato BRep de OCCT, para la caché del .unicomp.</summary>
    byte[] SaveBrep(Solid shape);
    Solid LoadBrep(ReadOnlySpan<byte> data);

    // --- API 6 (ronda C8): intercambio ---

    /// <summary>
    /// Lee un STEP (AP203, AP214 o AP242) con su árbol de ensamblaje, nombres, colores y materiales, en mm. Cada pieza distinta trae su
    /// forma una vez (en el nodo que es su propio prototipo); las demás instancias remiten a él.
    /// </summary>
    StepTree ReadStepTree(string path);
    /// <summary>Escribe el árbol en STEP con nombres, colores (de pieza y de cara) y materiales; las formas son del que llama.</summary>
    void WriteStepTree(IReadOnlyList<StepNode> nodes, string path, StepSchema schema = StepSchema.Ap214);
    /// <summary>Una malla de triángulos (mm, índices desde 0) como forma: sólido facetado o, con <paramref name="tessellated"/>, cara teselada sin B-rep (solo AP242).</summary>
    Solid MeshShape(ReadOnlySpan<double> xyz, ReadOnlySpan<int> triangles, bool tessellated);
}

/// <summary>
/// Un nodo del árbol de un STEP: un subensamblaje o una pieza, con su padre (índice anterior; −1 en la raíz), su prototipo (el primer
/// nodo con la misma pieza), su color (0xRRGGBB, −1 sin color) y su ubicación respecto al padre (matriz 3×4 por filas, mm).
/// </summary>
public sealed record StepNode(int Parent, bool IsPart, string Name, IReadOnlyList<double> Matrix12)
{
    public int Prototype { get; init; } = -1;
    public int Color { get; init; } = -1;
    /// <summary>El nombre de la pieza o subensamblaje al que remite la instancia (al leer).</summary>
    public string PartName { get; init; } = "";
    public string Material { get; init; } = "";
    public double Density { get; init; }
    /// <summary>La forma de la pieza, en su marco (solo en el nodo prototipo al leer; al escribir, la misma forma es la misma pieza).</summary>
    public Solid? Shape { get; init; }
    /// <summary>Color de cada cara de la forma (desde la 1, −1 sin color propio), o null.</summary>
    public IReadOnlyList<int>? FaceColors { get; init; }

    public static IReadOnlyList<double> Identity { get; } = [1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0];
}

/// <summary>Lo que trae un STEP: sus nodos en orden (el padre antes que los hijos). Es dueño de las formas: se libera con Dispose.</summary>
public sealed class StepTree(IReadOnlyList<StepNode> nodes) : IDisposable
{
    public IReadOnlyList<StepNode> Nodes { get; } = nodes;

    public void Dispose()
    {
        foreach (var n in Nodes) n.Shape?.Dispose();
    }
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
