using System.Numerics;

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
            for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                Vector3 n = Direction((x + 0.5f) / w, (y + 0.5f) / h);
                Vector3 tangent = Vector3.Normalize(Vector3.Cross(MathF.Abs(n.Y) < .99f ? Vector3.UnitY : Vector3.UnitX, n));
                Vector3 bitangent = Vector3.Cross(n, tangent);
                Vector4 sum = default; float total = 0;
                for (int s = 0; s < 64; s++)
                {
                    Vector2 u = FinalSampling.Offset(s) + new Vector2(.5f);
                    float phi = 2 * MathF.PI * u.X;
                    float cos = MathF.Sqrt((1 - u.Y) / (1 + (a * a - 1) * u.Y));
                    float sin = MathF.Sqrt(1 - cos * cos);
                    Vector3 half = tangent * (sin * MathF.Cos(phi)) + bitangent * (sin * MathF.Sin(phi)) + n * cos;
                    Vector3 l = 2 * Vector3.Dot(n, half) * half - n;
                    float dot = MathF.Max(0, Vector3.Dot(n, l));
                    sum += Sample(l) * dot; total += dot;
                }
                filtered[y * w + x] = sum / MathF.Max(total, .001f);
            }
            levels.Add(filtered);
        }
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
