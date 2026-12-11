// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Diagnostics;
using System.Globalization;
using Microsoft.UI.Xaml;
using Rodaje.Core.Timing;
using Unicomp.App.Services.Settings;
using Unicomp.App.Views.Canvas;
using Unicomp.Core.Animation;
using Unicomp.Core.Editor;
using Unicomp.Core.Nets;

namespace Unicomp.App.Shell;

/// <summary>
/// Autoprueba y medición de la ronda A1 (panel de animación) en el exe con Native AOT: abre el panel, pone claves con las mismas acciones
/// que los atajos, mueve con el autoclave, liga una cámara a un marcador, reproduce con el 3D pintando de verdad, guarda y abre, y deja
/// capturas de la Hoja de claves y de Curvas. <see cref="MeasureAnimation"/> reproduce 30 canales y mide el cuadro.
/// </summary>
internal sealed partial class MainWindow
{
    private async Task<string> SelfTestAnimationAsync(string dist)
    {
        var session = Session!;
        session.Clear();
        var anim = session.Animation;
        SetView(CanvasView.Assembly);
        var views = session.Views;
        string resistor = views.AddComponent("Resistencia_1k", anchor3D: new Hole("c", 10));
        string led = views.AddComponent("LED_5mm_Rojo", anchor3D: new Hole("c", 20));
        session.ViewsChanged();
        session.Analysis.Wait();
        var origin = views.Layout.PlacementOf(led)!.Position;

        // El panel se abre con la acción de Ver › Panel de animación (Ctrl+Mayús+T) y sale en Montaje; en Esquema no.
        if (_timelineOpen) Invoke("view.timeline");
        Invoke("view.timeline");
        bool opened = Timeline.Visibility == Visibility.Visible && anim.Open && TimelineSplitter.Visibility == Visibility.Visible && TimelineRow.Height.Value >= 140;
        SetView(CanvasView.Schematic);
        bool hiddenInSchematic = Timeline.Visibility == Visibility.Collapsed && !anim.Open;
        SetView(CanvasView.Assembly);
        if (!opened || !hiddenInSchematic || Timeline.Visibility != Visibility.Visible)
        {
            throw new InvalidDataException($"Autoprueba: el panel de animación se abrió {opened}, se oculta en Esquema {hiddenInSchematic} y vuelve en Montaje {Timeline.Visibility == Visibility.Visible}.");
        }

        // I en el LED: ubicación y giro (7 canales) en el cuadro 0; ←/→ y el autoclave mueven el LED a otro hueco a los 1,5 s.
        session.SelectReference(led);
        Invoke("anim.insertKey");
        var model = views.Assembly.Animation ?? throw new InvalidDataException("Autoprueba: «I» no creó la animación.");
        int channels = model.Actions.Sum(a => a.Channels.Count);
        Invoke("anim.autokey");
        anim.Seek(Time.FromSeconds(1.5).Ticks);
        var board = session.Board;
        var ray = new Core.Geometry.Ray(board.Position(new Hole("c", 26)).ToNumerics() + System.Numerics.Vector3.UnitY * 0.1f, -System.Numerics.Vector3.UnitY);
        session.BeginMove(led);
        session.MoveCursor(ray);
        double wantedX = (session.Ghost?.Position.X ?? 0) * 1000;
        session.Click(ray);
        Invoke("anim.autokey");
        bool montageUntouched = views.Layout.PlacementOf(led)!.Position == origin;
        var xKeys = AnimationEdit.Channel(views.Assembly.Animation!, views.Circuit.Component(led).Uid, AnimProperties.Location, 0)!.Keys;
        double xAtMid = anim.PoseOf(views.Circuit.Component(led).Uid)!.Location.X;
        if (channels != 7 || !montageUntouched || xKeys.Count != 2 || xKeys[0].Time != 0 || xKeys[1].Time != Time.FromSeconds(1.5).Ticks || Math.Abs(xAtMid - wantedX) > 0.5 || Math.Abs(wantedX - origin.X * 1000) < 1)
        {
            throw new InvalidDataException($"Autoprueba: «I» puso {channels} canales (7), el montaje quedó quieto {montageUntouched}, el autoclave dejó {xKeys.Count} claves en X (2), X a los 1,5 s = {xAtMid:0.00} mm (esperado {wantedX:0.00}).");
        }

        // Una cámara desde la vista, ligada a un marcador en el cuadro 0 y otra a los 1,5 s: el cambio de cámara por marcador.
        anim.Seek(0);
        Invoke("anim.addCamera");
        Invoke("anim.bindCamera");
        anim.Seek(Time.FromSeconds(1.5).Ticks);
        Canvas.Assembly.Camera.Orbit(1.0f, 0.2f);
        Invoke("anim.addCamera");
        Invoke("anim.bindCamera");
        anim.Seek(0);
        string first = anim.CameraAtCursor?.Name ?? "ninguna";
        anim.Seek(Time.FromSeconds(1.6).Ticks);
        string second = anim.CameraAtCursor?.Name ?? "ninguna";
        if (first != "Cámara 1" || second != "Cámara 2" || views.Assembly.Animation!.Markers.Count != 2)
        {
            throw new InvalidDataException($"Autoprueba: la cámara del cuadro 0 es «{first}» (Cámara 1) y la de los 1,6 s «{second}» (Cámara 2), con {views.Assembly.Animation!.Markers.Count} marcadores (2).");
        }

        // Reproducir con el 3D pintando de verdad: el cabezal avanza, el LED se mueve y el reloj no deja pasar de la duración.
        anim.Seek(0);
        long frames0 = Canvas.Assembly.FramesPainted;
        Invoke("anim.play");
        await Task.Delay(700);
        long during = anim.Transport.Ticks;
        bool playing = anim.Transport.Playing;
        double xDuring = anim.PoseOf(views.Circuit.Component(led).Uid)!.Location.X;
        Invoke("anim.play");
        long painted = Canvas.Assembly.FramesPainted - frames0;
        if (!playing || during < Time.FromSeconds(0.3).Ticks || xDuring <= Math.Min(origin.X * 1000, wantedX) - 0.5 || xDuring >= Math.Max(origin.X * 1000, wantedX) + 0.5 || painted < 5)
        {
            throw new InvalidDataException($"Autoprueba: reproducir dejó el cabezal en {during / (double)Time.TicksPerSecond:0.00} s (sonando {playing}), el LED en x = {xDuring:0.00} mm y {painted} cuadros pintados.");
        }

        // El panel dibuja: la hoja de claves (un rombo por clave y fila) y las Curvas; capturas de la ventana.
        Timeline.Tick(force: true);
        await Task.Delay(200);
        int diamonds = Timeline.HitCount, markers = Timeline.MarkerCount;
        File.WriteAllBytes(Path.Combine(dist, "autoprueba-animacion.png"), await PngImage.EncodeAsync(CaptureWindow(out int w1, out int h1), w1, h1));
        anim.SelectKeys(AnimationEdit.Keys(views.Assembly.Animation!).Where(k => k.Property == AnimProperties.Location && k.Index == 0).ToList());
        Invoke("anim.toggleView");
        Timeline.Tick(force: true);
        await Task.Delay(300);
        int curveHits = Timeline.HitCount;
        File.WriteAllBytes(Path.Combine(dist, "autoprueba-animacion-curvas.png"), await PngImage.EncodeAsync(CaptureWindow(out int w2, out int h2), w2, h2));
        Invoke("anim.toggleView");
        if (diamonds < 2 * (1 + channels) - 2 || markers != 2 || curveHits < channels)
        {
            throw new InvalidDataException($"Autoprueba: el panel dibujó {diamonds} claves y {markers} marcadores en la hoja y {curveHits} puntos en Curvas (con {channels} canales).");
        }

        // Deshacer y rehacer: ligar la cámara fue un paso del mismo historial que mover una pieza.
        Invoke("edit.undo");
        bool undone = views.Assembly.Animation!.Markers.Count == 1;
        Invoke("edit.redo");
        bool redone = views.Assembly.Animation!.Markers is [_, { CameraId: not null }];
        if (!undone || !redone)
        {
            throw new InvalidDataException($"Autoprueba: deshacer quitó el marcador de la segunda cámara {undone} y rehacer lo devolvió ligado {redone}.");
        }

        // Revisión ucrev4: R con el autoclave gira la resistencia en el cuadro actual; el montaje no cambia y el 3D la pinta girada (la
        // matriz de SceneInstance.World, no solo el giro sobre Y del montaje).
        anim.Seek(Time.FromSeconds(1.5).Ticks);
        session.SelectReference(resistor);
        float yaw0 = views.Layout.PlacementOf(resistor)!.RotationDegrees;
        Invoke("anim.autokey");
        session.Rotate();
        Invoke("anim.autokey");
        var expectedAxis = System.Numerics.Vector3.TransformNormal(System.Numerics.Vector3.UnitX, System.Numerics.Matrix4x4.CreateRotationY((yaw0 + 90) * MathF.PI / 180f));
        System.Numerics.Vector3 paintedAxis = default;
        for (int i = 0; i < 40; i++)
        {
            await Task.Delay(50);
            if (Canvas.Assembly.PaintedWorld(resistor) is { } pw) paintedAxis = System.Numerics.Vector3.TransformNormal(System.Numerics.Vector3.UnitX, pw);
            if (System.Numerics.Vector3.Distance(paintedAxis, expectedAxis) < 0.01f) break;
        }

        if (System.Numerics.Vector3.Distance(paintedAxis, expectedAxis) >= 0.01f || views.Layout.PlacementOf(resistor)!.RotationDegrees != yaw0)
        {
            throw new InvalidDataException($"Autoprueba: tras R con el autoclave el 3D pinta el eje X de {resistor} en {paintedAxis} (esperado {expectedAxis}) y el montaje gira {views.Layout.PlacementOf(resistor)!.RotationDegrees} (era {yaw0}).");
        }

        // Guardar y abrir: la animación vuelve del archivo con todo lo suyo (JSON generado, sin reflexión).
        using (var file = new MemoryStream())
        {
            session.Save(file, null);
            file.Position = 0;
            session.Load(file);
        }

        var reopened = session.Views.Assembly.Animation ?? throw new InvalidDataException("Autoprueba: la animación no volvió del archivo.");
        if (reopened.Markers.Count != 2 || reopened.Cameras.Count != 2 || reopened.Actions.Count != 4 || session.Views.Layout.PlacementOf(led)!.Position != origin)
        {
            throw new InvalidDataException($"Autoprueba: tras guardar y abrir hay {reopened.Markers.Count} marcadores (2), {reopened.Cameras.Count} cámaras (2) y {reopened.Actions.Count} acciones (4).");
        }

        string generated = await SelfTestGeneratedAsync(dist);
        Invoke("view.timeline");
        session.Clear();
        if (Timeline.Visibility != Visibility.Collapsed || anim.Open)
        {
            throw new InvalidDataException($"Autoprueba: al cerrar, el panel está {Timeline.Visibility} y la animación {(anim.Open ? "sigue abierta" : "cerrada")}.");
        }

        return $"animacion: panel bajo el lienzo ({diamonds} rombos y {markers} marcadores, {curveHits} puntos en Curvas), I puso {channels} canales, el autoclave dejó el montaje quieto y X = {xAtMid:0.00} mm a los 1,5 s, la cámara cambia por marcador (Cámara 1 → Cámara 2), reproducir pintó {painted} cuadros, R con el autoclave se pinta girado en el 3D, deshacer y rehacer quitan y devuelven el marcador de la segunda cámara, y guardar y abrir conserva todo{generated}\n";
    }

    /// <summary>
    /// Ronda A1: 30 canales animados (ubicación de 10 piezas) reproduciendo en la escena de 20 piezas y 30 cables, 5 s sin esperar al
    /// vsync, con el mismo camino que el panel (<c>AnimationSession.Tick</c> + pintar con la pose); cuadro medio y p95 contra el mismo bucle
    /// sin animación, lo que cuesta evaluar los 30 canales y lo que cuesta una edición con ellos.
    /// </summary>
    private static string MeasureAnimation(EditorSession session, Assembly3DView view)
    {
        var anim = session.Animation;
        var views = session.Views;
        var uids = views.Circuit.Components.Take(10).Select(c => c.Uid).ToList();
        var clock = Stopwatch.StartNew();
        views.EditAnimation("medir: 30 canales", m =>
        {
            m.Range = new TimeRange(0, 4 * Time.TicksPerSecond);
            foreach (string uid in uids)
                for (int axis = 0; axis < 3; axis++)
                    for (int second = 0; second <= 4; second++)
                        AnimationEdit.InsertKey(m, uid, AnimProperties.Location, axis, second * Time.TicksPerSecond, 40 * Math.Sin(second * 0.9 + axis) + 100 * axis);
        });
        double buildMs = clock.Elapsed.TotalMilliseconds;
        int channels = views.Assembly.Animation!.Actions.Sum(a => a.Channels.Count);
        clock.Restart();
        for (int i = 0; i < 20; i++) views.EditAnimation("medir: una clave", m => AnimationEdit.InsertKey(m, uids[0], AnimProperties.Location, 0, 4 * Time.TicksPerSecond + (i + 1) * 1000L, i));
        double editMs = clock.Elapsed.TotalMilliseconds / 20;

        // Lo que cuesta evaluar los 30 canales (sin pintar): 20 000 evaluaciones en tiempos distintos.
        anim.Open = true;
        clock.Restart();
        const int evaluations = 20_000;
        for (int i = 0; i < evaluations; i++) anim.PoseAt(i * (Time.TicksPerSecond / 60));
        double evaluateUs = clock.Elapsed.TotalMilliseconds * 1000 / evaluations;

        (double Mean, double P95, double Max, int Frames, double Fps, double Paint) Run(bool playing)
        {
            anim.Open = playing;
            if (playing) anim.TogglePlay(Stopwatch.GetTimestamp());
            var times = new List<double>(2048);
            double paint = 0;
            var wall = Stopwatch.StartNew();
            while (wall.Elapsed.TotalSeconds < 5)
            {
                long t = Stopwatch.GetTimestamp();
                if (playing) anim.Tick(t);
                view.Camera.Orbit(0.002f, 0);
                long p = Stopwatch.GetTimestamp();
                // Con lectura del cuadro a CPU: espera a que la GPU lo termine (sin ella, con la ventana fuera de pantalla, Present no frena y solo se mide lo que tarda en mandar las órdenes).
                view.Paint(read: true);
                paint += Stopwatch.GetElapsedTime(p).TotalMilliseconds;
                times.Add(Stopwatch.GetElapsedTime(t).TotalMilliseconds);
            }

            if (playing) anim.TogglePlay(Stopwatch.GetTimestamp());
            times.Sort();
            return (times.Average(), times[(int)(times.Count * 0.95)], times[^1], times.Count, times.Count / wall.Elapsed.TotalSeconds, paint / times.Count);
        }

        var still = Run(playing: false);
        var play = Run(playing: true);
        string F(double v) => v.ToString("0.00", CultureInfo.InvariantCulture);
        return $"animacion_30_canales: cuadro medio {F(play.Mean)} ms (pintar y leer {F(play.Paint)}), p95 {F(play.P95)} ms, máximo {F(play.Max)} ms ({play.Fps:0} cuadros/s con la GPU terminando cada uno, {play.Frames} cuadros en 5 s; {channels} canales, {uids.Count} piezas) contra {F(still.Mean)} ms medio (pintar {F(still.Paint)}) y p95 {F(still.P95)} ms sin animación\n" +
            $"animacion_evaluar_us: {evaluateUs:0.0} (los {channels} canales en un instante)\n" +
            $"animacion_clave_ms: {editMs:0.00} (una clave con {channels} canales, un paso de deshacer; armar los {channels} canales en una edición: {buildMs:0.0})\n";
    }
}
