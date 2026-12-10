using Unicomp.Core.Mechanics;

namespace Unicomp.Core.Meshes;

public sealed record PbrSurface
{
    public string Name { get; init; } = "Material";
    public float[] BaseColor { get; init; } = [.8f, .8f, .8f, 1];
    public float Metallic { get; init; }
    public float Roughness { get; init; } = .5f;
    public float[] Emission { get; init; } = [0, 0, 0];
    public byte[]? ColorTexture { get; init; }
    public byte[]? NormalTexture { get; init; }
    public byte[]? MetallicRoughnessTexture { get; init; }
    public byte[]? EmissionTexture { get; init; }

    public void Validate()
    {
        if (BaseColor is not { Length: 4 } || Emission is not { Length: 3 }
            || BaseColor.Concat(Emission).Append(Metallic).Append(Roughness).Any(v => !float.IsFinite(v) || v < 0 || v > 1))
            throw new InvalidDataException("El material PBR requiere factores finitos entre 0 y 1.");
        foreach (byte[]? texture in new[] { ColorTexture, NormalTexture, MetallicRoughnessTexture, EmissionTexture })
            if (texture is not null && (texture.Length > 8 << 20 || texture.Length < 8 || !texture.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })))
                throw new InvalidDataException("Las texturas deben ser PNG de hasta 8 MB.");
    }

    public static PbrSurface ForMaterial(string? id)
    {
        var color = MechanicsMesh.ColorOf(id);
        return new() { Name = id ?? "Material", BaseColor = [color.X, color.Y, color.Z, color.W],
            Metallic = id is "acero" or "aluminio" ? 1 : 0, Roughness = id is "pla-fdm" or "abs-fdm" ? .6f : .45f };
    }

    public PbrSurface Copy() => this with { BaseColor = BaseColor.ToArray(), Emission = Emission.ToArray(), ColorTexture = ColorTexture?.ToArray(),
        NormalTexture = NormalTexture?.ToArray(), MetallicRoughnessTexture = MetallicRoughnessTexture?.ToArray(), EmissionTexture = EmissionTexture?.ToArray() };
}
