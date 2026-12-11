// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Numerics;
using System.Text.Json.Serialization;
using Unicomp.Core.Serialization;

namespace Unicomp.Core.Meshes;

public enum LightKind { Point, Spot, Area, Sun }

public sealed record SceneLight
{
    public LightKind Kind { get; init; } = LightKind.Sun;
    public float[] Position { get; init; } = [0, .15f, .15f];
    public float[] Direction { get; init; } = [0, -1, -1];
    public float[] Color { get; init; } = [1, 1, 1];
    public float Energy { get; init; } = 1;
    public float Size { get; init; } = .05f;
    public float ConeDegrees { get; init; } = 60;

    public void Validate()
    {
        if (!Enum.IsDefined(Kind) || Position is not { Length: 3 } || Direction is not { Length: 3 } || Color is not { Length: 3 }
            || Position.Concat(Direction).Concat(Color).Append(Energy).Append(Size).Append(ConeDegrees).Any(v => !float.IsFinite(v))
            || Energy < 0 || Size <= 0 || ConeDegrees <= 0 || ConeDegrees >= 179 || Color.Any(c => c < 0 || c > 1)
            || new Vector3(Direction[0], Direction[1], Direction[2]).LengthSquared() < 1e-12f)
            throw new InvalidDataException("Luz inválida: revisa posición, dirección, color, potencia, tamaño y cono.");
    }
}

public sealed record SceneLighting
{
    public static SceneLighting Studio { get; } = new()
    {
        // 1,8 de difuso anterior = 2 × energía × (1 - 0,04) / pi.
        Lights = [new() { Direction = [-.5f, -1, -.7f], Energy = 2.945243f, Size = .05f }],
        Ambient = .8f,
    };

    public List<SceneLight> Lights { get; init; } = [new()];
    public bool Shadows { get; init; } = true;
    public string? HdriFile { get; init; }
    [JsonIgnore] public byte[]? Hdri { get; init; }
    public float Ambient { get; init; } = .2f;
    public float[]? Camera { get; init; }

    public SceneLighting Intern(Dictionary<string, byte[]> files)
    {
        if (Hdri is null) return this;
        Validate();
        return this with { HdriFile = ProjectAssets.Add(files, Hdri, "hdr"), Hdri = null };
    }

    public SceneLighting Resolve(IReadOnlyDictionary<string, byte[]> files) =>
        HdriFile is null ? this : this with { Hdri = files.GetValueOrDefault(HdriFile) };

    public void Validate()
    {
        if (HdriFile is not null && (!ProjectAssets.IsValid(HdriFile) || !HdriFile.EndsWith(".hdr", StringComparison.Ordinal)))
            throw new InvalidDataException($"Referencia HDRI no válida: «{HdriFile}».");
        if (Lights is null || Lights.Contains(null!) || Lights.Count > 4 || !float.IsFinite(Ambient) || Ambient < 0 || Ambient > 10
            || Hdri is { Length: > 8_388_608 } || Camera is not null && (Camera.Length != 7 || Camera.Any(v => !float.IsFinite(v))))
            throw new InvalidDataException("Escena inválida: hasta cuatro luces y HDRI de hasta 8 MB.");
        foreach (var light in Lights) light.Validate();
        if (Hdri is not null) _ = RadianceImage.Read(Hdri);
    }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(SceneLighting))]
internal sealed partial class SceneLightingJsonContext : JsonSerializerContext;
