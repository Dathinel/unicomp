// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json;
using Unicomp.Core.Camera;
using Xunit.Abstractions;
using Vec3 = System.Numerics.Vector3;

namespace Unicomp.Core.Tests.Camera;

/// <summary>
/// F6, cámara virtual: el rasterizador pinta donde dice el modelo de la lente (sin OpenCV: proyección de las esquinas y tolerancia), el JPEG
/// y el servidor MJPEG hablan con quien los pide y, con OpenCV instalado, un guion de Python detecta un marcador ArUco a ±1 mm a 30 cm.
/// </summary>
public sealed class CameraTests(ITestOutputHelper output)
{
    private const double SideMeters = 0.04;

    /// <summary>La escena de las pruebas: un marcador ArUco 4x4 (id 7) tendido en la mesa y una cámara a unos 30 cm.</summary>
    internal static (IReadOnlyList<RenderItem> Items, CameraPose Pose, Vec3 Center) Scene(Vec3 markerAt, float degrees, Vec3 cameraAt, Vec3? lookAt = null)
    {
        var world = Matrix4x4.CreateRotationY(degrees * MathF.PI / 180) * Matrix4x4.CreateTranslation(markerAt);
        var item = new RenderItem(ArucoMarker.Mesh(7, SideMeters), world, Vector4.One);
        return ([item], CameraPose.LookAt(cameraAt, lookAt ?? markerAt, -Vec3.UnitZ), markerAt);
    }

    private static double Luma(byte[] rgb, int width, int x, int y) => 0.299 * rgb[(y * width + x) * 3] + 0.587 * rgb[(y * width + x) * 3 + 1] + 0.114 * rgb[(y * width + x) * 3 + 2];

    /// <summary>La columna (subpíxel, centro del píxel en +0,5) donde la fila <paramref name="y"/> cruza el nivel medio entre <paramref name="from"/> y <paramref name="to"/>, buscando desde <paramref name="start"/> en el sentido <paramref name="step"/>.</summary>
    private static double Crossing(byte[] rgb, int width, int y, int start, int step, double from, double to)
    {
        double mid = (from + to) / 2;
        for (int x = start; x > 0 && x < width - 1; x += step)
        {
            double a = Luma(rgb, width, x, y), b = Luma(rgb, width, x + step, y);
            if ((a - mid) * (b - mid) <= 0 && a != b) return x + 0.5 + step * (a - mid) / (a - b);
        }

        throw new InvalidOperationException("No hay borde en la fila.");
    }

    [Fact]
    public void Los_bordes_del_marcador_caen_donde_los_proyecta_la_lente_a_una_fraccion_de_pixel()
    {
        // Cámara recta sobre el marcador, a 30 cm: el borde izquierdo y el derecho del cuadrado negro son verticales en la imagen.
        var spec = new CameraSpec { Supersample = 4 };
        var (items, pose, center) = Scene(new Vec3(0.03f, 0, 0.02f), 0, new Vec3(0.03f, 0.30f, 0.02f));
        var rgb = new CameraRenderer(spec).RenderRgb(items, pose);
        var corner = pose.ToCamera(center + new Vec3(-(float)SideMeters / 2, 0, 0));
        var other = pose.ToCamera(center + new Vec3((float)SideMeters / 2, 0, 0));
        double Project(Vec3 p) => spec.Width / 2.0 + spec.Fx * p.X / p.Z;
        int row = spec.Height / 2 + 7;
        double white = Luma(rgb, spec.Width, (int)Project(corner) - 12, row), black = Luma(rgb, spec.Width, (int)Project(corner) + 3, row);
        double left = Crossing(rgb, spec.Width, row, (int)Project(corner) - 12, 1, white, black);
        double right = Crossing(rgb, spec.Width, row, (int)Project(other) + 12, -1, white, black);
        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"borde izquierdo: medido {left:0.000} px, proyectado {Project(corner):0.000}; derecho: {right:0.000} por {Project(other):0.000}; blanco {white:0}, negro {black:0}"));
        Assert.Equal(Project(corner), left, 0.15);
        Assert.Equal(Project(other), right, 0.15);
        // 0,15 px a 30 cm son 0,03 mm: muy por debajo del milímetro que pide el criterio de aceptación.
        Assert.True(Math.Abs(left - Project(corner)) * pose.ToCamera(center).Z / spec.Fx * 1000 < 0.1);
    }

    [Fact]
    public void La_distorsion_de_Brown_Conrady_curva_los_bordes_como_la_formula()
    {
        var spec = new CameraSpec { K1 = -0.25, K2 = 0.04 };
        // El marcador queda hacia el borde de la imagen (a 10 cm del eje de la cámara, que mira recto hacia abajo), donde la distorsión se nota.
        var (items, _, center) = Scene(new Vec3(0.03f, 0, 0.02f), 0, new Vec3(0.03f, 0.30f, 0.02f));
        var pose = new CameraPose(new Vec3(-0.07f, 0.30f, 0.02f), -Vec3.UnitY, -Vec3.UnitZ);
        var rgb = new CameraRenderer(spec).RenderRgb(items, pose);
        var corner = pose.ToCamera(center + new Vec3(-(float)SideMeters / 2, 0, -(float)SideMeters * 0.4f));
        // Fila del borde izquierdo a 0,4 del lado por encima del centro del marcador: allí el borde se desplaza por la distorsión.
        var (xd, yd) = spec.Distort(corner.X / corner.Z, -corner.Y / corner.Z);
        double expectedU = spec.Width / 2.0 + spec.Fx * xd, expectedV = spec.Height / 2.0 + spec.Fy * yd;
        int row = (int)expectedV;
        double white = Luma(rgb, spec.Width, (int)expectedU - 14, row), black = Luma(rgb, spec.Width, (int)expectedU + 4, row);
        double measured = Crossing(rgb, spec.Width, row, (int)expectedU - 14, 1, white, black);
        // El borde pasa por (xd, yd) en esa fila: con borde recto el cruce sería el de la proyección sin distorsión; la distorsión lo corre.
        double straight = spec.Width / 2.0 + spec.Fx * corner.X / corner.Z;
        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"borde en la fila {row}: medido {measured:0.00} px, con distorsión {expectedU:0.00}, sin ella {straight:0.00}"));
        Assert.True(Math.Abs(expectedU - straight) > 3, "la distorsión elegida debe notarse");
        Assert.Equal(expectedU, measured, 0.6);
    }

    [Fact]
    public void El_JPEG_es_un_JFIF_completo_y_la_calidad_cambia_su_tamano()
    {
        var spec = new CameraSpec { Width = 160, Height = 90, JpegQuality = 90 };
        var (items, pose, _) = Scene(new Vec3(0, 0, 0), 20, new Vec3(0.02f, 0.2f, 0.03f));
        var renderer = new CameraRenderer(spec);
        byte[] high = renderer.RenderJpeg(items, pose);
        byte[] low = new CameraRenderer(spec with { JpegQuality = 20 }).RenderJpeg(items, pose);
        Assert.Equal([0xFF, 0xD8], high[..2]);
        Assert.Equal([0xFF, 0xD9], high[^2..]);
        Assert.Equal("JFIF", Encoding.ASCII.GetString(high, 6, 4));
        Assert.True(low.Length < high.Length * 0.8, $"la calidad 20 ({low.Length} B) debería pesar bastante menos que la 90 ({high.Length} B)");
    }

    [Fact]
    public void El_renderizado_es_determinista_y_el_ruido_cambia_con_el_cuadro()
    {
        var spec = new CameraSpec { Width = 96, Height = 54, ReadNoise = 3 };
        var (items, pose, _) = Scene(new Vec3(0, 0, 0), 0, new Vec3(0, 0.2f, 0));
        var renderer = new CameraRenderer(spec);
        Assert.Equal(renderer.RenderRgb(items, pose, 4), renderer.RenderRgb(items, pose, 4));
        Assert.NotEqual(renderer.RenderRgb(items, pose, 4), renderer.RenderRgb(items, pose, 5));
        var clean = new CameraRenderer(spec with { ReadNoise = 0 }).RenderRgb(items, pose);
        var noisy = renderer.RenderRgb(items, pose, 1);
        double rms = Math.Sqrt(clean.Zip(noisy, (a, b) => (double)(a - b) * (a - b)).Average());
        Assert.InRange(rms, 2, 4);
    }

    [Fact]
    public void Una_pieza_con_lente_da_su_pose_desde_su_matriz()
    {
        // La webcam del catálogo mira hacia −Y de su modelo, con el arriba de la imagen hacia −Z, y tiene la óptica en (0, −27,3 mm, 0).
        var world = Matrix4x4.CreateRotationY(MathF.PI / 2) * Matrix4x4.CreateTranslation(0.1f, 0.4f, 0.2f);
        var pose = CameraPose.OfPart(world, new Vec3(0, -0.0273f, 0), -Vec3.UnitY, -Vec3.UnitZ);
        Assert.Equal(0.1f, pose.Position.X, 4);
        Assert.Equal(0.4f - 0.0273f, pose.Position.Y, 4);
        Assert.Equal(-1f, pose.Forward.Y, 4);
        // Girada 90° sobre Y, el −Z del modelo (arriba de la imagen) apunta a −X... y la derecha de la imagen a −Z.
        Assert.Equal(-1f, pose.Up.X, 4);
        Assert.Equal(-1f, pose.Right.Z, 4);
        // Un punto justo debajo de la óptica cae en el centro de la imagen, a su distancia.
        var below = pose.ToCamera(pose.Position + new Vec3(0, -0.3f, 0));
        Assert.Equal(0, below.X, 5);
        Assert.Equal(0.3f, below.Z, 5);
    }

    // ---- servidor MJPEG ----

    private static async Task<(string Head, byte[] Body)> Get(int port, string path, string host = "127.0.0.1")
    {
        using var client = new System.Net.Sockets.TcpClient();
        await client.ConnectAsync("127.0.0.1", port);
        var stream = client.GetStream();
        await stream.WriteAsync(Encoding.ASCII.GetBytes($"GET {path} HTTP/1.1\r\nHost: {host}:{port}\r\nConnection: close\r\n\r\n"));
        using var all = new MemoryStream();
        await stream.CopyToAsync(all);
        var bytes = all.ToArray();
        int split = Encoding.Latin1.GetString(bytes).IndexOf("\r\n\r\n", StringComparison.Ordinal);
        return (Encoding.Latin1.GetString(bytes, 0, split), bytes[(split + 4)..]);
    }

    [Fact]
    public async Task El_servidor_sirve_un_cuadro_suelto_la_calibracion_y_rechaza_lo_ajeno()
    {
        using var server = new MjpegServer(0);
        var feed = new CameraFeed();
        var spec = new CameraSpec { Width = 64, Height = 36 };
        server.Set("U7", feed, spec.InfoJson("U7"));
        var (items, pose, _) = Scene(new Vec3(0, 0, 0), 0, new Vec3(0, 0.2f, 0));
        feed.Publish(new CameraRenderer(spec).RenderJpeg(items, pose));

        var (head, body) = await Get(server.Port, "/U7.jpg");
        Assert.StartsWith("HTTP/1.1 200", head);
        Assert.Contains("Content-Type: image/jpeg", head);
        Assert.Equal([0xFF, 0xD8], body[..2]);

        var (_, json) = await Get(server.Port, "/U7.json");
        using var info = JsonDocument.Parse(json);
        Assert.Equal(64, info.RootElement.GetProperty("width").GetInt32());
        Assert.Equal(spec.Fx, info.RootElement.GetProperty("fx").GetDouble(), 6);
        // El centro de OpenCV es el del píxel (0, 0) en (0, 0): (W − 1)/2.
        Assert.Equal(31.5, info.RootElement.GetProperty("cx").GetDouble(), 6);

        Assert.StartsWith("HTTP/1.1 404", (await Get(server.Port, "/U9.mjpg")).Head);
        Assert.StartsWith("HTTP/1.1 403", (await Get(server.Port, "/U7.jpg", host: "evil.example")).Head);
        Assert.Equal(server.Url("U7"), $"http://127.0.0.1:{server.Port}/U7.mjpg");
    }

    [Fact]
    public async Task El_flujo_MJPEG_manda_cada_cuadro_nuevo_en_su_parte_multipart()
    {
        using var server = new MjpegServer(0);
        var feed = new CameraFeed();
        server.Set("U7", feed, "{}");
        using var client = new System.Net.Sockets.TcpClient();
        await client.ConnectAsync("127.0.0.1", server.Port);
        var stream = client.GetStream();
        await stream.WriteAsync(Encoding.ASCII.GetBytes($"GET /U7.mjpg HTTP/1.1\r\nHost: localhost:{server.Port}\r\n\r\n"));
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var received = new List<byte>();
        var buffer = new byte[4096];
        async Task ReadUntil(Func<bool> done)
        {
            while (!done()) received.AddRange(buffer.AsSpan(0, await stream.ReadAsync(buffer, cancel.Token)).ToArray());
        }

        // Primero la cabecera (el servidor ya está esperando cuadros); después cada cuadro, uno a uno.
        await ReadUntil(() => Encoding.Latin1.GetString([.. received]).Contains("\r\n\r\n", StringComparison.Ordinal));
        byte[] first = [0xFF, 0xD8, 1, 2, 3, 0xFF, 0xD9], second = [0xFF, 0xD8, 9, 8, 7, 6, 0xFF, 0xD9];
        feed.Publish(first);
        await ReadUntil(() => Contains(received, first));
        feed.Publish(second);
        await ReadUntil(() => Contains(received, second));
        string text = Encoding.Latin1.GetString([.. received]);
        Assert.Contains("multipart/x-mixed-replace; boundary=unicompframe", text);
        Assert.Contains("Content-Length: 7", text);
        Assert.Contains("Content-Length: 8", text);
        Assert.True(text.IndexOf("\u0001\u0002\u0003", StringComparison.Ordinal) < text.IndexOf("\t\b\a\u0006", StringComparison.Ordinal), "los cuadros llegan en orden");
    }

    private static bool Contains(List<byte> haystack, byte[] needle) => haystack.Count >= needle.Length && Encoding.Latin1.GetString([.. haystack]).Contains(Encoding.Latin1.GetString(needle), StringComparison.Ordinal);

    // ---- con OpenCV ----

    private static (double Error, string Raw) RunAruco(CameraSpec spec, Vec3 markerAt, float degrees, Vec3 cameraAt, Vec3? lookAt = null, double lieAboutFocal = 1)
    {
        var (items, pose, center) = Scene(markerAt, degrees, cameraAt, lookAt);
        var renderer = new CameraRenderer(spec);
        using var server = new MjpegServer(0);
        var feed = new CameraFeed();
        server.Set("U7", feed, (spec with { FocalMm = spec.FocalMm * lieAboutFocal }).InfoJson("U7"));
        feed.Publish(renderer.RenderJpeg(items, pose));
        // Un flujo de verdad: sigue publicando cuadros mientras el guion los lee (cada uno con su ruido).
        using var running = new CancellationTokenSource();
        var pump = Task.Run(async () =>
        {
            for (long frame = 1; !running.IsCancellationRequested; frame++)
            {
                feed.Publish(renderer.RenderJpeg(items, pose, frame));
                await Task.Delay(40);
            }
        });
        try
        {
            var script = Path.Combine(PythonBench.RepositoryRoot(), "guias", "camara", "aruco_pose.py");
            var (code, stdout, stderr) = PythonBench.Run(script, server.Url("U7"), "--lado-mm", (SideMeters * 1000).ToString(CultureInfo.InvariantCulture), "--id", "7");
            Assert.True(code == 0, $"el guion salió con {code}: {stdout} {stderr}");
            using var json = JsonDocument.Parse(stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries)[0]);
            var t = json.RootElement.GetProperty("tvec_mm").EnumerateArray().Select(v => v.GetDouble()).ToArray();
            // La cámara de OpenCV mira con y hacia abajo; la nuestra, con y hacia arriba.
            var truth = pose.ToCamera(center) * 1000;
            double error = Math.Sqrt(Math.Pow(t[0] - truth.X, 2) + Math.Pow(t[1] + truth.Y, 2) + Math.Pow(t[2] - truth.Z, 2));
            return (error, $"verdad ({truth.X:0.00}, {-truth.Y:0.00}, {truth.Z:0.00}) mm, OpenCV ({t[0]:0.00}, {t[1]:0.00}, {t[2]:0.00}) mm");
        }
        finally
        {
            running.Cancel();
            pump.GetAwaiter().GetResult();
        }
    }

    [PythonFact]
    public void Un_guion_de_Python_con_OpenCV_detecta_el_marcador_ArUco_a_menos_de_1_mm_a_30_cm()
    {
        // Cámara a 30 cm del marcador y algo inclinada, marcador girado 20°, JPEG de calidad 85 y ruido de sensor leve.
        var spec = new CameraSpec { ReadNoise = 1.5, ShotNoise = 0.3 };
        var (error, text) = RunAruco(spec, new Vec3(0.02f, 0, 0.015f), 20, new Vec3(0.06f, 0.29f, 0.07f));
        output.WriteLine($"sin distorsión: error {error:0.000} mm; {text}");
        Assert.True(error < 1.0, $"el marcador sale a {error:0.000} mm de su sitio: {text}");
    }

    [PythonFact]
    public void El_marcador_tambien_sale_a_menos_de_1_mm_con_la_distorsion_de_la_calibracion()
    {
        var spec = new CameraSpec { K1 = -0.12, K2 = 0.03, P1 = 0.0004, P2 = -0.0003, ReadNoise = 1.5 };
        // La cámara mira a 9 cm del marcador: sale hacia una esquina de la imagen, donde la distorsión pesa más.
        var (error, text) = RunAruco(spec, new Vec3(-0.015f, 0, 0.01f), -35, new Vec3(0.04f, 0.30f, -0.02f), new Vec3(-0.095f, 0, -0.03f));
        output.WriteLine($"con distorsión: error {error:0.000} mm; {text}");
        Assert.True(error < 1.0, $"el marcador sale a {error:0.000} mm de su sitio: {text}");
    }

    [PythonFact]
    public void La_prueba_de_1_mm_es_sensible_una_calibracion_con_la_focal_un_1_por_ciento_mal_la_incumple()
    {
        var (error, text) = RunAruco(new CameraSpec(), new Vec3(0.02f, 0, 0.015f), 20, new Vec3(0.06f, 0.29f, 0.07f), lieAboutFocal: 1.01);
        output.WriteLine($"focal declarada un 1 % mal: error {error:0.00} mm; {text}");
        Assert.True(error > 1.0, "con la focal mal, el marcador debería salir fuera del milímetro");
    }

    [PythonFact]
    public void OpenCV_decodifica_el_JPEG_propio_y_se_parece_al_cuadro_sin_comprimir()
    {
        var spec = new CameraSpec { Width = 640, Height = 360, JpegQuality = 90 };
        var (items, pose, _) = Scene(new Vec3(0.02f, 0, 0.015f), 20, new Vec3(0.06f, 0.29f, 0.07f));
        var renderer = new CameraRenderer(spec);
        var rgb = renderer.RenderRgb(items, pose);
        string folder = Path.Combine(Path.GetTempPath(), "unicomp-pruebas", "camara");
        Directory.CreateDirectory(folder);
        string jpg = Path.Combine(folder, "cuadro.jpg"), raw = Path.Combine(folder, "cuadro.rgb"), probe = Path.Combine(folder, "psnr.py");
        File.WriteAllBytes(jpg, JpegEncoder.Encode(rgb, spec.Width, spec.Height, spec.JpegQuality));
        File.WriteAllBytes(raw, rgb);
        File.WriteAllText(probe, """
            import sys, os
            ruta = os.environ.get("UNICOMP_OPENCV")
            if ruta: sys.path.insert(0, ruta)
            import cv2, numpy as np
            jpg, raw, w, h = sys.argv[1], sys.argv[2], int(sys.argv[3]), int(sys.argv[4])
            img = cv2.imread(jpg)
            ref = np.fromfile(raw, dtype=np.uint8).reshape(h, w, 3)[:, :, ::-1]
            print(img.shape[1], img.shape[0], 10 * np.log10(255.0**2 / np.mean((img.astype(float) - ref.astype(float))**2)))
            """);
        var (code, stdout, stderr) = PythonBench.Run(probe, jpg, raw, spec.Width.ToString(CultureInfo.InvariantCulture), spec.Height.ToString(CultureInfo.InvariantCulture));
        Assert.True(code == 0, $"{stdout} {stderr}");
        var parts = stdout.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        double psnr = double.Parse(parts[2], CultureInfo.InvariantCulture);
        output.WriteLine($"JPEG de {new FileInfo(jpg).Length} B decodificado por OpenCV: {parts[0]}×{parts[1]}, PSNR {psnr:0.0} dB");
        Assert.Equal(spec.Width.ToString(CultureInfo.InvariantCulture), parts[0]);
        Assert.True(psnr > 32, $"PSNR {psnr:0.0} dB: el JPEG está mal codificado");
    }
}
