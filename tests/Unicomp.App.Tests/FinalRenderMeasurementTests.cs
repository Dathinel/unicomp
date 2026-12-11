// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Diagnostics;
using System.Numerics;
using System.Text;
using System.Text.Json;
using Rodaje.Core.Timing;
using Unicomp.App.Gpu;
using Unicomp.App.Services.Animation;
using Unicomp.App.Services.Thumbnails;
using Unicomp.App.Tests.Theme;
using Unicomp.Core.Animation;
using Unicomp.Core.Catalog;
using Unicomp.Core.Editor;
using Unicomp.Core.Geometry;
using Unicomp.Core.Guides;
using Vector3 = System.Numerics.Vector3;

namespace Unicomp.App.Tests;

public class FinalRenderMeasurementTests
{
    [FinalRenderMeasurementFact]
    public void Station_4k_64_samples_records_real_gpu_time_and_progressive_previews()
    {
        string root = NoLooseColorsTest.RepositoryRoot(), folder = Path.Combine(root, "TestResults", "evidencias-a4");
        Directory.CreateDirectory(folder);
        string library = AnimationRenderLibrary.Directory;
        var session = new EditorSession(AnimationRenderLibrary.Load());
        using var live = session.Live;
        GuideReplay.Run(session, GuideJson.ReadFile(Path.Combine(root, "guias", "estacion-meteorologica.json")));
        session.Views.EditAnimation("Portada", m => m.Range = new(0, Time.TicksPerSecond / 30));
        using var gpu = GpuDevice.Create();
        using var renderer = new SceneRenderer(gpu);
        var meshes = new Dictionary<GpuMesh, TriangleMesh>();
        bool capture = true;
        var clock = Stopwatch.StartNew();
        using var scene = new AnimationRenderScene(session, renderer, new() { Library = library }, mesh =>
        {
            var uploaded = renderer.Upload(mesh); if (capture) meshes.Add(uploaded, mesh); return uploaded;
        });
        OrbitCamera camera = scene.Prepare(0);
        renderer.RenderOffline(32, 18, 0, 1, _ => camera, _ => scene.Draw(), (_, _) => { }, CancellationToken.None);
        capture = false;
        double prepare = clock.Elapsed.TotalSeconds;
        int previews = 0; byte[] result = [];
        clock.Restart();
        renderer.RenderOffline(3840, 2160, 0, 1, _ => camera, _ => scene.Draw(), (_, p) => result = p,
            CancellationToken.None, new() { Samples = 64 }, (_, sample, pixels) =>
            {
                previews++;
                Assert.InRange(sample, 1, 63);
                var small = new byte[160 * 90 * 4];
                for (int y = 0; y < 90; y++)
                for (int x = 0; x < 160; x++) pixels.AsSpan((y * 24 * 3840 + x * 24) * 4, 4).CopyTo(small.AsSpan((y * 160 + x) * 4));
                File.WriteAllBytes(Path.Combine(folder, "progresiva.png"), PngWriter.Encode(small, 160, 90));
            });
        double render = clock.Elapsed.TotalSeconds;
        clock.Restart();
        File.WriteAllBytes(Path.Combine(folder, "estacion-4k-64.png"), PngWriter.Encode(result, 3840, 2160));
        double png = clock.Elapsed.TotalSeconds;
        // La captura comparativa va después para no calentar los shaders de la medición.
        capture = true;
        using (var stream = File.Create(Path.Combine(folder, "cycles-scene.json")))
        using (var json = new Utf8JsonWriter(stream))
        {
            json.WriteStartObject();
            WriteVector(json, "eye", camera.Position);
            Matrix4x4.Invert(camera.View, out var inverse);
            WriteVector(json, "forward", Vector3.TransformNormal(-Vector3.UnitZ, inverse));
            WriteVector(json, "up", Vector3.TransformNormal(Vector3.UnitY, inverse));
            json.WriteNumber("fov", 2 * MathF.Atan(1 / camera.Projection(16f / 9).M22));
            json.WriteStartArray("meshes");
            renderer.ObserveDraw = (uploaded, world, tint) =>
            {
                if (!meshes.TryGetValue(uploaded, out var mesh)) return;
                json.WriteStartObject(); json.WriteStartArray("positions");
                foreach (var p in mesh.Positions) WriteArray(json, Vector3.Transform(p, world));
                json.WriteEndArray(); json.WriteStartArray("colors");
                foreach (var c in mesh.Colors) WriteArray(json, new Vector3(c.X * tint.X, c.Y * tint.Y, c.Z * tint.Z));
                json.WriteEndArray(); json.WriteStartArray("indices");
                foreach (uint i in mesh.Indices) json.WriteNumberValue(i);
                json.WriteEndArray(); json.WriteEndObject();
            };
            try { renderer.RenderOffline(32, 18, 0, 1, _ => camera, _ => scene.Draw(), (_, _) => { }, CancellationToken.None, new() { Samples = 1, Shadows = false, ShadowPlane = false }); }
            finally { renderer.ObserveDraw = null; }
            json.WriteEndArray(); json.WriteEndObject();
        }
        meshes.Clear();
        File.WriteAllText(Path.Combine(folder, "medicion.txt"), FormattableString.Invariant(
            $"GPU: {gpu.AdapterName}\nBiblioteca: dist/paquetes/biblioteca\nResolución: 3840 × 2160\nMuestras: 64\nPreparación: {prepare:F3} s\nRender, compilación fría de shaders finales y lecturas con vistas previas: {render:F3} s\nPNG: {png:F3} s\nRender + PNG: {render + png:F3} s\nVistas previas: {previews}\n"));
        WriteHdri(Path.Combine(folder, "estudio.hdr"));
        Assert.Equal(3840 * 2160 * 4, result.Length);
        Assert.True(previews > 0);
        Assert.True(render + png < 30, $"Render final y PNG: {render + png:F3} s en {gpu.AdapterName}");
    }

    private static void WriteArray(Utf8JsonWriter json, Vector3 p)
    {
        json.WriteStartArray(); json.WriteNumberValue(p.X); json.WriteNumberValue(p.Y); json.WriteNumberValue(p.Z); json.WriteEndArray();
    }
    private static void WriteVector(Utf8JsonWriter json, string name, Vector3 p) { json.WritePropertyName(name); WriteArray(json, p); }

    private static void WriteHdri(string path)
    {
        var map = HdriEnvironment.Studio();
        using var output = new BinaryWriter(File.Create(path));
        output.Write(Encoding.ASCII.GetBytes($"#?RADIANCE\nFORMAT=32-bit_rle_rgbe\n\n-Y {map.Height} +X {map.Width}\n"));
        for (int y = 0; y < map.Height; y++)
        {
            var channels = new byte[4, map.Width];
            for (int x = 0; x < map.Width; x++)
            {
                Vector4 c = map.Levels[0][y * map.Width + x];
                int exponent = MathF.ILogB(MathF.Max(c.X, MathF.Max(c.Y, c.Z))) + 1;
                float scale = MathF.ScaleB(1, 8 - exponent);
                channels[0, x] = (byte)(c.X * scale); channels[1, x] = (byte)(c.Y * scale); channels[2, x] = (byte)(c.Z * scale); channels[3, x] = (byte)(exponent + 128);
            }
            output.Write(new byte[] { 2, 2, 0, (byte)map.Width });
            for (int c = 0; c < 4; c++) { output.Write((byte)map.Width); for (int x = 0; x < map.Width; x++) output.Write(channels[c, x]); }
        }
    }
}
