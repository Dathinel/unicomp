// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using System.Numerics;
using Unicomp.App.Views.Canvas;
using Unicomp.Core.Cad.Kernel;
using Unicomp.Core.Circuit;
using Unicomp.Core.Editor;
using Unicomp.Core.Mechanics;
using Unicomp.Core.Nets;

namespace Unicomp.App.Shell;

/// <summary>
/// Autoprueba del ensamblaje (ronda C4, diseno-cad.md §10): la estación en MDF con un KY-024 en el circuito a 113,7 Hz; grados de
/// libertad (el rotor gira en Y); la cara bajo el ratón resaltada por el búfer de identificadores; selección por caja; arrastrar el
/// rotor (un paso de deshacer); el estudio de movimiento conducido por el KY-024, con los imanes pasando sobre el 49E a la frecuencia
/// a la que pulsa DO en la simulación; interferencias (ninguna; un M8 × 80 choca con la cúpula y bloquea Fabricar); explosionado
/// automático. Deja <c>autoprueba-ensamblaje.png</c> (la ventana) y <c>autoprueba-ensamblaje-3d.png</c> (explosionado, 1920 × 1080).
/// </summary>
internal sealed partial class MainWindow
{
    private async Task<string> SelfTestAssemblyAsync(string dist)
    {
        var session = Session!;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        using (var stream = File.OpenRead(Path.Combine(EditorServices.GuidesDirectory, "estacion-mecanica.unicomp"))) session.Load(stream);
        var views = session.Views;
        // El KY-024 de la estación cableado al NodeMCU como en los instrumentos: 150 km/h = 113,7 imanes por segundo.
        string micro = views.AddComponent("NodeMCU_32S");
        string ky = views.AddComponent("KY-024");
        string rh = views.AddComponent("Resistencia_1M", anchor3D: new Hole("c", 2));
        void Wire(string a, string pa, string b, string pb, string color) => views.Connect3D(Terminal.Of(new PinRef(a, pa)), Terminal.Of(new PinRef(b, pb)), color);
        Wire(micro, "3V3", ky, "+", "rojo");
        Wire(micro, "GND", ky, "G", "negro");
        Wire(micro, "G34", ky, "AO", "amarillo");
        Wire(micro, "G27", ky, "DO", "verde");
        Wire(ky, "DO", rh, "1", "verde");
        Wire(rh, "2", ky, "CURSOR", "azul");
        session.ViewsChanged();
        session.TurnTo(ky, 0.5144);
        session.SetStimulus(ky, 113.7);
        var model = views.Assembly.Mechanics;
        // El motor del estudio lee el KY-024 por su referencia (la de la guía es KY1).
        if (model.MotionStudies[0].Motors[0].Sensor != ky)
            views.EditMechanics("sensor del estudio", m => m.MotionStudies[0] = m.MotionStudies[0] with { Motors = [m.MotionStudies[0].Motors[0] with { Sensor = ky }] });

        void Need(bool ok, string what)
        {
            if (!ok) throw new InvalidDataException("Autoprueba (ensamblaje): " + what);
        }

        Invoke("view.mechanics");
        Refresh();
        var view = Canvas.Mechanics;
        await view.Ready;
        var panel = view.Panel ?? throw new InvalidDataException("Autoprueba (ensamblaje): la pestaña Mecánica no cargó.");
        var solution = panel.Assembly;
        var rotor = solution.Bodies.Single(b => b.Name == "Rotor");
        Need(solution.Converged && solution.Issues.Count == 0 && solution.Degrees == 1 && rotor.Text == "1 (gira en Y)", $"grados: {solution.Degrees}, rotor «{rotor.Text}», {solution.Issues.Count} relaciones en rojo");
        model = views.Assembly.Mechanics;
        string Id(string name) => model.Parts.First(p => p.Name == name).Id;

        // La cara bajo el ratón: un punto de un pincho del rotor, proyectado con la cámara del lienzo.
        var a3d = Canvas.Assembly;
        a3d.Invalidate();
        await Task.Delay(200);
        var skewers = model.Parts.Where(p => p.Name.StartsWith("Pincho del rotor", StringComparison.Ordinal)).ToList();
        Views.Canvas.Logic.IdHit hovered = default;
        Windows.Foundation.Point at = default;
        foreach (var s in skewers)
        {
            var f = Rigid.FromPose(s.Pose);
            var mid = f.Apply(new Point3d(0, 50, 0));
            at = a3d.ScreenPoint(new Vector3((float)mid.X, (float)mid.Y, (float)mid.Z) * 0.001f);
            hovered = a3d.HoverAt(at);
            if (a3d.ItemOf(hovered)?.PartId is { } hit && model.Parts.First(p => p.Id == hit).Group == "Rotor") break;
        }
        var hoveredItem = a3d.ItemOf(hovered);
        Need(hoveredItem is not null && hovered.Face > 0 && model.Parts.First(p => p.Id == hoveredItem.PartId).Group == "Rotor", $"el ratón sobre un pincho del rotor no resaltó una cara del rotor (salió {hovered})");
        var hoveredRef = view.RefOf(hoveredItem!, hovered.Face);
        Need(hoveredRef is not null, "la cara bajo el ratón no dio una referencia de relación");

        // Selección por caja: una ventana alrededor del rotor elige todas sus piezas.
        var rotorParts = model.Parts.Where(p => p.Group == "Rotor").Select(p => p.Id).ToHashSet(StringComparer.Ordinal);
        var corners = a3d.MechanicsItems!.Where(i => rotorParts.Contains(i.PartId)).SelectMany(i => Enumerable.Range(0, 8).Select(k =>
            a3d.ScreenPoint(Vector3.Transform(new Vector3((k & 1) == 0 ? i.Mesh.Min.X : i.Mesh.Max.X, (k & 2) == 0 ? i.Mesh.Min.Y : i.Mesh.Max.Y, (k & 4) == 0 ? i.Mesh.Min.Z : i.Mesh.Max.Z), i.World)))).ToList();
        var box = new Windows.Foundation.Rect(new Windows.Foundation.Point(corners.Min(p => p.X) - 4, corners.Min(p => p.Y) - 4), new Windows.Foundation.Point(corners.Max(p => p.X) + 4, corners.Max(p => p.Y) + 4));
        var inside = a3d.PartsInside(box);
        var crossing = a3d.IdsIn(box).Select(h => a3d.ItemOf(h.Hit)?.PartId).OfType<string>().ToHashSet(StringComparer.Ordinal);
        Need(rotorParts.IsSubsetOf(inside) && crossing.Overlaps(rotorParts), $"la caja eligió {inside.Count} piezas enteras y vio {crossing.Count}; faltan del rotor: {string.Join(", ", rotorParts.Except(inside))}");
        view.SelectMany(inside, add: false);
        await view.Ready;

        // Un clic sin mover sobre el rotor (que se puede arrastrar: tiene un grado) lo elige, no lo arrastra ni deja un paso de deshacer.
        string undoClick = views.History.UndoLabel ?? "";
        view.Select(null);
        await view.Ready;
        a3d.ClickMechanicsAt(at);
        await view.Ready;
        Need(view.SelectedPart is { } clicked && rotorParts.Contains(clicked) && (views.History.UndoLabel ?? "") == undoClick,
            $"un clic sobre el rotor eligió «{view.SelectedPart}» (deshacer: «{views.History.UndoLabel}»)");

        // Arrastrar el pincho 1 un cuarto de vuelta: el rotor gira en su 608 y nada más se mueve; soltar es un paso de deshacer.
        string undoBefore = views.History.UndoLabel ?? "";
        string skewer = skewers[0].Id, bearing = Id("Rodamiento del spinner");
        var axis = Rigid.FromPose(model.Parts.First(p => p.Id == bearing).Pose).T;
        var grab = Rigid.FromPose(skewers[0].Pose).Apply(new Point3d(0, 50, 0));
        var rel = Vec.Sub(grab, axis);
        var target = Vec.Add(axis, new Point3d(rel.Z, rel.Y, -rel.X));
        view.Drag(skewer, grab, target);
        view.Drag(skewer, grab, null);
        await view.Ready;
        model = views.Assembly.Mechanics;
        var dragged = Rigid.FromPose(model.Parts.First(p => p.Id == skewer).Pose).Apply(new Point3d(0, 50, 0));
        // El giro en el plano normal al eje (Y): el punto agarrado está 8,5 mm por encima del 608 y el ángulo en 3D no es el giro.
        static Point3d Flat(Point3d v) => new(v.X, 0, v.Z);
        var (grabFlat, draggedFlat) = (Flat(Vec.Sub(grab, axis)), Flat(Vec.Sub(dragged, axis)));
        double turned = Math.Atan2(Vec.Cross(grabFlat, draggedFlat).Y, Vec.Dot(grabFlat, draggedFlat)) * 180 / Math.PI;
        var bearingNow = Rigid.FromPose(model.Parts.First(p => p.Id == bearing).Pose).T;
        Need(Math.Abs(Math.Abs(turned) - 90) < 0.5 && Vec.Distance(bearingNow, axis) < 1e-3 && (views.History.UndoLabel ?? "") != undoBefore, $"arrastrar giró el rotor {turned:0.##}° y el 608 se apartó {Vec.Distance(bearingNow, axis):0.###} mm");
        string dragUndo = views.History.UndoLabel ?? "";
        session.Undo();
        Refresh();
        await view.Ready;

        // Estudio de movimiento con el KY-024: el motor toma los 113,7 Hz y los imanes pasan sobre el 49E a esa frecuencia.
        var motion = await view.RunStudyAsync() ?? throw new InvalidDataException("Autoprueba (ensamblaje): el estudio no corrió.");
        model = views.Assembly.Mechanics;
        string[] magnets = [.. model.Parts.Where(p => p.Name.StartsWith("Imán", StringComparison.Ordinal)).Select(p => p.Id)];
        var magnet1 = Rigid.FromPose(model.Parts.First(p => p.Id == magnets[0]).Pose).T;
        var passes = motion.Passes(magnets, new Point3d(magnet1.X, magnet1.Y - 8, magnet1.Z), axis, new Point3d(0, 1, 0));
        double passHz = (passes.Count - 1) / (passes[^1] - passes[0]);
        var speed = motion.Speeds["MT1"];
        Need(motion.Converged && motion.FirstCollision is null && speed.Source.Contains(ky, StringComparison.Ordinal) && Math.Abs(passHz - 113.7) < 0.01,
            $"estudio: {speed.Source}; {passes.Count} pasos de imán a {passHz:0.###} Hz; choque en {motion.FirstCollision}: {motion.Collision}");
        // La simulación eléctrica del mismo circuito: DO baja una vez por imán.
        double doHz;
        using (var live = new LiveSimulation(views.Catalog))
        {
            live.Set(views.Circuit);
            live.Advance(0.05);
            var falls = new List<double>();
            bool high = false;
            for (int k = 1; k <= 600; k++)
            {
                var snap = live.Advance(LiveSimulation.StepSeconds);
                double v = snap.Voltage(new PinRef(ky, "DO")) ?? 0;
                if (!high && v > 1.65) high = true;
                else if (high && v < 1.65) { high = false; falls.Add(k * LiveSimulation.StepSeconds); }
            }
            doHz = falls.Count > 1 ? (falls.Count - 1) / (falls[^1] - falls[0]) : double.NaN;
        }
        Need(Math.Abs(doHz - passHz) < passHz * 0.01, $"DO de la simulación pulsa a {doHz:0.##} Hz y los imanes pasan a {passHz:0.##} Hz");
        view.ShowStudyAt(0.37);

        // Interferencias: ninguna; con un M8 × 80 la caña atraviesa la cúpula del difusor y Fabricar no exporta.
        var clean = await view.CheckInterferenceAsync() ?? throw new InvalidDataException("Autoprueba (ensamblaje): sin interferencias.");
        Need(!clean.Interferences.Any(), "la estación tiene choques: " + string.Join("; ", clean.Interferences.Select(c => c.Text())));
        await view.Ready;
        Need(view.Panel!.Checks.Any(c => c.Id == "choques" && !c.Blocks), "las interferencias no salen en Comprobaciones");
        string bolt = Id("Tornillo M8 × 60");
        views.EditMechanics("tornillo largo", m =>
        {
            int i = m.Parts.FindIndex(p => p.Id == bolt);
            m.Parts[i] = m.Parts[i] with { Name = "Tornillo M8 × 80", DefinitionId = "DIN933-M8x80" };
        });
        // Sin pulsar I: Fabricar comprueba las interferencias él mismo y no exporta (D-015).
        await view.Ready;
        Need(view.InterferenceReport is null, "la comprobación del M8 × 60 seguía valiendo con el M8 × 80");
        string blockedDir = Path.Combine(dist, "autoprueba-ensamblaje-bloqueada");
        if (Directory.Exists(blockedDir)) Directory.Delete(blockedDir, true);
        var (written, blockers) = await view.ExportToAsync(blockedDir);
        var longBolt = view.InterferenceReport ?? throw new InvalidDataException("Autoprueba (ensamblaje): Fabricar no comprobó las interferencias.");
        var clash = longBolt.Interferences.SingleOrDefault();
        Need(written.Count == 0 && !Directory.Exists(blockedDir) && clash is not null && clash.A == bolt && blockers.Any(b => b.Contains("Cúpula", StringComparison.Ordinal)),
            $"el M8 × 80 dio {longBolt.Interferences.Count()} choques, Fabricar escribió {written.Count} archivos y bloquea «{string.Join("; ", blockers)}»");
        string clashText = clash!.Text(id => views.Assembly.Mechanics.Parts.First(p => p.Id == id.Split('#')[0]).Name);
        session.Undo();
        Refresh();
        await view.Ready;

        // Explosionado automático (ya viene en la guía): explosionado entero para la captura en 3D, y vuelta.
        int steps = views.Assembly.Mechanics.Explode.Count;
        Need(steps >= 10, $"la estación trae {steps} pasos de explosionado");
        view.SetExplode(1);
        var items = a3d.MechanicsItems!;
        var exploded = items.First(i => i.PartId == bearing).World.Translation.Y * 1000 - (float)axis.Y;
        Need(exploded > 60, $"explosionada, el rotor subió {exploded:0.#} mm");
        var camera = Services.Capture.CaptureCamera.Perspective(Views.Mechanics.Logic.MechanicsPanel.FocusBounds(items), 1920f / 1080f, 35, 20);
        byte[] render = a3d.RenderScene(1920, 1080, camera);
        File.WriteAllBytes(Path.Combine(dist, "autoprueba-ensamblaje-3d.png"), await PngImage.EncodeAsync(render, 1920, 1080));

        // La ventana: el estudio a mitad, la cara bajo el ratón resaltada y la sección Ensamblaje a la vista.
        view.SetExplode(0);
        view.ShowStudyAt(0.37);
        a3d.HoverAt(at);
        view.ShowAssembly();
        a3d.Invalidate();
        await Task.Delay(400);
        byte[] pixels = CaptureWindow(out int w, out int h);
        File.WriteAllBytes(Path.Combine(dist, "autoprueba-ensamblaje.png"), await PngImage.EncodeAsync(pixels, w, h));

        // Los editores: ordenar un paso del explosionado y crear un estudio con un motor en el eje del 608 (cada uno, un paso de deshacer).
        var firstStep = views.Assembly.Mechanics.Explode[0].Id;
        Need(view.MoveExplodeStep(0, 1) && views.Assembly.Mechanics.Explode[1].Id == firstStep && view.SetExplodeDistance(1, "25") && views.Assembly.Mechanics.Explode[1].Distance == 25,
            "no se pudo bajar el primer paso del explosionado ni cambiar su distancia");
        session.Undo();
        session.Undo();
        int studies = views.Assembly.Mechanics.MotionStudies.Count;
        view.NewStudy(MateRef.AxisY(bearing));
        Need(views.Assembly.Mechanics.MotionStudies.Count == studies + 1, "«Motor en el 3D» no creó el estudio");
        session.Undo();
        Refresh();
        await view.Ready;
        Need(views.Assembly.Mechanics.Explode[0].Id == firstStep && views.Assembly.Mechanics.MotionStudies.Count == studies, "deshacer no devolvió el explosionado y los estudios");

        a3d.HoverAt(null);
        view.SetExplode(0);
        session.Clear();
        Invoke("view.assembly");
        Refresh();
        return string.Create(CultureInfo.InvariantCulture,
            $"ensamblaje: estación con {model.Mates.Count} relaciones, {solution.Degrees} grado (Rotor {rotor.Text}) resuelto en {solution.Elapsed.TotalMilliseconds:0.#} ms; cara resaltada {hovered.Item}/{hovered.Face} ({hoveredRef!.Kind} de {hoveredItem!.PartId}); caja: {inside.Count} piezas enteras, {crossing.Count} vistas; un clic sin mover elige el rotor; arrastrar giró el rotor {turned:0.#} grados («{dragUndo}»); estudio: {speed.Source}, {passes.Count} imanes a {passHz:0.###} Hz, DO de la simulación a {doHz:0.##} Hz, sin choques; interferencias: {clean.Candidates} pares cerca en {clean.Elapsed.TotalMilliseconds:0} ms, ninguna; M8x80: «{clashText}» bloquea Fabricar sin pulsar I; explosionado de {steps} pasos (rotor +{exploded:0} mm); {clock.Elapsed.TotalSeconds:0.0} s; capturas autoprueba-ensamblaje.png {w}x{h} y autoprueba-ensamblaje-3d.png\n");
    }
}
