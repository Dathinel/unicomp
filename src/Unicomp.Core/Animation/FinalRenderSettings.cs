// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Numerics;

namespace Unicomp.Core.Animation;

public sealed record FinalRenderSettings
{
    public int Samples { get; init; } = 64;
    public float Exposure { get; init; }
    public float EnvironmentStrength { get; init; } = 1;
    public float EnvironmentRotation { get; init; }
    public bool Shadows { get; init; } = true;
    public bool AmbientOcclusion { get; init; } = true;
    public bool ShadowPlane { get; init; } = true;
    public float GroundY { get; init; } = -0.005f;
    public bool Transparent { get; init; } = true;

    public void Validate()
    {
        if (Samples is < 1 or > 64) throw new ArgumentOutOfRangeException(nameof(Samples));
        if (!float.IsFinite(Exposure) || MathF.Abs(Exposure) > 10) throw new ArgumentOutOfRangeException(nameof(Exposure));
        if (!float.IsFinite(EnvironmentStrength) || EnvironmentStrength is < 0 or > 16) throw new ArgumentOutOfRangeException(nameof(EnvironmentStrength));
        if (!float.IsFinite(EnvironmentRotation)) throw new ArgumentOutOfRangeException(nameof(EnvironmentRotation));
        if (!float.IsFinite(GroundY)) throw new ArgumentOutOfRangeException(nameof(GroundY));
    }
}

/// <summary>Secuencia determinista, sin reloj ni estado de dispositivo.</summary>
public static class FinalSampling
{
    public static Vector2 Offset(int sample)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(sample);
        return new Vector2(Halton(sample + 1, 2), Halton(sample + 1, 3)) - new Vector2(0.5f);
    }

    private static float Halton(int index, int radix)
    {
        float value = 0, fraction = 1;
        while (index > 0) { fraction /= radix; value += fraction * (index % radix); index /= radix; }
        return value;
    }

    public static Matrix4x4 Jitter(Matrix4x4 projection, Vector2 offset, int width, int height) =>
        projection * Matrix4x4.CreateTranslation(2 * offset.X / width, -2 * offset.Y / height, 0);
}

/// <summary>Promedio incremental en luz lineal y alfa premultiplicada; AgX se aplica al resolver.</summary>
public static class FinalAccumulation
{
    public const string Shader = "float4 AccumulateLinear(float4 previous, float4 sample, float weight) { return lerp(previous, sample, weight); }";
    public static float Weight(int completedSamples)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(completedSamples);
        return 1f / completedSamples;
    }

    public static Vector4 Add(Vector4 previous, Vector4 sample, int completedSamples) =>
        Vector4.Lerp(previous, sample, Weight(completedSamples));
}
