// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Mechanics;
using System.Text.Json.Serialization;
using Unicomp.Core.Serialization;

namespace Unicomp.Core.Meshes;

public sealed record PbrSurface
{
    public string Name { get; init; } = "Material";
    public float[] BaseColor { get; init; } = [.8f, .8f, .8f, 1];
    public float Metallic { get; init; }
    public float Roughness { get; init; } = .5f;
    public float[] Emission { get; init; } = [0, 0, 0];
    public string? ColorTextureFile { get; init; }
    public string? NormalTextureFile { get; init; }
    public string? MetallicRoughnessTextureFile { get; init; }
    public string? EmissionTextureFile { get; init; }
    [JsonIgnore] public byte[]? ColorTexture { get; init; }
    [JsonIgnore] public byte[]? NormalTexture { get; init; }
    [JsonIgnore] public byte[]? MetallicRoughnessTexture { get; init; }
    [JsonIgnore] public byte[]? EmissionTexture { get; init; }

    public IEnumerable<string> TextureFiles() => new[] { ColorTextureFile, NormalTextureFile, MetallicRoughnessTextureFile, EmissionTextureFile }.OfType<string>();

    public PbrSurface Intern(Dictionary<string, byte[]> files)
    {
        if (ColorTexture is null && NormalTexture is null && MetallicRoughnessTexture is null && EmissionTexture is null) return this;
        Validate();
        return this with
        {
            ColorTextureFile = ColorTexture is { } color ? ProjectAssets.Add(files, color, "png") : ColorTextureFile,
            NormalTextureFile = NormalTexture is { } normal ? ProjectAssets.Add(files, normal, "png") : NormalTextureFile,
            MetallicRoughnessTextureFile = MetallicRoughnessTexture is { } metal ? ProjectAssets.Add(files, metal, "png") : MetallicRoughnessTextureFile,
            EmissionTextureFile = EmissionTexture is { } emission ? ProjectAssets.Add(files, emission, "png") : EmissionTextureFile,
            ColorTexture = null, NormalTexture = null, MetallicRoughnessTexture = null, EmissionTexture = null,
        };
    }

    public PbrSurface Resolve(IReadOnlyDictionary<string, byte[]> files)
    {
        if (ColorTextureFile is null && NormalTextureFile is null && MetallicRoughnessTextureFile is null && EmissionTextureFile is null) return this;
        return this with
        {
            ColorTexture = ColorTextureFile is { } color ? files.GetValueOrDefault(color) : ColorTexture,
            NormalTexture = NormalTextureFile is { } normal ? files.GetValueOrDefault(normal) : NormalTexture,
            MetallicRoughnessTexture = MetallicRoughnessTextureFile is { } metal ? files.GetValueOrDefault(metal) : MetallicRoughnessTexture,
            EmissionTexture = EmissionTextureFile is { } emission ? files.GetValueOrDefault(emission) : EmissionTexture,
        };
    }

    public void Validate()
    {
        if (BaseColor is not { Length: 4 } || Emission is not { Length: 3 }
            || BaseColor.Concat(Emission).Append(Metallic).Append(Roughness).Any(v => !float.IsFinite(v) || v < 0 || v > 1))
            throw new InvalidDataException("El material PBR requiere factores finitos entre 0 y 1.");
        foreach (string file in TextureFiles())
            if (!ProjectAssets.IsValid(file) || !file.EndsWith(".png", StringComparison.Ordinal)) throw new InvalidDataException($"Referencia de textura no válida: «{file}».");
        foreach (byte[]? texture in new[] { ColorTexture, NormalTexture, MetallicRoughnessTexture, EmissionTexture })
            if (texture is not null) ProjectAssets.Validate(texture, "png");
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
