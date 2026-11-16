using System.Numerics;

namespace Unicomp.Core.Mechanics;

/// <summary>
/// La impresora de las piezas FDM: cama (mm), borde libre, separación entre piezas, y el caudal medio y los segundos por capa con que se
/// estima el tiempo. Por defecto, la Creality Hi de las monedas (chasis_impreso/exportar.py: 260 × 260 × 300, 10 mm, 10 mm³/s y 2,5 s por capa).
/// </summary>
public sealed record PrinterSettings(string Name = "Creality Hi", double BedWidth = 260, double BedDepth = 260, double MaxHeight = 300,
    double Margin = 10, double Spacing = 6, double Flow = 10, double SecondsPerLayer = 2.5)
{
    // Lo que da la probeta de calibración (diseno-cad.md §9, ronda C7); sin calibrar, los valores de partida de la tabla de §9.

    /// <summary>Diámetro de la boquilla (mm): las paredes de menos de dos boquillas avisan y las de menos de una no se imprimen.</summary>
    public double Nozzle { get; init; } = 0.4;
    /// <summary>Voladizo máximo sin soporte, en grados desde la vertical (45 por defecto; la probeta lo mide).</summary>
    public double OverhangAngle { get; init; } = 45;
    /// <summary>Puente más largo que sale bien sin soporte (mm), apoyado en sus dos extremos.</summary>
    public double MaxBridge { get; init; } = 10;
    /// <summary>Lo que un voladizo puede salir de su apoyo sin soporte (mm): las zonas más cortas no lo piden (convención de las monedas: 5 mm).</summary>
    public double ShortOverhang { get; init; } = 5;
    /// <summary>Holgura radial de un ajuste que desliza o gira (mm): la variable «holgura» de las piezas modeladas.</summary>
    public double SlidingFit { get; init; } = 0.2;
    /// <summary>Lo que se agranda el radio de un agujero para que una pieza metálica entre a presión (mm): «apriete» (608 en H7 impreso: +0,1 a +0,2 en el diámetro).</summary>
    public double PressFit { get; init; } = 0.05;
    /// <summary>Holgura radial de una rosca impresa (mm): «holgura_rosca» (0,2 a 0,3 sin calibrar).</summary>
    public double ThreadClearance { get; init; } = 0.25;
    /// <summary>Fecha de la última calibración con la probeta («2026-11-16»); null: valores de partida.</summary>
    public string? Calibrated { get; init; }
}

/// <summary>Masa y tiempo estimados de una pieza impresa (±30 % en el tiempo: el laminador da el bueno).</summary>
public readonly record struct PrintEstimate(double Grams, double Minutes, double SolidGrams);

/// <summary>
/// Material FDM con orientación, relleno y perímetros (diseno-mecanica.md §3, ronda M2.3). Los admisibles son los de esfuerzos.py de
/// las monedas: la resistencia entre capas (Z) entre 3 para cargas cortas y entre 6 para las sostenidas (fluencia): 10 y 5 MPa en PLA;
/// la uña de un remache impreso trabaja entre capas y toma 0,6 de eso. Un material sin dato entre capas lo toma del PLA en proporción
/// a su resistencia en el plano. La masa es cáscara (perímetros y tapas) más el relleno del núcleo, como exportar.py.
/// </summary>
public static class Fdm
{
    public const double ShortFactor = 3, SustainedFactor = 6, ClawFactor = 0.6;
    private const double PlaInPlane = 50, PlaInterlayer = 30, ExtrusionWidth = 0.42;

    /// <summary>Resistencia entre capas en MPa: SuZ, o SyZ, o la del plano por 30/50 (la proporción del PLA).</summary>
    public static double InterlayerStrength(Material m)
    {
        ArgumentNullException.ThrowIfNull(m);
        return m.SuZ ?? m.SyZ ?? (m.Su ?? m.Sy ?? throw new KeyNotFoundException($"{m.Name} no tiene resistencia.")) * PlaInterlayer / PlaInPlane;
    }

    /// <summary>Admisible en MPa: corto (Z/3) o sostenido (Z/6); <paramref name="claw"/> es la uña de un remache (× 0,6).</summary>
    public static double Allowable(Material m, LoadDuration duration, bool claw = false) =>
        InterlayerStrength(m) / (duration == LoadDuration.Sustained ? SustainedFactor : ShortFactor) * (claw ? ClawFactor : 1);

    /// <summary>Temperatura máxima de un plástico cargado (°C): la del material o 45 (la del PLA en esfuerzos.py).</summary>
    public static double MaxLoadedTemperature(Material m)
    {
        ArgumentNullException.ThrowIfNull(m);
        return m.MaxLoadedTemperature ?? 45;
    }

    /// <summary>Giro que lleva la dirección de construcción (en el marco de la pieza) a +z de la cama.</summary>
    public static Quaternion ToBed(System.Numerics.Vector3 buildDirection)
    {
        var d = buildDirection.LengthSquared() > 1e-12f ? System.Numerics.Vector3.Normalize(buildDirection) : System.Numerics.Vector3.UnitZ;
        float dot = System.Numerics.Vector3.Dot(d, System.Numerics.Vector3.UnitZ);
        if (dot > 1 - 1e-6f) return Quaternion.Identity;
        if (dot < -1 + 1e-6f) return Quaternion.CreateFromAxisAngle(System.Numerics.Vector3.UnitX, MathF.PI);
        var axis = System.Numerics.Vector3.Normalize(System.Numerics.Vector3.Cross(d, System.Numerics.Vector3.UnitZ));
        return Quaternion.CreateFromAxisAngle(axis, MathF.Acos(dot));
    }

    /// <summary>La malla como va en la cama: girada para que construya en +z, centrada en x e y y apoyada en z = 0 (cama() de exportar.py).</summary>
    public static PartMesh OnBed(PartMesh mesh, PrintSettings? print)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        var d = print?.BuildDirection is { } b ? new System.Numerics.Vector3(b.X, b.Y, b.Z) : System.Numerics.Vector3.UnitZ;
        return mesh.OnBed(d, static (m, dir) =>
        {
            var turned = m.Transformed(Matrix4x4.CreateFromQuaternion(ToBed(dir)));
            var c = (turned.Min + turned.Max) / 2;
            return turned.Transformed(Matrix4x4.CreateTranslation(-c.X, -c.Y, -turned.Min.Z));
        });
    }

    /// <summary>
    /// Gramos y minutos (exportar.py, masa_tiempo): cáscara = min(V, A·perímetros·0,42·0,5 + A·0,5·4·capa·0,5); volumen extruido = cáscara +
    /// relleno × (V − cáscara); tiempo = extruido / caudal + alto / capa × s por capa. La malla tiene que estar como va en la cama.
    /// </summary>
    public static PrintEstimate Estimate(PartMesh bedMesh, PrintSettings print, double density, PrinterSettings printer)
    {
        ArgumentNullException.ThrowIfNull(bedMesh);
        ArgumentNullException.ThrowIfNull(print);
        ArgumentNullException.ThrowIfNull(printer);
        double vol = Math.Abs(bedMesh.Volume), area = bedMesh.Area, height = bedMesh.Size.Z;
        double shell = Math.Min(vol, area * print.Perimeters * ExtrusionWidth * 0.5 + area * 0.5 * 4 * print.LayerHeight * 0.5);
        double extruded = shell + print.Infill / 100 * (vol - shell);
        double gcm3 = density / 1000;
        return new PrintEstimate(extruded / 1000 * gcm3, (extruded / printer.Flow + height / print.LayerHeight * printer.SecondsPerLayer) / 60, vol / 1000 * gcm3);
    }
}
