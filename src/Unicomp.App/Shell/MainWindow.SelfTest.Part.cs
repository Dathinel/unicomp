// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Diagnostics;
using System.Globalization;
using Unicomp.App.Services.Settings;
using Unicomp.App.Views.Canvas;
using Unicomp.Core.Cad;
using Unicomp.Core.Cad.Kernel;

namespace Unicomp.App.Shell;

/// <summary>
/// Autoprueba del contexto Pieza, ronda C2.9 (diseno-cad.md §10): en Mecánica crea una pieza, dibuja la base de una caja de
/// 80 × 60 totalmente definida, la extruye 30, le redondea la tapa, la vacía, pone 4 agujeros M3 avellanados, comprueba el
/// volumen, la vista previa en vivo (sin paso de deshacer), F4 sobre un redondeo que no cabe, la barra de retroceso y
/// suprimir; deja <c>autoprueba-pieza.png</c> (la ventana) y <c>autoprueba-pieza-3d.png</c> (la pieza a 1920 × 1080) y
/// deshace todo hasta dejar el montaje sin piezas.
/// </summary>
internal sealed partial class MainWindow
{
    private async Task<string> SelfTestPartAsync(string dist)
    {
        var session = Session!;
        var part = session.Part;
        var sketch = session.Sketch;
        var view = Canvas.Part;
        var clock = Stopwatch.StartNew();
        if (part.Service.Kernel is null) throw new InvalidDataException("Autoprueba (pieza): sin kernel: " + part.Service.KernelMissing);

        void Need(bool ok, string what)
        {
            if (!ok) throw new InvalidDataException($"Autoprueba (pieza): {what}. Estado: {(part.Definition is { } d ? PartPanel(d) : "sin pieza")}. Aviso: {part.Notice}");
        }

        string PartPanel(PartDefinition d) => Views.Mechanics.Logic.PartPanel.Status(d, view.Result);

        async Task<PartResult> Settled(string what)
        {
            Refresh();
            var r = await view.SettleAsync() ?? throw new InvalidDataException($"Autoprueba (pieza): no regeneró tras {what}.");
            return r;
        }

        Invoke("view.mechanics");
        Invoke("part.new");
        await Task.Delay(100);
        Need(Canvas.View == CanvasView.Mechanics && Canvas.PartOpen && !Canvas.SketchOpen && view.Visibility == Microsoft.UI.Xaml.Visibility.Visible && Toolbar.Visibility != Microsoft.UI.Xaml.Visibility.Visible, "Pieza nueva no abrió el contexto Pieza en Mecánica");
        var def = part.Definition!;
        Need(session.Views.Assembly.Mechanics.Parts.Any(p => p.Kind == Core.Mechanics.PartKind.Modeled && p.DefinitionId == def.Id), "la pieza nueva no tiene su instancia Modeled");

        // Boceto de la base, totalmente definido con el resolvedor de C1, y vuelta a la pieza.
        Invoke("part.sketch");
        Need(Canvas.SketchOpen, "S no abrió el boceto");
        Need(sketch.SetVariable("ancho_caja", "80", "mm", "caja de la autoprueba"), "variable ancho_caja");
        Invoke("sketch.rectangle");
        sketch.Click(0, 0);
        sketch.Click(78, 61);
        var lines = sketch.Sketch!.Entities.Where(e => e.Kind == SketchEntityKind.Line).ToList();
        sketch.SelectOnly(lines[0].A!);
        Invoke("sketch.fixed");
        foreach (var (line, expr) in new[] { (lines[0].Id, "ancho_caja"), (lines[1].Id, "60") })
        {
            sketch.SelectOnly(line);
            string id = sketch.AddDimension() ?? throw new InvalidDataException("Autoprueba (pieza): no se pudo acotar la base.");
            sketch.EditingDimension = null;
            Need(sketch.SetExpression(id, expr), $"cota {expr}");
        }
        Need(sketch.Result.FullyConstrained, "la base no quedó totalmente definida");
        Invoke("view.part");
        Need(Canvas.PartOpen && !Canvas.SketchOpen, "«Volver a la pieza» no volvió al contexto Pieza");

        // Extruir 30, redondear la tapa, vaciar por abajo y 4 M3 avellanados en la tapa.
        Invoke("part.extrude");
        string extrude = part.Selected!;
        Need(part.SetParam(extrude, "distance", "30"), "distancia 30");
        var r = await Settled("extruir");
        Need(r.Of(extrude)?.Status == FeatureStatus.Ok && Math.Abs(Volume(part, r) - 80 * 60 * 30) < 1e-3, $"la extrusión dio {Volume(part, r):0.###} mm³");
        var top = r.Body!.Names.Select((n, i) => (n, i)).First(x => x.n == new TopoName(extrude, "cap-end"));
        var bottom = r.Body.Names.Select((n, i) => (n, i)).First(x => x.n == new TopoName(extrude, "cap-start"));
        TopoRef Face(PartResult result, int index) => part.Service.Use(def.Id, k => new PartRegenerator(k, part.Service.Cache).FaceRef(result.Body!, index + 1));
        var topRef = Face(r, top.i);
        var bottomRef = Face(r, bottom.i);

        Invoke("part.fillet");
        string fillet = part.Selected!;
        part.Update(fillet, f => f.With("radius", "4").WithRefs("faces", topRef));
        Invoke("part.shell");
        string shell = part.Selected!;
        part.Update(shell, f => f.With("thickness", "2").WithRefs("faces", bottomRef));
        // Boceto de puntos en la tapa (el plano se elige por su cara, como en el inspector).
        Invoke("part.sketch");
        string holes = part.Selected!;
        part.Update(holes, f => f.WithRefs("plane", new TopoRef { Feature = extrude, Role = "cap-end" }));
        Invoke("sketch.point");
        foreach (var (x, y) in new[] { (8.0, 8.0), (72.0, 8.0), (72.0, 52.0), (8.0, 52.0) }) sketch.Click(x, y);
        Invoke("view.part");
        part.Select(holes);
        Invoke("part.hole");
        string hole = part.Selected!;
        part.Update(hole, f => f.With("type", "countersink").With("end", "blind").With("depth", "2"));
        r = await Settled("los agujeros");
        Need(r.FirstError is null && !r.Blocks, "la caja tiene algo en rojo o en ámbar: " + string.Join("; ", r.Features.Where(x => x.Message is not null).Select(x => $"{x.FeatureId}: {x.Message}")));
        double box = Volume(part, r);
        int countersinks = r.Body!.Names.Count(n => n.Feature == hole && n.Entity?.EndsWith("/csk", StringComparison.Ordinal) == true);
        Need(countersinks == 4, $"salieron {countersinks} avellanados (4 esperados)");
        Need(box > 15000 && box < 30000, $"la caja vaciada pesa {box:0} mm³");
        double regenMs = r.Elapsed.TotalMilliseconds;

        // Vista previa en vivo: regenera una copia sin tocar el historial.
        string undoBefore = session.Views.History.UndoLabel ?? "";
        var copy = part.Definition!.Clone();
        int operations = copy.Features.Count;
        copy.Features[copy.IndexOf(fillet)] = copy.Find(fillet)!.With("radius", "6");
        var previewClock = Stopwatch.StartNew();
        var preview = await part.Service.RegenerateAsync(copy, part.Context(copy));
        double previewMs = previewClock.Elapsed.TotalMilliseconds;
        Need(preview.Of(fillet)?.Status == FeatureStatus.Ok && (session.Views.History.UndoLabel ?? "") == undoBefore, "la vista previa falló o dejó un paso de deshacer");

        Canvas.Assembly.Invalidate();
        Refresh();
        await Task.Delay(300);
        byte[] pixels = CaptureWindow(out int w, out int h);
        File.WriteAllBytes(Path.Combine(dist, "autoprueba-pieza.png"), await PngImage.EncodeAsync(pixels, w, h));
        var scene = Canvas.ModeledItems();
        Need(scene.Count > 0, "la pieza no llegó a la escena 3D");
        // El encuadre del contexto Pieza: la caja entera en el lienzo estrecho (con el panel de la pieza abierto).
        int outside = Canvas.Assembly.CornersOutside(Views.Mechanics.Logic.MechanicsPanel.Bounds(scene));
        Need(outside == 0, $"la caja de la pieza no cabe en el lienzo: {outside} esquinas fuera ({Canvas.Assembly.ActualWidth:0}×{Canvas.Assembly.ActualHeight:0})");
        var camera = Services.Capture.CaptureCamera.Perspective(Views.Mechanics.Logic.MechanicsPanel.Bounds(scene), 1920f / 1080f, 35, 25);
        byte[] render = Canvas.Assembly.RenderScene(1920, 1080, camera);
        File.WriteAllBytes(Path.Combine(dist, "autoprueba-pieza-3d.png"), await PngImage.EncodeAsync(render, 1920, 1080));

        // Elegir en el 3D: con «Aristas sueltas» del redondeo armado, un clic junto al borde x = 80 de la tapa elige esa arista.
        part.Select(fillet);
        view.ArmPick(fillet, "edges");
        var pose = part.Instance(def)?.Pose ?? default;
        var target = System.Numerics.Vector3.Transform(new System.Numerics.Vector3(79.5f, 30f, -30f) * 0.001f, Core.Mechanics.MechanicsMesh.World(pose));
        Need(view.PickAt(new Core.Geometry.Ray(target + System.Numerics.Vector3.UnitY * 0.5f, -System.Numerics.Vector3.UnitY)), "el clic en el 3D no eligió la arista");
        var picked = part.Definition!.Find(fillet)!.RefList("edges");
        Need(picked.Count == 1 && picked[0].Faces is { Count: 2 } faces && faces.Any(x => x.Role == "cap-end"), $"el clic eligió {string.Join(", ", picked)}");
        r = await Settled("elegir la arista en el 3D");
        Need(r.FirstError is null && Math.Abs(Volume(part, r) - box) < 1e-6, "el redondeo con la arista elegida en el 3D cambió la caja");
        view.ArmPick(null, "");

        // F4: un redondeo que no cabe queda en rojo, lo de después en espera, y F4 lo elige.
        part.SetParam(fillet, "radius", "40");
        r = await Settled("el redondeo de 40");
        Need(r.Of(fillet)?.Status == FeatureStatus.Error && r.Of(hole)?.Status == FeatureStatus.Blocked, "el redondeo de 40 no quedó en rojo con lo de después en espera");
        part.Select(null);
        Invoke("part.firstError");
        Need(part.Selected == fillet, "F4 no fue al redondeo en rojo");
        string redMessage = r.Of(fillet)!.Message ?? "";
        Invoke("edit.undo");
        r = await Settled("deshacer el redondeo de 40");
        Need(r.FirstError is null && Math.Abs(Volume(part, r) - box) < 1e-6, "deshacer no devolvió la caja");
        Need(r.Rebuilt == 0, $"deshacer recalculó {r.Rebuilt} operaciones (la caché por huella debía devolverlas)");

        // Barra de retroceso tras la extrusión y suprimir el vaciado.
        part.Select(extrude);
        Invoke("part.rollback");
        r = await Settled("la barra de retroceso");
        Need(Math.Abs(Volume(part, r) - 80 * 60 * 30) < 1e-3 && r.Of(hole)?.Status == FeatureStatus.RolledBack, "la barra de retroceso no dejó solo la extrusión");
        Invoke("part.rollback");
        part.Select(shell);
        Invoke("part.suppress");
        r = await Settled("suprimir el vaciado");
        Need(r.Of(shell)?.Status == FeatureStatus.Suppressed && Volume(part, r) > box, "suprimir el vaciado no lo quitó");
        Invoke("part.suppress");

        // C2.7 en la app: una pared de MDF de 3 extruida T, cerrada, sigue al cambio de material en cadena y no sale de la escena.
        string wall = part.NewPart("Pared", "mdf", 3);
        Invoke("part.sketch");
        Invoke("sketch.rectangle");
        sketch.Click(0, 0);
        sketch.Click(150, 90);
        Invoke("view.part");
        Invoke("part.extrude");
        Need(part.SetParam(part.Selected!, "distance", "T"), "distancia T de la pared");
        r = await Settled("la pared");
        Need(r.FirstError is null && Math.Abs(Volume(part, r) - 150 * 90 * 3) < 1e-3, $"la pared de MDF dio {Volume(part, r):0.###} mm³");
        Invoke("part.close");
        Need(!Canvas.PartOpen, "Cerrar la pieza no volvió al montaje");
        int changed = Canvas.Mechanics.ChangeInChain("mdf", 3, "carton-corrugado-c", 3.3);
        var wallDef = session.Views.Assembly.Mechanics.FindDefinition(wall)!;
        string wallInstance = part.Instance(wallDef)!.Id;
        Need(changed >= 1 && Canvas.ModeledItems().Any(i => i.PartId == wallInstance), "al cambiar el MDF la pared cerrada salió de la escena");
        if (Canvas.Mechanics.RegeneratingModeled is { } regenerating) await regenerating;
        // La escena se rehace en el hilo de la interfaz tras la regeneración: con el equipo cargado 50 ms no bastaban.
        for (int tries = 0; tries < 200 && !Canvas.ModeledItems().Any(i => i.PartId == wallInstance && !i.Stale); tries++) await Task.Delay(50);
        wallDef = session.Views.Assembly.Mechanics.FindDefinition(wall)!;
        var wallResult = part.Current(wallDef);
        Need(wallResult is not null && Canvas.ModeledItems().Any(i => i.PartId == wallInstance && !i.Stale), "la pared cerrada no se regeneró tras cambiar el MDF");
        double wallVolume = part.Service.Use(wall, k => k.MassProperties(wallResult!.Body!.Shape).Volume);
        Need(Math.Abs(wallVolume - 150 * 90 * 3.3) < 1e-3, $"la pared cerrada dio {wallVolume:0.###} mm³ con cartón de 3,3");

        // Deshacer todo: el montaje vuelve sin piezas ni variables.
        int undos = 0;
        while ((session.Views.Assembly.Mechanics.PartDefinitions.Count > 0 || session.Views.Assembly.Mechanics.Variables.Count > 0) && session.Views.History.CanUndo && undos < 300)
        {
            Invoke("edit.undo");
            undos++;
        }
        Need(session.Views.Assembly.Mechanics.PartDefinitions.Count == 0 && session.Views.Assembly.Mechanics.Parts.Count == 0, "deshacer todo no dejó el montaje sin piezas");
        Invoke("part.close");
        Invoke("view.assembly");
        return string.Create(CultureInfo.InvariantCulture,
            $"pieza: arista elegida con el ratón en el 3D ({picked[0]}); pared de MDF cerrada pasada a cartón de 3,3 en cadena sin salir de la escena ({wallVolume:0} mm3); caja 80x60x30 con tapa redondeada r4, vaciada a 2 y 4 M3 avellanados ({box:0.0} mm3, {operations} operaciones) regenerada en {regenMs:0} ms; vista previa r6 en {previewMs:0} ms sin paso de deshacer; redondeo de 40 en rojo («{redMessage}») y F4 lo elige; deshacer sin recalcular; barra de retroceso y suprimir; {undos} deshacer lo dejan sin piezas; {clock.Elapsed.TotalSeconds:0.0} s; capturas autoprueba-pieza.png {w}x{h} y autoprueba-pieza-3d.png\n");
    }

    private static double Volume(PartSession part, PartResult r) => part.Service.Use(part.Definition!.Id, k => k.MassProperties(r.Body!.Shape).Volume);
}
