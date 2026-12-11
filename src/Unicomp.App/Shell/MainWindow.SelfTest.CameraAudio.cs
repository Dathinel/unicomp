// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using System.Text.Json;
using Unicomp.App.Services.Audio;
using Unicomp.Core.Audio;
using Unicomp.Core.Camera;
using Unicomp.Core.Geometry;

namespace Unicomp.App.Shell;

/// <summary>
/// Autoprueba de cámara y audio (ronda F6): una webcam y un marcador ArUco en el montaje → el servicio de cámaras abre el MJPEG local, un
/// cuadro suelto sale como JPEG y su calibración como JSON, «mirar por la cámara» pone y quita la vista; la salida WASAPI abre el dispositivo
/// con silencio (nunca suena nada) y el motor de audio mide 440 Hz de un zumbador en memoria. Sin dispositivo de sonido, esa parte se omite.
/// </summary>
internal sealed partial class MainWindow
{
    private async Task<string> SelfTestCameraAudioAsync()
    {
        var session = Session!;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        void Need(bool ok, string what)
        {
            if (!ok) throw new InvalidDataException("Autoprueba (cámara y audio): " + what);
        }

        Invoke("view.assembly");
        var views = session.Views;
        string camera = views.AddComponent("Webcam_720p", free3D: new Vector3(0.03f, 0.3273f, 0.02f));
        string marker = views.AddComponent("Marcador_ArUco_4x4_id7", free3D: new Vector3(0.045f, 0, 0.03f), rotation3D: 25);
        Refresh();
        _cameraRevision = -1;
        OnCameraTick();
        Need(_cameras?.Has(camera) == true, $"el servicio no dio de alta la cámara {camera}");
        string url = _cameras!.Url(camera) ?? throw new InvalidDataException("Autoprueba (cámara y audio): la cámara no tiene dirección MJPEG.");
        Need(url.StartsWith("http://127.0.0.1:", StringComparison.Ordinal) && url.EndsWith($"/{camera}.mjpg", StringComparison.Ordinal), $"la dirección no es la esperada: {url}");

        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        var frameClock = System.Diagnostics.Stopwatch.StartNew();
        // El .jpg suelto cuenta como espectador: el hilo de las cámaras pinta el cuadro y lo entrega.
        byte[] jpeg = await client.GetByteArrayAsync(url[..^5] + ".jpg");
        double firstFrameMs = frameClock.Elapsed.TotalMilliseconds;
        Need(jpeg.Length > 1000 && jpeg[0] == 0xFF && jpeg[1] == 0xD8 && jpeg[^2] == 0xFF && jpeg[^1] == 0xD9, $"el cuadro no es un JPEG completo ({jpeg.Length} B)");
        string dist = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, ".."));
        File.WriteAllBytes(Path.Combine(dist, "autoprueba-camara.jpg"), jpeg);
        using var info = JsonDocument.Parse(await client.GetStringAsync(url[..^5] + ".json"));
        double fx = info.RootElement.GetProperty("fx").GetDouble();
        Need(Math.Abs(fx - 1410.5) < 1, $"la calibración dice fx = {fx}");

        // Mirar por la cámara: la vista pasa a la de su lente y volver la deja como estaba.
        var orbit = (Canvas.Assembly.Camera.Yaw, Canvas.Assembly.Camera.Pitch, Canvas.Assembly.Camera.Distance);
        Invoke("view.lookThrough");
        Refresh();
        Need(Canvas.Assembly.LookingThrough == camera, "«mirar por la cámara» no puso la vista en la cámara");
        await Task.Delay(300);
        byte[] seen = Canvas.Assembly.RenderScene(320, 180);
        Need(seen.Length == 320 * 180 * 4, "no se pudo pintar lo que ve la cámara");
        Invoke("view.lookThrough");
        Need(Canvas.Assembly.LookingThrough is null && Canvas.Assembly.Camera.Through is null, "volver no dejó la vista libre");
        Need(orbit == (Canvas.Assembly.Camera.Yaw, Canvas.Assembly.Camera.Pitch, Canvas.Assembly.Camera.Distance), "la vista libre cambió de sitio");
        long frames = _cameras.Frames(camera);
        views.RemoveComponent(camera);
        views.RemoveComponent(marker);
        _cameraRevision = -1;
        OnCameraTick();
        Need(!_cameras.Has(camera), "la cámara quitada del montaje sigue publicada");

        // Audio: el motor sobre la salida real, con silencio, y la medida de 440 Hz en memoria.
        string audio;
        var memory = new MemoryAudioSink();
        var buzzer = new Core.Devices.BuiltIn.Buzzer(false);
        buzzer.OnPwm("+", new Core.Cosim.PwmDescriptor(25, 0, false, (ulong)(1e12 / 440), (ulong)(1e12 / 880), 0, 10, 1));
        var engine = new AudioEngine(memory);
        for (int i = 1; i <= 10_000; i++) engine.Advance(i * 1e-4, [buzzer]);
        engine.Flush();
        double hertz = Fft.PeakFrequency(memory.ToArray());
        Need(Math.Abs(hertz - 440) < 0.5, $"el zumbador pasivo a 440 Hz suena a {hertz:0.00} Hz");
        using (var sink = WasapiSink.TryOpen(out string? error))
        {
            if (sink is null)
            {
                audio = $"audio: omitido (sin salida de sonido: {error}); zumbador a 440 Hz medido {hertz.ToString("0.000", CultureInfo.InvariantCulture)} Hz en memoria\n";
            }
            else
            {
                var silent = new AudioEngine(sink);
                for (int i = 1; i <= 3000; i++) silent.Advance(i * 1e-4, []);
                silent.Flush();
                await Task.Delay(400);
                audio = $"audio: WASAPI abierto (silencio, razón {sink.Rate.ToString("0.00", CultureInfo.InvariantCulture)}); zumbador a 440 Hz medido {hertz.ToString("0.000", CultureInfo.InvariantCulture)} Hz en memoria\n";
            }
        }

        return $"camara: {camera} en {url}, primer cuadro {firstFrameMs.ToString("0", CultureInfo.InvariantCulture)} ms ({jpeg.Length / 1024} KB, {frames} cuadros), fx {fx.ToString("0.0", CultureInfo.InvariantCulture)} px, mirar por la cámara y volver; {clock.ElapsedMilliseconds} ms\n{audio}";
    }
}
