// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Net.Sockets;
using System.Numerics;
using System.Text;
using System.Text.Json;
using Unicomp.Core.Camera;
using Vec3 = System.Numerics.Vector3;

namespace Unicomp.Core.Tests.Camera;

/// <summary>Revisión de F6 (Gemini, 20-nov): hallazgos 1 a 5 del servidor y del servicio de cámaras, cada uno con la secuencia que lo rompía.</summary>
public sealed class CameraReviewTests
{
    private static CameraScene Scene(params string[] references)
    {
        var spec = new CameraSpec { Width = 64, Height = 36, Supersample = 1 };
        var pose = CameraPose.LookAt(new Vec3(0, 0.3f, 0), Vec3.Zero, -Vec3.UnitZ);
        return new CameraScene([], [.. references.Select(r => new CameraSource(r, spec, pose))]);
    }

    private static async Task<string> Raw(int port, string request)
    {
        using var client = new TcpClient();
        await client.ConnectAsync("127.0.0.1", port);
        var stream = client.GetStream();
        await stream.WriteAsync(Encoding.ASCII.GetBytes(request));
        using var all = new MemoryStream();
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        await stream.CopyToAsync(all, cancel.Token);
        return Encoding.Latin1.GetString(all.ToArray());
    }

    [Theory]
    [InlineData("GET /U7.json HTTP/1.1\r\nConnection: close\r\n\r\n")]
    [InlineData("GET /U7.json HTTP/1.1\r\nhost : 127.0.0.1\r\nConnection: close\r\n\r\n")]
    [InlineData("GET /U7.json HTTP/1.1\r\nHost: localhost:evil.com\r\nConnection: close\r\n\r\n")]
    [InlineData("GET /U7.json HTTP/1.1\r\nHost: 127.0.0.1:99999\r\nConnection: close\r\n\r\n")]
    [InlineData("GET /U7.json HTTP/1.1\r\nHost: 127.0.0.1\r\nHost: evil.example\r\nConnection: close\r\n\r\n")]
    public async Task Hallazgo_1_sin_un_Host_valido_el_servidor_responde_403(string request)
    {
        using var server = new MjpegServer(0);
        server.Set("U7", new CameraFeed(), "{}");
        Assert.StartsWith("HTTP/1.1 403", await Raw(server.Port, request));
    }

    [Fact]
    public async Task Hallazgo_1_el_Host_local_con_o_sin_puerto_sigue_pasando()
    {
        using var server = new MjpegServer(0);
        server.Set("U7", new CameraFeed(), "{}");
        Assert.StartsWith("HTTP/1.1 200", await Raw(server.Port, $"GET /U7.json HTTP/1.1\r\nHost: 127.0.0.1:{server.Port}\r\nConnection: close\r\n\r\n"));
        Assert.StartsWith("HTTP/1.1 200", await Raw(server.Port, "GET /U7.json HTTP/1.1\r\nHOST: localhost\r\nConnection: close\r\n\r\n"));
    }

    [Theory]
    [InlineData("Cam 1")]
    [InlineData("Cámara")]
    [InlineData("a/b?c\"d")]
    public async Task Hallazgo_2_una_referencia_con_espacios_o_acentos_no_lanza_y_se_sirve_con_el_nombre_codificado(string name)
    {
        using var service = new CameraService(0) { Supersample = 1 };
        service.Update(Scene(name));
        Assert.True(service.Has(name));
        string url = service.Url(name)!;
        Assert.DoesNotContain(" ", url);
        Assert.EndsWith(".mjpg", url);
        using var client = new HttpClient();
        using var json = JsonDocument.Parse(await client.GetStringAsync(url[..^5] + ".json"));
        Assert.Equal(name, json.RootElement.GetProperty("name").GetString());
    }

    [Fact]
    public void Hallazgo_2_el_servicio_nunca_lanza_hacia_la_interfaz()
    {
        using var service = new CameraService(0) { Supersample = 1 };
        var ex = Record.Exception(() => service.Update(Scene("", "U1")));
        Assert.Null(ex);
        Assert.True(service.Has("U1"));
    }

    [Fact]
    public async Task Hallazgo_3_quitar_una_camara_cierra_los_flujos_abiertos()
    {
        using var service = new CameraService(0) { Supersample = 1 };
        service.Update(Scene("U7"));
        using var client = new TcpClient();
        await client.ConnectAsync("127.0.0.1", service.Port!.Value);
        var stream = client.GetStream();
        await stream.WriteAsync(Encoding.ASCII.GetBytes($"GET /U7.mjpg HTTP/1.1\r\nHost: 127.0.0.1:{service.Port}\r\n\r\n"));
        var buffer = new byte[65536];
        using var first = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        Assert.True(await stream.ReadAsync(buffer, first.Token) > 0);
        service.Update(Scene());
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        int read;
        do read = await stream.ReadAsync(buffer, cancel.Token); while (read > 0);
        Assert.Equal(0, read);
    }

    [Fact]
    public async Task Hallazgo_4_sin_camaras_el_servidor_se_apaga_y_suelta_el_puerto()
    {
        using var service = new CameraService(0) { Supersample = 1 };
        service.Update(Scene("U7"));
        int port = service.Port!.Value;
        service.Update(Scene());
        Assert.Null(service.Port);
        using var listener = new TcpListener(System.Net.IPAddress.Loopback, port);
        listener.Start();
        listener.Stop();
        service.Update(Scene("U7"));
        Assert.NotNull(service.Port);
        await Task.CompletedTask;
    }

    [Fact]
    public async Task Hallazgo_5_con_el_grupo_de_hilos_saturado_el_servidor_responde()
    {
        using var server = new MjpegServer(0);
        server.Set("U7", new CameraFeed(), "{}");
        ThreadPool.GetMinThreads(out int worker, out int io);
        using var release = new ManualResetEventSlim();
        try
        {
            for (int i = 0; i < Math.Max(worker, 2) * 4; i++) _ = Task.Run(() => release.Wait(TimeSpan.FromSeconds(12)));
            await Task.Delay(300);
            var watch = System.Diagnostics.Stopwatch.StartNew();
            string reply = await Raw(server.Port, $"GET /U7.json HTTP/1.1\r\nHost: 127.0.0.1:{server.Port}\r\nConnection: close\r\n\r\n");
            Assert.StartsWith("HTTP/1.1 200", reply);
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(1.5), $"tardó {watch.Elapsed.TotalSeconds:0.0} s con el grupo de hilos ocupado");
        }
        finally
        {
            release.Set();
        }
    }
}
