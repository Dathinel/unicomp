// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using System.Numerics;
using System.Text.Json;
using Unicomp.Core.Camera;
using Xunit.Abstractions;
using Vec3 = System.Numerics.Vector3;

namespace Unicomp.Core.Tests.Camera;

/// <summary>
/// El camino del producto de punta a punta (F6): la webcam del catálogo y el marcador colocados en el montaje → la escena y la pose de la
/// óptica → el servicio de cámaras con su MJPEG local → OpenCV, que lo abre con <c>cv2.VideoCapture(url)</c> y mide el marcador.
/// </summary>
public sealed class CameraServiceTests(ITestOutputHelper output)
{
    private static (CameraService Service, CameraScene Scene) Montaje(int supersample = 2)
    {
        var catalog = F6Catalog.Catalog;
        var marker = ArucoMarker.Mesh(7, 0.04);
        var builder = new CameraSceneBuilder(catalog, def => def.Id == "Marcador_ArUco_4x4_id7" ? marker : null);
        // La óptica queda 27,3 mm por debajo del origen de la webcam: a y = 0,3273 está a 30 cm de la mesa.
        PlacedPiece[] pieces =
        [
            new("U7", "Webcam_720p", new Vec3(0.03f, 0.3273f, 0.02f), 0),
            new("M1", "Marcador_ArUco_4x4_id7", new Vec3(0.045f, 0, 0.03f), 25),
        ];
        var scene = builder.Build(pieces, []);
        var service = new CameraService(0) { Supersample = supersample };
        service.Update(scene);
        return (service, scene);
    }

    [Fact]
    public void La_escena_arma_una_camara_por_pieza_con_lente_y_su_pose_sale_del_pivote()
    {
        var (service, scene) = Montaje();
        using var _ = service;
        var camera = Assert.Single(scene.Cameras);
        Assert.Equal("U7", camera.Reference);
        Assert.Equal(1280, camera.Spec.Width);
        Assert.Equal(0.30f, camera.Pose.Position.Y, 3);
        Assert.Equal(-1f, camera.Pose.Forward.Y, 4);
        Assert.Single(scene.Items);
        Assert.Equal(["U7"], service.References);
        Assert.StartsWith("http://127.0.0.1:", service.Url("U7"));
        Assert.EndsWith("/U7.mjpg", service.Url("U7"));
        Assert.Null(service.Url("U9"));
    }

    [Fact]
    public async Task Sin_espectadores_la_camara_no_pinta_y_con_uno_da_cuadros()
    {
        var (service, _) = Montaje();
        using var disposable = service;
        await Task.Delay(300);
        Assert.Equal(0, service.Frames("U7"));
        using var client = new HttpClient();
        var jpeg = await client.GetByteArrayAsync($"http://127.0.0.1:{service.Port}/U7.jpg");
        Assert.Equal([0xFF, 0xD8], jpeg[..2]);
        Assert.True(service.Frames("U7") >= 1);
    }

    [PythonFact]
    public void OpenCV_mide_el_marcador_del_montaje_por_el_MJPEG_del_servicio_a_menos_de_1_mm_a_30_cm()
    {
        var (service, scene) = Montaje();
        using var disposable = service;
        var pose = scene.Cameras[0].Pose;
        var script = Path.Combine(PythonBench.RepositoryRoot(), "guias", "camara", "aruco_pose.py");
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var (code, stdout, stderr) = PythonBench.Run(script, service.Url("U7")!, "--lado-mm", "40", "--id", "7");
        watch.Stop();
        Assert.True(code == 0, $"el guion salió con {code}: {stdout} {stderr}");
        using var json = JsonDocument.Parse(stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries)[0]);
        var t = json.RootElement.GetProperty("tvec_mm").EnumerateArray().Select(v => v.GetDouble()).ToArray();
        var truth = pose.ToCamera(new Vec3(0.045f, 0, 0.03f)) * 1000;
        double error = Math.Sqrt(Math.Pow(t[0] - truth.X, 2) + Math.Pow(t[1] + truth.Y, 2) + Math.Pow(t[2] - truth.Z, 2));
        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"servicio con la webcam del catálogo: verdad ({truth.X:0.00}, {-truth.Y:0.00}, {truth.Z:0.00}) mm, OpenCV ({t[0]:0.00}, {t[1]:0.00}, {t[2]:0.00}) mm, error {error:0.000} mm; {service.Frames("U7")} cuadros en {watch.Elapsed.TotalSeconds:0.0} s"));
        Assert.True(error < 1.0, $"el marcador sale a {error:0.000} mm de su sitio");
    }

    [Fact]
    public void Un_cuadro_de_720p_se_pinta_en_el_tiempo_que_dice_experimentos()
    {
        var (service, scene) = Montaje();
        using var disposable = service;
        foreach (int s in new[] { 1, 2 })
        {
            var renderer = new CameraRenderer(scene.Cameras[0].Spec with { Supersample = s });
            renderer.RenderRgb(scene.Items, scene.Cameras[0].Pose);
            var watch = System.Diagnostics.Stopwatch.StartNew();
            for (int i = 0; i < 3; i++) renderer.RenderRgb(scene.Items, scene.Cameras[0].Pose);
            double render = watch.Elapsed.TotalMilliseconds / 3;
            watch.Restart();
            byte[] jpeg = null!;
            var rgb = renderer.RenderRgb(scene.Items, scene.Cameras[0].Pose);
            watch.Restart();
            for (int i = 0; i < 3; i++) jpeg = JpegEncoder.Encode(rgb, 1280, 720, 85);
            output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"720p, submuestreo {s}: pintar {render:0} ms, JPEG {watch.Elapsed.TotalMilliseconds / 3:0} ms ({jpeg.Length / 1024} KB)"));
            Assert.True(render < 5000);
        }
    }
}
