// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Numerics;
using Vec3 = System.Numerics.Vector3;

namespace Unicomp.Core.Camera;

/// <summary>
/// Pinta la escena que ve una cámara virtual (§6.1) con un rasterizador propio en CPU: el mismo sombreado de <c>Model.hlsl</c> (color de
/// vértice por el tinte por «0,3 + 0,7·|n·L|»), z-buffer con interpolación correcta en perspectiva y submuestreo para los bordes; después
/// la distorsión de la lente por remapeo, el ruido del sensor y, para el MJPEG, la compresión JPEG. Determinista: el mismo cuadro da los
/// mismos bytes. No toca la GPU ni WinUI, así que se prueba en las pruebas de Core y no compite con la ventana por el dispositivo D3D.
/// </summary>
public sealed class CameraRenderer(CameraSpec spec)
{
    private const float NearMeters = 0.002f;
    private const int BandRows = 16;
    private static readonly Vec3 Light = Vec3.Normalize(new Vec3(-0.5f, -1f, -0.7f));

    public CameraSpec Spec { get; } = spec;

    /// <summary>El color de lo que no tapa ninguna malla (la mesa).</summary>
    public Vec3 Background { get; set; } = new(0.45f, 0.45f, 0.47f);

    /// <summary>Hilos del reparto por bandas (2: la tanda comparte el equipo).</summary>
    public int Threads { get; set; } = 2;

    /// <summary>Un cuadro como RGB entrelazado de <c>Width × Height × 3</c> bytes; <paramref name="frame"/> da la semilla del ruido.</summary>
    public byte[] RenderRgb(IReadOnlyList<RenderItem> items, CameraPose pose, long frame = 0)
    {
        ArgumentNullException.ThrowIfNull(items);
        int w = Spec.Width, h = Spec.Height, s = Math.Max(1, Spec.Supersample);
        // Con distorsión, la imagen sin distorsionar necesita más campo que el sensor: se pinta un lienzo con margen.
        int marginX = 0, marginY = 0;
        if (Spec.HasDistortion)
        {
            double maxX = w / 2.0, maxY = h / 2.0;
            for (int k = 0; k <= 64; k++)
            {
                double t = k / 64.0;
                foreach (var (u, v) in new[] { (t * w, 0.0), (t * w, (double)h), (0.0, t * h), ((double)w, t * h) })
                {
                    var (xu, yu) = Spec.Undistort((u - w / 2.0) / Spec.Fx, (v - h / 2.0) / Spec.Fy);
                    maxX = Math.Max(maxX, Math.Abs(xu) * Spec.Fx);
                    maxY = Math.Max(maxY, Math.Abs(yu) * Spec.Fy);
                }
            }

            (marginX, marginY) = ((int)Math.Ceiling(maxX - w / 2.0) + 2, (int)Math.Ceiling(maxY - h / 2.0) + 2);
        }

        int cw = w + 2 * marginX, ch = h + 2 * marginY;
        var canvas = new float[cw * ch * 3];
        var triangles = Project(items, pose, s, cw, ch);
        int bands = (ch + BandRows - 1) / BandRows;
        Parallel.For(0, bands, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Threads) }, band => RasterizeBand(triangles, band, s, cw, ch, canvas));
        var rgb = new byte[w * h * 3];
        bool noisy = Spec.ReadNoise > 0 || Spec.ShotNoise > 0;
        var random = new Xorshift((ulong)(frame * 2654435761L + 88172645463325252L));
        double exposure = Spec.Exposure * 255;
        for (int j = 0; j < h; j++)
        {
            for (int i = 0; i < w; i++)
            {
                int o = (j * w + i) * 3;
                double r, g, b;
                if (Spec.HasDistortion)
                {
                    // Remapeo: el píxel de la imagen real sale del punto sin distorsión que la lente le manda (interpolación bilineal).
                    var (xu, yu) = Spec.Undistort((i + 0.5 - w / 2.0) / Spec.Fx, (j + 0.5 - h / 2.0) / Spec.Fy);
                    (r, g, b) = Bilinear(canvas, cw, ch, cw / 2.0 + xu * Spec.Fx - 0.5, ch / 2.0 + yu * Spec.Fy - 0.5);
                }
                else
                {
                    int at = ((j + marginY) * cw + i + marginX) * 3;
                    (r, g, b) = (canvas[at], canvas[at + 1], canvas[at + 2]);
                }

                r *= exposure;
                g *= exposure;
                b *= exposure;
                if (noisy)
                {
                    r += random.Gauss() * Math.Sqrt(Spec.ReadNoise * Spec.ReadNoise + Spec.ShotNoise * Math.Max(r, 0));
                    g += random.Gauss() * Math.Sqrt(Spec.ReadNoise * Spec.ReadNoise + Spec.ShotNoise * Math.Max(g, 0));
                    b += random.Gauss() * Math.Sqrt(Spec.ReadNoise * Spec.ReadNoise + Spec.ShotNoise * Math.Max(b, 0));
                }

                rgb[o] = (byte)Math.Clamp(Math.Round(r), 0, 255);
                rgb[o + 1] = (byte)Math.Clamp(Math.Round(g), 0, 255);
                rgb[o + 2] = (byte)Math.Clamp(Math.Round(b), 0, 255);
            }
        }

        return rgb;
    }

    /// <summary>El cuadro ya comprimido (lo que sirve el MJPEG).</summary>
    public byte[] RenderJpeg(IReadOnlyList<RenderItem> items, CameraPose pose, long frame = 0) =>
        JpegEncoder.Encode(RenderRgb(items, pose, frame), Spec.Width, Spec.Height, Spec.JpegQuality);

    private static (double R, double G, double B) Bilinear(float[] canvas, int cw, int ch, double x, double y)
    {
        int x0 = (int)Math.Floor(x), y0 = (int)Math.Floor(y);
        double fx = x - x0, fy = y - y0;
        int a = (Math.Clamp(y0, 0, ch - 1) * cw + Math.Clamp(x0, 0, cw - 1)) * 3, b = (Math.Clamp(y0, 0, ch - 1) * cw + Math.Clamp(x0 + 1, 0, cw - 1)) * 3;
        int c = (Math.Clamp(y0 + 1, 0, ch - 1) * cw + Math.Clamp(x0, 0, cw - 1)) * 3, d = (Math.Clamp(y0 + 1, 0, ch - 1) * cw + Math.Clamp(x0 + 1, 0, cw - 1)) * 3;
        double w00 = (1 - fx) * (1 - fy), w10 = fx * (1 - fy), w01 = (1 - fx) * fy, w11 = fx * fy;
        return (canvas[a] * w00 + canvas[b] * w10 + canvas[c] * w01 + canvas[d] * w11,
            canvas[a + 1] * w00 + canvas[b + 1] * w10 + canvas[c + 1] * w01 + canvas[d + 1] * w11,
            canvas[a + 2] * w00 + canvas[b + 2] * w10 + canvas[c + 2] * w01 + canvas[d + 2] * w11);
    }

    /// <summary>Un triángulo ya en el lienzo submuestreado: posiciones de pantalla, 1/z y el color de cada vértice entre z.</summary>
    private struct Tri
    {
        public double X0, Y0, X1, Y1, X2, Y2;
        public double W0, W1, W2;
        public float R0, G0, B0, R1, G1, B1, R2, G2, B2;
        public int MinY, MaxY;
    }

    private List<Tri> Project(IReadOnlyList<RenderItem> items, CameraPose pose, int s, int cw, int ch)
    {
        var result = new List<Tri>();
        double fx = Spec.Fx * s, fy = Spec.Fy * s, cx = cw * s / 2.0, cy = ch * s / 2.0;
        var right = pose.Right;
        var up = pose.TrueUp;
        var forward = Vec3.Normalize(pose.Forward);
        Span<(Vec3 P, Vec3 C)> poly = stackalloc (Vec3, Vec3)[4];
        Span<(Vec3 P, Vec3 C)> input = stackalloc (Vec3, Vec3)[3];
        foreach (var item in items)
        {
            var mesh = item.Mesh;
            int count = mesh.Positions.Count;
            if (count == 0) continue;
            var camera = new Vec3[count];
            var colors = new Vec3[count];
            for (int i = 0; i < count; i++)
            {
                var world = Vec3.Transform(mesh.Positions[i], item.World);
                var d = world - pose.Position;
                camera[i] = new Vec3(Vec3.Dot(d, right), Vec3.Dot(d, up), Vec3.Dot(d, forward));
                var n = Vec3.TransformNormal(mesh.Normals[i], item.World);
                float length = n.Length();
                float shade = length < 1e-8f ? 1f : 0.3f + 0.7f * MathF.Abs(Vec3.Dot(n / length, Light));
                var c = mesh.Colors[i];
                colors[i] = new Vec3(c.X * item.Tint.X, c.Y * item.Tint.Y, c.Z * item.Tint.Z) * shade;
            }

            for (int t = 0; t + 2 < mesh.Indices.Count; t += 3)
            {
                int a = (int)mesh.Indices[t], b = (int)mesh.Indices[t + 1], c = (int)mesh.Indices[t + 2];
                if (camera[a].Z <= NearMeters && camera[b].Z <= NearMeters && camera[c].Z <= NearMeters) continue;
                int n = 0;
                // Recorte contra el plano cercano (Sutherland–Hodgman): un triángulo da hasta cuatro vértices.
                (input[0], input[1], input[2]) = ((camera[a], colors[a]), (camera[b], colors[b]), (camera[c], colors[c]));
                for (int k = 0; k < 3; k++)
                {
                    var (p, q) = (input[k], input[(k + 1) % 3]);
                    bool pin = p.P.Z > NearMeters, qin = q.P.Z > NearMeters;
                    if (pin) poly[n++] = p;
                    if (pin != qin)
                    {
                        float f = (NearMeters - p.P.Z) / (q.P.Z - p.P.Z);
                        poly[n++] = (Vec3.Lerp(p.P, q.P, f), Vec3.Lerp(p.C, q.C, f));
                    }
                }

                for (int k = 1; k + 1 < n; k++) Add(result, poly[0], poly[k], poly[k + 1], fx, fy, cx, cy, cw * s, ch * s);
            }
        }

        return result;
    }

    private static void Add(List<Tri> list, (Vec3 P, Vec3 C) a, (Vec3 P, Vec3 C) b, (Vec3 P, Vec3 C) c, double fx, double fy, double cx, double cy, int width, int height)
    {
        var t = new Tri
        {
            X0 = cx + fx * a.P.X / a.P.Z, Y0 = cy - fy * a.P.Y / a.P.Z, W0 = 1.0 / a.P.Z,
            X1 = cx + fx * b.P.X / b.P.Z, Y1 = cy - fy * b.P.Y / b.P.Z, W1 = 1.0 / b.P.Z,
            X2 = cx + fx * c.P.X / c.P.Z, Y2 = cy - fy * c.P.Y / c.P.Z, W2 = 1.0 / c.P.Z,
            R0 = a.C.X, G0 = a.C.Y, B0 = a.C.Z, R1 = b.C.X, G1 = b.C.Y, B1 = b.C.Z, R2 = c.C.X, G2 = c.C.Y, B2 = c.C.Z,
        };
        double minY = Math.Min(t.Y0, Math.Min(t.Y1, t.Y2)), maxY = Math.Max(t.Y0, Math.Max(t.Y1, t.Y2));
        double minX = Math.Min(t.X0, Math.Min(t.X1, t.X2)), maxX = Math.Max(t.X0, Math.Max(t.X1, t.X2));
        if (maxY < 0 || minY > height || maxX < 0 || minX > width || !double.IsFinite(minY + maxY + minX + maxX)) return;
        (t.MinY, t.MaxY) = (Math.Max(0, (int)Math.Floor(minY)), Math.Min(height - 1, (int)Math.Ceiling(maxY)));
        list.Add(t);
    }

    private void RasterizeBand(List<Tri> triangles, int band, int s, int cw, int ch, float[] canvas)
    {
        int rows = Math.Min(BandRows, ch - band * BandRows);
        int sw = cw * s, sh = rows * s, top = band * BandRows * s;
        var depth = new float[sw * sh];
        var color = new float[sw * sh * 3];
        Array.Fill(depth, float.PositiveInfinity);
        for (int i = 0; i < sw * sh; i++)
        {
            color[i * 3] = Background.X;
            color[i * 3 + 1] = Background.Y;
            color[i * 3 + 2] = Background.Z;
        }

        int bottom = top + sh - 1;
        foreach (ref readonly var t in System.Runtime.InteropServices.CollectionsMarshal.AsSpan(triangles))
        {
            if (t.MaxY < top || t.MinY > bottom) continue;
            double area = (t.X1 - t.X0) * (t.Y2 - t.Y0) - (t.X2 - t.X0) * (t.Y1 - t.Y0);
            if (Math.Abs(area) < 1e-12) continue;
            double inv = 1 / area;
            double minX = Math.Min(t.X0, Math.Min(t.X1, t.X2)), maxX = Math.Max(t.X0, Math.Max(t.X1, t.X2));
            int x0 = Math.Max(0, (int)Math.Floor(minX - 0.5)), x1 = Math.Min(sw - 1, (int)Math.Ceiling(maxX - 0.5));
            for (int y = Math.Max(top, t.MinY); y <= Math.Min(bottom, t.MaxY); y++)
            {
                double py = y + 0.5;
                for (int x = x0; x <= x1; x++)
                {
                    double px = x + 0.5;
                    // Coordenadas baricéntricas en pantalla: l1 pesa al vértice 1, l2 al 2.
                    double l1 = ((px - t.X0) * (t.Y2 - t.Y0) - (t.X2 - t.X0) * (py - t.Y0)) * inv;
                    double l2 = ((t.X1 - t.X0) * (py - t.Y0) - (px - t.X0) * (t.Y1 - t.Y0)) * inv;
                    double l0 = 1 - l1 - l2;
                    if (l0 < 0 || l1 < 0 || l2 < 0) continue;
                    double w = l0 * t.W0 + l1 * t.W1 + l2 * t.W2;
                    float z = (float)(1 / w);
                    int at = (y - top) * sw + x;
                    if (z >= depth[at]) continue;
                    depth[at] = z;
                    // Interpolación con corrección de perspectiva: los atributos se promedian ponderados por 1/z.
                    double a0 = l0 * t.W0 * z, a1 = l1 * t.W1 * z, a2 = l2 * t.W2 * z;
                    color[at * 3] = (float)(a0 * t.R0 + a1 * t.R1 + a2 * t.R2);
                    color[at * 3 + 1] = (float)(a0 * t.G0 + a1 * t.G1 + a2 * t.G2);
                    color[at * 3 + 2] = (float)(a0 * t.B0 + a1 * t.B1 + a2 * t.B2);
                }
            }
        }

        float norm = 1f / (s * s);
        for (int j = 0; j < rows; j++)
        {
            for (int i = 0; i < cw; i++)
            {
                float r = 0, g = 0, b = 0;
                for (int sy = 0; sy < s; sy++)
                {
                    for (int sx = 0; sx < s; sx++)
                    {
                        int at = ((j * s + sy) * sw + i * s + sx) * 3;
                        r += Math.Clamp(color[at], 0f, 1f);
                        g += Math.Clamp(color[at + 1], 0f, 1f);
                        b += Math.Clamp(color[at + 2], 0f, 1f);
                    }
                }

                int o = ((band * BandRows + j) * cw + i) * 3;
                (canvas[o], canvas[o + 1], canvas[o + 2]) = (r * norm, g * norm, b * norm);
            }
        }
    }

    private struct Xorshift(ulong seed)
    {
        private ulong _state = seed == 0 ? 1 : seed;

        public double Uniform()
        {
            _state ^= _state << 13;
            _state ^= _state >> 7;
            _state ^= _state << 17;
            return (_state >> 11) * (1.0 / (1UL << 53));
        }

        public double Gauss() => Math.Sqrt(-2 * Math.Log(1 - Uniform())) * Math.Cos(2 * Math.PI * Uniform());
    }
}
