// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using Rodaje.Core.Timing;
using Unicomp.App.Services.Settings;
using Unicomp.App.Views.Canvas;
using Unicomp.Core.Animation;
using Unicomp.Core.Circuit;
using Unicomp.Core.Guides;
using Unicomp.Core.Nets;

namespace Unicomp.App.Shell;

/// <summary>
/// Autoprueba de la ronda A2 (animaciones generadas), dentro de la línea <c>animacion</c>: por las mismas acciones que el menú y la paleta,
/// la guía de la estación genera su montaje paso a paso (y se captura a mitad), el giro alrededor mira por su cámara, el explosionado de la
/// estación mecánica sale de sus pasos de C4, y una toma grabada con la simulación corriendo se reproduce igual dos veces y se deshace.
/// </summary>
internal sealed partial class MainWindow
{
    private async Task<string> SelfTestGeneratedAsync(string dist)
    {
        var session = Session!;
        var anim = session.Animation;
        void Need(bool ok, string what)
        {
            if (!ok) throw new InvalidDataException("Autoprueba (animaciones generadas): " + what + ".");
        }

        // 4.1: la guía de la estación, armada siguiendo su panel, genera su montaje sin tocar nada más.
        session.Clear();
        GuideReplay.Run(session, GuideJson.ReadFile(Path.Combine(EditorServices.GuidesDirectory, "estacion-meteorologica.json")));
        session.Analysis.Wait();
        session.ViewsChanged();
        SetView(CanvasView.Assembly);
        Invoke("anim.generateGuide");
        var model = session.Views.Assembly.Animation;
        double guideSeconds = model is null ? 0 : (model.Range.End - model.Range.Start) / (double)Time.TicksPerSecond;
        Need(model is { Markers.Count: > 70 } && guideSeconds >= 60 && model.Generated.Exists(g => g.Kind == GeneratedKind.Assembly), $"la guía generó {guideSeconds:0.0} s y {model?.Markers.Count ?? 0} marcadores");
        int guideSteps = model!.Markers.Count;
        anim.Seek(Time.FromSeconds(guideSeconds / 2).Ticks);
        Timeline.Tick(force: true);
        int hidden = session.Views.Layout.Placements.Count - session.Instances().Count(i => !i.Ghost);
        Need(hidden > 0, "a mitad del montaje ya se ven todas las piezas");
        Canvas.Assembly.Invalidate();
        // Armar la estación deja mucho trabajo encolado en la interfaz: se espera a que se vacíe (la captura salía con la escena de antes).
        for (int i = 0; i < 3; i++)
        {
            await UiIdleAsync();
            await Task.Delay(300);
        }

        Need(HintText.Text.Contains("Montaje paso a paso", StringComparison.Ordinal), $"la barra de estado dice «{HintText.Text}» al capturar el montaje paso a paso");
        File.WriteAllBytes(Path.Combine(dist, "autoprueba-animacion-guia.png"), await PngImage.EncodeAsync(CaptureWindow(out int w, out int h), w, h));

        // 4.3: el giro alrededor, mirando por su cámara.
        Invoke("anim.generateTurntable");
        Need(anim.LookThrough && anim.CameraAtCursor?.Name == "Giro", $"el giro mira por «{anim.CameraAtCursor?.Name}» ({anim.LookThrough})");
        Invoke("view.animLookThrough");
        Invoke("edit.undo");
        Need(session.Views.Assembly.Animation?.Cameras.Exists(c => c.Name == "Giro") == false, "deshacer no quitó el giro");

        // 4.4: una toma de la simulación (fuente y resistencia por los rieles) de algo más de un segundo, reproducida dos veces.
        session.Clear();
        var views = session.Views;
        string supply = views.AddComponent("Fuente_12V_5A");
        views.Connect3D(Terminal.Of(new PinRef(supply, "+V1")), Terminal.Of(new Hole("top+", 5)), "rojo");
        views.Connect3D(Terminal.Of(new PinRef(supply, "-V1")), Terminal.Of(new Hole("top-", 5)), "negro");
        views.AddComponent("Resistencia_1k", anchor3D: new Hole("c", 10));
        views.Connect3D(Terminal.Of(new Hole("top+", 8)), Terminal.Of(new Hole("a", 10)), "rojo");
        views.Connect3D(Terminal.Of(new Hole("e", 14)), Terminal.Of(new Hole("top-", 16)), "negro");
        session.ViewsChanged();
        session.Analysis.Wait();
        if (!_timelineOpen) Invoke("view.timeline");
        anim.GoToStart();
        Invoke("sim.toggle");
        await Task.Delay(200);
        Invoke("anim.recordTake");
        Need(Timeline.Recording, "«● Grabar toma» no empezó a grabar con la simulación en marcha");
        await Task.Delay(1500);
        Invoke("anim.recordTake");
        Invoke("sim.toggle");
        var take = session.Views.Assembly.Animation?.Generated.Find(g => g.Kind == GeneratedKind.SimulationTake);
        Need(take is not null && !session.Live.Running, "parar de grabar no dejó la pista de la toma");
        double seconds = double.Parse(take!.Params["seconds"], CultureInfo.InvariantCulture);
        Need(seconds > 0.1, $"la toma dura {seconds} s");
        string Shown(double at)
        {
            anim.Seek(Time.FromSeconds(at).Ticks);
            Timeline.Tick(force: true);
            var s = session.Live.Snapshot;
            return s is null ? "—" : $"{s.Time:R}|{string.Join(",", s.NodeVoltages.Select(v => v.ToString("R", CultureInfo.InvariantCulture)))}|{string.Join(",", s.Currents.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => kv.Value.ToString("R", CultureInfo.InvariantCulture)))}";
        }

        var times = Enumerable.Range(0, 10).Select(i => seconds * i / 10).ToList();
        var first = times.Select(Shown).ToList();
        var second = times.Select(Shown).ToList();
        Need(first.SequenceEqual(second) && first.All(s => s != "—") && session.Live.Replay is not null, $"la toma no se reproduce igual dos veces ({first.Zip(second).Count(p => p.First != p.Second)} cuadros distintos)");
        Invoke("edit.undo");
        Timeline.Tick(force: true);
        Need(session.Live.Replay is null && session.Views.Assembly.Animation?.Generated.Exists(g => g.Kind == GeneratedKind.SimulationTake) != true, "deshacer no quitó la toma");

        // Grabando, otro montaje (Nuevo): la toma era del anterior y no entra en el nuevo (revisión ucreva2, M1).
        Invoke("sim.toggle");
        await Task.Delay(200);
        Invoke("anim.recordTake");
        await Task.Delay(300);
        session.Clear();
        for (int i = 0; i < 40 && Timeline.Recording; i++) await Task.Delay(50);
        if (session.Live.Running) Invoke("sim.toggle");
        Need(!Timeline.Recording && session.Views.Assembly.Animation is null && !session.Views.Assembly.Mechanics.Files.Keys.Any(k => k.StartsWith(AnimationGenerator.TakeFolder, StringComparison.Ordinal)),
            "la toma grabada antes de empezar otro montaje acabó en el nuevo");

        // 4.2: el explosionado de la estación mecánica (pasos de C4) y el ensamblado, que lo sustituye.
        using (var stream = File.OpenRead(Path.Combine(EditorServices.GuidesDirectory, "estacion-mecanica.unicomp"))) session.Load(stream);
        SetView(CanvasView.Mechanics);
        int steps = session.Views.Assembly.Mechanics.Explode.Count;
        Invoke("anim.generateExplode");
        int moved = session.Views.Assembly.Animation?.Actions.Count ?? 0;
        Invoke("anim.generateAssemble");
        var generated = session.Views.Assembly.Animation?.Generated ?? [];
        Need(steps > 0 && moved > 0 && generated.Count == 1 && generated[0].Params["mode"] == "assemble", $"el explosionado de {steps} pasos animó {moved} piezas y dejó {generated.Count} generadas");
        SetView(CanvasView.Assembly);

        return $", y generadas (A2): la guía de la estación da {guideSeconds:0.0} s en {guideSteps} pasos ({hidden} piezas por llegar a mitad), el giro alrededor mira por su cámara, una toma de {seconds:0.00} s se reproduce igual dos veces y se deshace, y el explosionado de la estación mecánica anima {moved} piezas en {steps} pasos (también al revés)";
    }

    /// <summary>Espera a que la cola de la interfaz llegue a lo de baja prioridad: lo de antes (repintados, avisos, filas) ya se hizo.</summary>
    private Task UiIdleAsync()
    {
        var done = new TaskCompletionSource();
        if (!DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, done.SetResult)) done.SetResult();
        return done.Task;
    }
}
