using Unicomp.Core.Cad.Kernel;

namespace Unicomp.Core.Tests.Cad;

/// <summary>Prueba contra unicomp_occt.dll: si el kernel no está compilado (build\compilar-occt.ps1), xUnit la da por omitida, no por superada.</summary>
public sealed class OcctFactAttribute : FactAttribute
{
    public OcctFactAttribute() => Skip = Kernel.Missing;
}

/// <summary>Teoría contra unicomp_occt.dll, omitida si no está.</summary>
public sealed class OcctTheoryAttribute : TheoryAttribute
{
    public OcctTheoryAttribute() => Skip = Kernel.Missing;
}

/// <summary>Prueba contra manifoldc.dll, omitida si no está.</summary>
public sealed class ManifoldFactAttribute : FactAttribute
{
    public ManifoldFactAttribute() => Skip = MeshSolid.Availability();
}

internal static class Kernel
{
    private static readonly Lazy<(OcctKernel? Kernel, string? Reason)> Loaded = new(() => (OcctKernel.TryCreate(out string? reason), reason));

    public static string? Missing => Loaded.Value.Reason;

    public static OcctKernel Occt => Loaded.Value.Kernel ?? throw new InvalidOperationException(Missing);
}
