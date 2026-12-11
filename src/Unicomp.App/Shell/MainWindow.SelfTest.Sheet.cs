// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Diagnostics;
using System.Globalization;
using Unicomp.Core.Cad;
using Unicomp.Core.Cad.Kernel;

namespace Unicomp.App.Shell;

/// <summary>
/// Autoprueba de lámina y chapa, ronda C5 (diseno-cad.md §5): con los botones del contexto Pieza, una caja de láminas con dedos
/// (cinco láminas, cinco desarrollos) que pasa de MDF de 3 mm a cartón de 3,3 en cadena, y un soporte de aluminio de 1 mm con una
/// brida de arista elegida por sus caras, contra el desarrollo de libro; deshace todo.
/// </summary>
internal sealed partial class MainWindow
{
    private async Task<string> SelfTestSheetAsync()
    {
        var session = Session!;
        var part = session.Part;
        var sketch = session.Sketch;
        var view = Canvas.Part;
        var clock = Stopwatch.StartNew();
        if (part.Service.Kernel is null) throw new InvalidDataException("Autoprueba (chapa): sin kernel: " + part.Service.KernelMissing);

        void Need(bool ok, string what)
        {
            if (!ok) throw new InvalidDataException($"Autoprueba (chapa): {what}. Estado: {(part.Definition is { } d ? Views.Mechanics.Logic.PartPanel.Status(d, view.Result) : "sin pieza")}. Aviso: {part.Notice}");
        }

        async Task<PartResult> Settled(string what)
        {
            Refresh();
            var r = await view.SettleAsync() ?? throw new InvalidDataException($"Autoprueba (chapa): no regeneró tras {what}.");
            Need(r.FirstError is null && !r.Blocks, $"{what} dejó algo en rojo o en ámbar: " + string.Join("; ", r.Features.Where(x => x.Message is not null).Select(x => $"{x.FeatureId}: {x.Message}")));
            return r;
        }

        Invoke("view.mechanics");

        // 1. Caja de 120 × 80 × 60 por dentro con fondo de dedos: MDF de 3 mm y luego cartón de 3,3 en cadena.
        Invoke("part.new");
        await Task.Delay(50);
        var box = part.Definition!;
        Invoke("part.box");
        var r = await Settled("la caja de láminas");
        int panels = part.Service.Use(box.Id, k => k.Count(r.Body!.Shape, SubshapeKind.Solid));
        Need(panels == 5 && r.Flats.Count == 5, $"la caja dio {panels} láminas y {r.Flats.Count} desarrollos (se esperaban 5)");
        var instance = part.Instance(part.Definition!)!;
        Need(instance.MaterialId == "mdf" && instance.NominalThickness == 3, "la caja no tomó MDF de 3 mm");
        double front3 = r.Flats.Single(f => f.Name == "Frente").Drawing.Bounds().Max.X;
        session.Views.EditMechanics("cambiar mdf por cartón", m => Core.Mechanics.MechanicsEdits.ReplaceSheetMaterial(m, "mdf", 3, "carton-corrugado-c", 3.3));
        r = await Settled("pasar la caja a cartón");
        var (fmin, fmax) = r.Flats.Single(f => f.Name == "Frente").Drawing.Bounds();
        Need(Math.Abs(fmax.X - fmin.X - (120 + 2 * 3.3)) < 1e-6, string.Create(CultureInfo.InvariantCulture, $"el frente mide {fmax.X - fmin.X:0.###} en cartón (antes {front3:0.###}); se esperaban 126,6"));
        double boxMs = r.Elapsed.TotalMilliseconds;

        // 2. Soporte de aluminio de 1 mm: rectángulo de 38 × 30, brida base (R 1, K 0,44) y brida de 25 por fuera en la arista x = 38.
        Invoke("part.new");
        await Task.Delay(50);
        var bracket = part.Definition!;
        Invoke("part.sketch");
        Need(Canvas.SketchOpen, "S no abrió el boceto");
        Invoke("sketch.rectangle");
        sketch.Click(0, 0, noInference: true);
        sketch.Click(38, 30, noInference: true);
        Invoke("view.part");
        string sk = part.Definition!.Features.Last(f => f.Kind == FeatureKinds.Sketch).Id;
        part.Select(sk);
        Invoke("part.baseFlange");
        string flange = part.Selected!;
        part.Update(flange, f => f.With("radius", "1").With("kFactor", "0.44"));
        r = await Settled("la brida base");
        var edge = part.Service.Use(bracket.Id, k =>
        {
            var names = r.Body!.Names;
            // La arista entre la cara de arriba y el canto que está en x = 38.
            int top = Array.FindIndex(names, n => n.Role == "sheet-top") + 1;
            var sides = Enumerable.Range(1, names.Length).Where(i => names[i - 1].Role == "sheet-edge").ToList();
            int side = sides.Single(i => Math.Abs(k.Face(r.Body.Shape, i).Centroid.X - 38) < 1e-6);
            int e = k.Adjacent(r.Body.Shape, SubshapeKind.Face, top, SubshapeKind.Edge).Intersect(k.Adjacent(r.Body.Shape, SubshapeKind.Face, side, SubshapeKind.Edge)).Single();
            return new PartRegenerator(k, new PartCache()).EdgeRef(r.Body, e);
        });
        part.Select(null);
        Invoke("part.edgeFlange");
        string edgeFlange = part.Selected!;
        part.Update(edgeFlange, f => f.With("length", "25").WithRefs("edges", edge));
        r = await Settled("la brida de arista");
        var flat = r.Flats.Single();
        var (bmin, bmax) = flat.Drawing.Bounds();
        double ba = Math.PI / 2 * 1.44, expected = 40 + 25 - (4 - ba);
        Need(Math.Abs(bmax.X - bmin.X - expected) < 1e-6 && flat.Bends.Count == 1, string.Create(CultureInfo.InvariantCulture, $"el desarrollo mide {bmax.X - bmin.X:0.####} con {flat.Bends.Count} dobleces; se esperaban {expected:0.####} y uno"));
        double bracketMs = r.Elapsed.TotalMilliseconds;

        int undos = 0;
        while (session.Views.Assembly.Mechanics.PartDefinitions.Count > 0 && session.Views.History.CanUndo && undos < 300)
        {
            Invoke("edit.undo");
            undos++;
        }
        Need(session.Views.Assembly.Mechanics.PartDefinitions.Count == 0 && session.Views.Assembly.Mechanics.Parts.Count == 0, "deshacer todo no dejó el montaje sin piezas");
        Invoke("part.close");
        Invoke("view.assembly");
        return string.Create(CultureInfo.InvariantCulture,
            $"chapa: caja 120x80x60 por dentro con fondo de dedos en MDF 3 ({panels} laminas y desarrollos, frente {front3:0.#} mm) pasada a carton 3,3 en cadena (frente {fmax.X - fmin.X:0.#} mm, {boxMs:0} ms); soporte de aluminio de 1 mm con brida de 25 por fuera, R 1, K 0,44: desarrollo {bmax.X - bmin.X:0.###} mm = 40 + 25 - BD ({bracketMs:0} ms); {undos} deshacer lo dejan sin piezas; {clock.Elapsed.TotalSeconds:0.0} s\n");
    }
}
