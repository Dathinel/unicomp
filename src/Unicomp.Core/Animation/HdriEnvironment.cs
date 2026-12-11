// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Numerics;
using Unicomp.Core.Meshes;

namespace Unicomp.Core.Animation;

/// <summary>HDRI latitud-longitud en luz lineal, SH de irradiancia y prefiltro GGX. Sin archivos ni dispositivo.</summary>
public sealed class HdriEnvironment
{
    public int Width { get; }
    public int Height { get; }
    public IReadOnlyList<Vector4[]> Levels { get; }
    public Vector4[] Irradiance { get; } = new Vector4[9];

    public HdriEnvironment(int width, int height, ReadOnlySpan<Vector4> pixels)
    {
        if (width < 2 || height < 2 || width > 2048 || height > 1024 || pixels.Length != checked(width * height))
            throw new ArgumentException("Dimensiones de HDRI no válidas.", nameof(pixels));
        foreach (var pixel in pixels)
            if (!float.IsFinite(pixel.X + pixel.Y + pixel.Z) || pixel.X < 0 || pixel.Y < 0 || pixel.Z < 0)
                throw new ArgumentException("El HDRI debe contener radiancia lineal finita y positiva.", nameof(pixels));
        Width = width; Height = height;
        var levels = new List<Vector4[]> { pixels.ToArray() };
        Levels = levels;
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            Vector3 direction = Direction((x + 0.5f) / width, (y + 0.5f) / height);
            float weight = MathF.Sin((y + 0.5f) / height * MathF.PI) * 2 * MathF.PI * MathF.PI / (width * height);
            float[] basis = Basis(direction);
            for (int k = 0; k < 9; k++) Irradiance[k] += pixels[y * width + x] * (basis[k] * weight * (k == 0 ? 1 : k < 4 ? 2f / 3 : 0.25f));
        }
        int count = 1 + (int)MathF.Log2(Math.Max(width, height));
        for (int level = 1; level < count; level++)
        {
            int w = Math.Max(1, width >> level), h = Math.Max(1, height >> level);
            var filtered = new Vector4[w * h];
            float roughness = (float)level / (count - 1), a = roughness * roughness;
            var halfSamples = new Vector3[64];
            for (int s = 0; s < halfSamples.Length; s++)
            {
                Vector2 u = FinalSampling.Offset(s) + new Vector2(.5f);
                float phi = 2 * MathF.PI * u.X;
                float cos = MathF.Sqrt((1 - u.Y) / (1 + (a * a - 1) * u.Y));
                float sin = MathF.Sqrt(1 - cos * cos);
                halfSamples[s] = new(sin * MathF.Cos(phi), sin * MathF.Sin(phi), cos);
            }
            for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                Vector3 n = Direction((x + 0.5f) / w, (y + 0.5f) / h);
                Vector3 tangent = Vector3.Normalize(Vector3.Cross(MathF.Abs(n.Y) < .99f ? Vector3.UnitY : Vector3.UnitX, n));
                Vector3 bitangent = Vector3.Cross(n, tangent);
                Vector4 sum = default; float total = 0;
                for (int s = 0; s < 64; s++)
                {
                    Vector3 sample = halfSamples[s];
                    Vector3 half = tangent * sample.X + bitangent * sample.Y + n * sample.Z;
                    Vector3 l = 2 * Vector3.Dot(n, half) * half - n;
                    float dot = MathF.Max(0, Vector3.Dot(n, l));
                    sum += Sample(l) * dot; total += dot;
                }
                filtered[y * w + x] = sum / MathF.Max(total, .001f);
            }
            levels.Add(filtered);
        }
    }

    public static HdriEnvironment Uniform(float value)
    {
        var pixel = new Vector4(value, value, value, 1);
        var map = new HdriEnvironment(2, 2, [pixel, pixel, pixel, pixel]);
        Array.Clear(map.Irradiance);
        map.Irradiance[0] = pixel / .282095f;
        return map;
    }

    public static HdriEnvironment FromRadiance(RadianceImage image, int maxWidth = 512)
    {
        ArgumentNullException.ThrowIfNull(image);
        if (maxWidth is < 2 or > 2048) throw new ArgumentOutOfRangeException(nameof(maxWidth));
        if (image.Width < 1 || image.Height < 1 || image.Width > 4096 || image.Height > 2048
            || image.Pixels is null || image.Pixels.Length != image.Width * image.Height * 4)
            throw new ArgumentException("Dimensiones de Radiance no válidas.", nameof(image));
        int scale = Math.Max(1, Math.Max((image.Width + maxWidth - 1) / maxWidth, (image.Height + maxWidth / 2 - 1) / (maxWidth / 2)));
        int width = Math.Max(2, image.Width / scale), height = Math.Max(2, image.Height / scale);
        var pixels = new Vector4[width * height];
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            int x0 = x * image.Width / width, x1 = Math.Max(x0 + 1, (x + 1) * image.Width / width);
            int y0 = y * image.Height / height, y1 = Math.Max(y0 + 1, (y + 1) * image.Height / height);
            Vector3 sum = default;
            for (int sy = y0; sy < y1; sy++)
            for (int sx = x0; sx < x1; sx++)
            {
                int i = (sy * image.Width + sx) * 4;
                var pixel = new Vector3(image.Pixels[i], image.Pixels[i + 1], image.Pixels[i + 2]);
                if (!float.IsFinite(pixel.X + pixel.Y + pixel.Z) || Vector3.Min(pixel, Vector3.Zero) != Vector3.Zero)
                    throw new ArgumentException("Radiancia no válida.", nameof(image));
                sum += pixel;
            }
            pixels[y * width + x] = new(sum / ((x1 - x0) * (y1 - y0)), 1);
        }
        var result = new HdriEnvironment(width, height, pixels);
        if (pixels.All(p => p == pixels[0]))
        {
            Array.Clear(result.Irradiance);
            result.Irradiance[0] = pixels[0] / .282095f;
        }
        return result;
    }

    public Vector4 Sample(Vector3 direction)
    {
        direction = Vector3.Normalize(direction);
        float u = MathF.Atan2(direction.Z, direction.X) / (2 * MathF.PI) + .5f;
        float v = MathF.Acos(Math.Clamp(direction.Y, -1, 1)) / MathF.PI;
        int x = Math.Clamp((int)(u * Width), 0, Width - 1), y = Math.Clamp((int)(v * Height), 0, Height - 1);
        return Levels[0][y * Width + x];
    }

    public static Vector3 Direction(float u, float v) => new(MathF.Cos((u - .5f) * 2 * MathF.PI) * MathF.Sin(v * MathF.PI), MathF.Cos(v * MathF.PI), MathF.Sin((u - .5f) * 2 * MathF.PI) * MathF.Sin(v * MathF.PI));
    public static float[] Basis(Vector3 n) => [.282095f, .488603f * n.Y, .488603f * n.Z, .488603f * n.X, 1.092548f * n.X * n.Y, 1.092548f * n.Y * n.Z, .315392f * (3 * n.Z * n.Z - 1), 1.092548f * n.X * n.Z, .546274f * (n.X * n.X - n.Y * n.Y)];

    public static HdriEnvironment Studio()
    {
        const int width = 128, height = 64;
        var pixels = new Vector4[width * height];
        Vector3 key = Vector3.Normalize(new(-.5f, 1, .7f));
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            Vector3 d = Direction((x + .5f) / width, (y + .5f) / height);
            Vector3 sky = Vector3.Lerp(new(.08f, .07f, .055f), new(.4f, .5f, .7f), Math.Clamp(d.Y * .5f + .5f, 0, 1));
            sky += new Vector3(5, 4.5f, 3.8f) * MathF.Pow(MathF.Max(0, Vector3.Dot(d, key)), 80);
            pixels[y * width + x] = new(sky, 1);
        }
        return new(width, height, pixels);
    }

    public static Vector2[] IntegrateBrdf(int size = 64)
    {
        if (size is < 2 or > 256) throw new ArgumentOutOfRangeException(nameof(size));
        var table = new Vector2[size * size];
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            float ndv = (x + .5f) / size, roughness = (y + .5f) / size;
            var v = new Vector3(MathF.Sqrt(1 - ndv * ndv), 0, ndv);
            float a = roughness * roughness, k = a / 2;
            Vector2 sum = default;
            for (int s = 0; s < 64; s++)
            {
                Vector2 u = FinalSampling.Offset(s) + new Vector2(.5f);
                float cos = MathF.Sqrt((1 - u.Y) / (1 + (a * a - 1) * u.Y));
                float sin = MathF.Sqrt(1 - cos * cos), phi = 2 * MathF.PI * u.X;
                var h = new Vector3(sin * MathF.Cos(phi), sin * MathF.Sin(phi), cos);
                Vector3 l = 2 * Vector3.Dot(v, h) * h - v;
                float ndl = MathF.Max(0, l.Z), vdh = MathF.Max(0, Vector3.Dot(v, h));
                if (ndl <= 0) continue;
                float geometry = ndv / (ndv * (1 - k) + k) * ndl / (ndl * (1 - k) + k);
                float visibility = geometry * vdh / MathF.Max(h.Z * ndv, .00001f);
                float fresnel = MathF.Pow(1 - vdh, 5);
                sum += new Vector2(1 - fresnel, fresnel) * visibility;
            }
            table[y * size + x] = sum / 64;
        }
        return table;
    }
}
