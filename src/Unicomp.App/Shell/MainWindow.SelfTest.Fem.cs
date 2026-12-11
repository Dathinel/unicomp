// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Numerics;
using Unicomp.App.Views.Canvas;
using Unicomp.App.Views.Canvas.Logic;
using Unicomp.Core.Mechanics;

namespace Unicomp.App.Shell;

/// <summary>
/// Autoprueba de los esfuerzos de nivel 2 (diseno-mecanica.md §5.2–5.3, ronda M4.4): abre las monedas, crea un estudio de la viga del
/// pórtico (t_P1-P2_2), la empotra en una punta, la apoya en la otra y le carga 20 N hacia abajo en la cara de arriba, todo eligiendo
/// las caras en el 3D como el ratón; calcula, comprueba el mapa (la pieza en colores, el peor nodo marcado y el resto en fantasma),
/// deshace el estudio y deja <c>autoprueba-esfuerzos.png</c> (la ventana) y <c>autoprueba-esfuerzos-3d.png</c> (la viga a 1920 × 1080).
/// </summary>
internal sealed partial class MainWindow
{
    private async Task<string> SelfTestFemAsync(string dist)
    {
        var session = Session!;
        using (var stream = File.OpenRead(Path.Combine(EditorServices.GuidesDirectory, "monedas-mecanica.unicomp"))) session.Load(stream);
        Invoke("view.mechanics");
        Refresh();
        var view = Canvas.Mechanics;
        await view.Ready;
        var tube = session.Views.Assembly.Mechanics.Parts.Single(p => p.Name == "t_P1-P2_2");
        view.Select(tube.Id);
        await view.Ready;
        var study = view.NewFemStudy() ?? throw new InvalidDataException("Autoprueba: «Nuevo estudio» no creó el estudio.");
        await view.Ready;

        var item = Canvas.Assembly.MechanicsItems?.FirstOrDefault(i => i.PartId == tube.Id && !i.Ghost) ?? throw new InvalidDataException("Autoprueba: la viga no está en el 3D.");
        var faces = IdBuffer.FittedFaces(item.Mesh) ?? throw new InvalidDataException("Autoprueba: la viga no tiene caras.");
        // Lo largo de la viga en su marco; las dos caras de las puntas y la de arriba en el ensamble (y arriba).
        var size = item.Mesh.Max - item.Mesh.Min;
        var axis = size.X >= size.Y && size.X >= size.Z ? Vector3.UnitX : size.Y >= size.Z ? Vector3.UnitY : Vector3.UnitZ;
        static Vector3 V(Core.Cad.Kernel.Point3d p) => new((float)p.X, (float)p.Y, (float)p.Z);
        var planes = faces.Where(f => f.Kind == MateGeometry.Plane && !f.Rough).ToList();
        var ends = planes.Where(f => Math.Abs(Vector3.Dot(V(f.Direction), axis)) > 0.99f).OrderBy(f => Vector3.Dot(V(f.Origin), axis)).ToList();
        var rotation = MechanicsMesh.World(tube.Pose);
        var top = planes.MaxBy(f => Vector3.TransformNormal(V(f.Direction), rotation).Y * f.Area);
        if (ends.Count < 2 || top is null) throw new InvalidDataException($"Autoprueba: la viga tiene {ends.Count} caras de punta.");

        void Pick(FemConditionKind kind, MeshFace face, double value = 0)
        {
            view.ArmFemPick(kind, value);
            var it = Canvas.Assembly.MechanicsItems!.First(i => i.PartId == tube.Id && !i.Ghost);
            if (!view.PickForFem(it, face.Index + 1)) throw new InvalidDataException("Autoprueba: el clic de la cara no llegó al estudio.");
        }
        Pick(FemConditionKind.Fixed, ends[0]);
        await view.Ready;
        Pick(FemConditionKind.Slider, ends[^1]);
        await view.Ready;
        Pick(FemConditionKind.Force, top, 20);
        await view.Ready;
        var conditions = view.ChosenFemStudy?.Conditions ?? [];
        if (conditions.Count != 3) throw new InvalidDataException($"Autoprueba: el estudio tiene {conditions.Count} condiciones en vez de 3.");

        var run = await view.RunFemAsync() ?? throw new InvalidDataException("Autoprueba: el estudio no se calculó.");
        var scene = Canvas.Assembly.MechanicsItems ?? [];
        int mapped = scene.Count(i => i.Map), ghosts = scene.Count(i => i.Ghost);
        if (mapped < 2 || ghosts == 0 || view.FemOverlay is null || !run.Solution.Converged || run.MaxVonMises <= 0 || run.MaxDisplacement <= 0)
            throw new InvalidDataException($"Autoprueba: el mapa pintó {mapped} piezas en color y {ghosts} en fantasma; convergió {run.Solution.Converged}, σ {run.MaxVonMises}, δ {run.MaxDisplacement}.");

        // El mapa usa la escala entera (no un solo color): cuántos vértices caen en cada banda, de azul a rojo.
        var bands = new int[5];
        foreach (var color in view.FemOverlay.Value.Map.Colors)
            bands[Enumerable.Range(0, 5).MinBy(i => (Core.Mechanics.Fem.FemRun.Ramp(i / 4.0) - color).LengthSquared())]++;
        if (bands.Count(b => b > 0) < 3) throw new InvalidDataException($"Autoprueba: el mapa de colores usa {string.Join(", ", bands)} vértices por banda.");
        Canvas.Assembly.Fit([Views.Mechanics.Logic.MechanicsPanel.Bounds([.. scene.Where(i => i.Map)])]);
        view.ShowFemResult();
        await Task.Delay(600);
        byte[] pixels = CaptureWindow(out int w, out int h);
        File.WriteAllBytes(Path.Combine(dist, "autoprueba-esfuerzos.png"), await PngImage.EncodeAsync(pixels, w, h));
        var bounds = Views.Mechanics.Logic.MechanicsPanel.Bounds([.. scene.Where(i => i.Map)]);
        var camera = Services.Capture.CaptureCamera.Perspective(bounds, 1920f / 1080f, 35, 25);
        byte[] render = Canvas.Assembly.RenderScene(1920, 1080, camera);
        // Lo pintado tiene que ser el mapa: píxeles azules o cian (B alto, R bajo), que la escena sin mapa no tiene.
        int mappedNow = Canvas.Assembly.MechanicsItems?.Count(i => i.Map) ?? 0, cool = 0;
        for (int i = 0; i + 3 < render.Length; i += 4)
            if (render[i] > 150 && render[i + 2] < 90) cool++;
        if (mappedNow < 2 || cool < 2000) throw new InvalidDataException($"Autoprueba: el 3D no pinta el mapa ({mappedNow} piezas con mapa al capturar, {cool} píxeles azules o cian; mapa puesto {view.FemOverlay is not null}, vista {Canvas.View}, pieza abierta {Canvas.PartOpen}, {Canvas.Assembly.MechanicsItems?.Count(i => i.PartId == tube.Id)} copias de la viga en el 3D, fantasmas {Canvas.Assembly.MechanicsItems?.Count(i => i.Ghost)}).");
        File.WriteAllBytes(Path.Combine(dist, "autoprueba-esfuerzos-3d.png"), await PngImage.EncodeAsync(render, 1920, 1080));

        // Deshacer las tres condiciones y el estudio deja el montaje como estaba.
        for (int i = 0; i < 4; i++) session.Undo();
        Refresh();
        await view.Ready;
        bool undone = session.Views.Assembly.Mechanics.FemStudies.Count == 0 && view.FemOverlay is null;
        if (!undone) throw new InvalidDataException("Autoprueba: deshacer no quitó el estudio de esfuerzos o su mapa.");
        session.Clear();
        Invoke("view.assembly");
        Refresh();
        var m = run.Solution.Mesh;
        return string.Create(Core.Mechanics.SpanishNumbers.Culture,
            $"esfuerzos: {study.Name} (empotrada, apoyada y 20 N en la cara de arriba, elegidas en el 3D): {m.NodeCount} nodos, vóxel {m.H:0.###} mm, {m.Layers:0} capas; {run.Solution.Iterations} iteraciones en {run.Solution.SolveTime.TotalSeconds:0.##} s; σ VM máx {run.MaxVonMises:0.##} MPa, δ {run.MaxDisplacement:0.###} mm, FS {run.Fs:0.0}; mapa en color ({string.Join("/", bands)} vértices de azul a rojo, {cool} píxeles fríos en la captura) con el peor nodo y {ghosts} piezas en gris; Ctrl+Z quitó el estudio; capturas autoprueba-esfuerzos.png {w}x{h} y autoprueba-esfuerzos-3d.png\n");
    }
}
