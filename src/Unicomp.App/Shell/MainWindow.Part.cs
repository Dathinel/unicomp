// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.App.Services.Settings;
using Unicomp.Core.Cad;
using Unicomp.Core.Editor;

namespace Unicomp.App.Shell;

/// <summary>
/// Las acciones del contexto Pieza (CAD, ronda C2.9): crear operaciones con las teclas de Fusion (§8.2), mover y suprimir en el
/// árbol, la barra de retroceso (Ctrl+B), ir al primer error (F4) y volver a Mecánica (Esc). Deshacer y rehacer son los del
/// montaje: el historial es uno solo (D-014).
/// </summary>
internal sealed partial class MainWindow
{
    /// <summary>Abre la pieza en el contexto Pieza: la dada, la abierta, la elegida en Mecánica o, si no hay, una nueva.</summary>
    private void OpenPart(EditorSession session, string? definitionId = null)
    {
        var part = session.Part;
        string? id = definitionId ?? part.ActiveId;
        if (id is null && Canvas.Mechanics.SelectedPart is { } selected)
            id = session.Views.Assembly.Mechanics.Parts.Find(p => p.Id == selected && p.Kind == Core.Mechanics.PartKind.Modeled)?.DefinitionId;
        id ??= part.Mechanics.PartDefinitions.FirstOrDefault()?.Id;
        if (id is null) id = part.NewPart();
        else part.Activate(id);
        SetView(CanvasView.Mechanics, part: true);
    }

    /// <summary>
    /// La primera lámina o chapa de una pieza sin material: le pone uno de lámina (T) y el proceso, en su propio paso de deshacer. Si ya
    /// tiene material, no lo toca: T sigue siendo el de su instancia (D-018).
    /// </summary>
    private static void SheetMaterial(EditorSession session, string materialId, double thickness, Core.Mechanics.Process process)
    {
        if (session.Part.Definition is not { } def || session.Part.Instance(def) is not { } inst || inst.NominalThickness > 0) return;
        session.Views.EditMechanics("material de la lámina", m =>
        {
            int i = m.Parts.FindIndex(p => p.Id == inst.Id);
            if (i >= 0) m.Parts[i] = m.Parts[i] with { MaterialId = materialId, NominalThickness = thickness, Process = process };
            if (m.FindDefinition(def.Id) is { } d) d.Process = process;
        });
    }

    /// <summary>true si la acción era del contexto Pieza y ya se hizo.</summary>
    private bool ExecutePart(EditorSession session, string id)
    {
        var part = session.Part;
        var def = part.Definition;
        if (def is null) return false;
        Feature? selected = part.Selected is { } s ? def.Find(s) : null;
        // El boceto de la operación: el elegido, el de la operación elegida o el último del árbol.
        string? Sketch() => selected?.Kind == FeatureKinds.Sketch ? selected.Id : selected?.Param("sketch") ?? def.Active.LastOrDefault(f => f.Kind == FeatureKinds.Sketch)?.Id;
        string? Tool() => selected is not null && FeatureKinds.HasTool(selected.Kind) ? selected.Id : def.Active.LastOrDefault(f => FeatureKinds.HasTool(f.Kind))?.Id;
        // Los bocetos del árbol hasta la barra, del último al primero (perfil, trayectoria y secciones).
        List<string> Sketches() => [.. def.Active.Where(f => f.Kind == FeatureKinds.Sketch).Select(f => f.Id).Reverse()];

        void Add(Feature f, string hint)
        {
            part.Add(f);
            Refresh(hint);
        }

        bool NeedSketch(out string sketch)
        {
            sketch = Sketch() ?? "";
            if (sketch.Length > 0) return true;
            Hint("Primero un boceto (S): la operación usa sus contornos.");
            return false;
        }

        switch (id)
        {
            case "part.sketch":
            {
                // Boceto nuevo en el plano elegido (un plano de referencia) o en XY; la cara se elige luego en su inspector.
                var plane = selected?.Kind == FeatureKinds.Plane ? TopoRef.OfFeature(selected.Id, "plane") : null;
                session.Sketch.NewSketch(plane);
                SetView(CanvasView.Mechanics, sketch: true);
                Refresh("Boceto nuevo en la pieza: dibuje y vuelva con «Volver a la pieza»; su plano o cara se cambia en el inspector.");
                return true;
            }
            case "part.extrude":
                if (NeedSketch(out var e)) Add(new Feature("", FeatureKinds.Extrude).With("sketch", e).With("distance", "10"), "Extrusión: cambie la distancia y la condición de fin en el inspector (Intro acepta).");
                return true;
            case "part.cut":
                if (NeedSketch(out var c)) Add(new Feature("", FeatureKinds.Extrude).With("sketch", c).With("op", "cut").With("end", "throughAll"), "Corte por todo: cambie la condición de fin en el inspector.");
                return true;
            case "part.revolve":
                if (NeedSketch(out var r)) Add(new Feature("", FeatureKinds.Revolve).With("sketch", r).WithRefs("axis", TopoRef.Origin("y")), "Revolución alrededor del eje Y: elija otro eje en el inspector.");
                return true;
            case "part.hole":
                if (NeedSketch(out var h))
                {
                    var hole = new Feature("", FeatureKinds.Hole).With("sketch", h).With("size", "M3").With("type", "clearance");
                    // Impresa (C7): la rosca modelada y la tuerca cautiva toman las holguras de la impresora calibrada.
                    if (def.Process == Unicomp.Core.Mechanics.Process.Fdm) hole = hole.With("clearance", "holgura_rosca").With("nutClearance", "2*holgura_ajuste");
                    Add(hole, "Agujero M3 pasante en cada punto del boceto: tipo, métrica y ajuste en el inspector.");
                }
                return true;
            case "part.rib":
                if (NeedSketch(out var rb)) Add(new Feature("", FeatureKinds.Rib).With("sketch", rb).With("thickness", "3"), "Nervio desde la línea del boceto: espesor, lado y dirección en el inspector.");
                return true;
            case "part.sweep":
            {
                var (profile, path) = Views.Mechanics.Logic.PartPanel.SweepSketches(def, selected?.Id);
                if (profile is null) { Hint("El barrido necesita un boceto con un contorno cerrado (el perfil) y otro con la trayectoria."); return true; }
                var f = new Feature("", FeatureKinds.Sweep).With("sketch", profile);
                Add(path is null ? f : f.With("path", path), path is null
                    ? "Barrido: dibuje la trayectoria en otro boceto (o elija aristas en el 3D) y elíjala en el inspector."
                    : "Barrido del perfil por la trayectoria: orientación, esquinas y escala en el inspector.");
                return true;
            }
            case "part.helix":
                if (NeedSketch(out var coil)) Add(new Feature("", FeatureKinds.Sweep).With("sketch", coil).With("mode", "helix").With("pitch", "5").With("turns", "5").WithRefs("axis", TopoRef.Origin("z")),
                    "Barrido helicoidal alrededor de Z (un muelle): paso, vueltas, mano y conicidad en el inspector; el radio es la distancia del perfil al eje.");
                return true;
            case "part.loft":
            {
                var all = Sketches();
                if (all.Count < 2) { Hint("El recubrimiento necesita al menos dos bocetos (uno por sección, en planos distintos)."); return true; }
                Add(new Feature("", FeatureKinds.Loft).With("sections", $"{all[1]},{all[0]}"), "Recubrimiento por los dos últimos bocetos: añada secciones, puntos y reglado en el inspector.");
                return true;
            }
            case "part.thread": Add(def.Process == Unicomp.Core.Mechanics.Process.Fdm ? new Feature("", FeatureKinds.Thread).With("mode", "cosmetic").With("clearance", "holgura_rosca") : new Feature("", FeatureKinds.Thread).With("mode", "cosmetic"), "Rosca: elija la cara cilíndrica (eje o agujero); la métrica sale de su diámetro. Modelada o cosmética en el inspector."); return true;
            case "part.combine": Add(new Feature("", FeatureKinds.Combine).With("op", "add"), "Combinar: elija el cuerpo principal y los que suma, resta o interseca."); return true;
            case "part.split":
            {
                var plane = selected?.Kind == FeatureKinds.Plane ? TopoRef.OfFeature(selected.Id, "plane") : TopoRef.Origin("xy");
                Add(new Feature("", FeatureKinds.Split).WithRefs("plane", plane), "Partir por el plano: cada cuerpo queda en dos (base y tapa); elija otro plano o qué conservar en el inspector.");
                return true;
            }
            case "part.box":
                SheetMaterial(session, "mdf", 3, Core.Mechanics.Process.Laser);
                Add(new Feature("", FeatureKinds.Box).With("length", "120").With("width", "80").With("height", "60").With("measure", "inner"),
                    "Caja de láminas de 120 × 80 × 60 por dentro, en MDF de 3 mm (T): fondo, tapa, dedos y holgura en el inspector; cambie el material en Mecánica y se rehace en cadena.");
                return true;
            case "part.livingHinge":
                if (NeedSketch(out var lh)) Add(new Feature("", FeatureKinds.LivingHinge).With("sketch", lh), "Bisagra viva en el rectángulo del boceto (dibújelo sobre una lámina): largo, puente y paso en el inspector; el radio mínimo estimado va en las notas.");
                return true;
            case "part.baseFlange":
                if (NeedSketch(out var bf))
                {
                    SheetMaterial(session, "aluminio-5052-h32", 1, Core.Mechanics.Process.Laser);
                    Add(new Feature("", FeatureKinds.BaseFlange).With("sketch", bf), "Brida base en chapa de aluminio de 1 mm (T): radio y K salen de chapa.json; añada bridas eligiendo aristas en el 3D.");
                }
                return true;
            case "part.edgeFlange": Add(new Feature("", FeatureKinds.EdgeFlange).With("length", "20").With("angle", "90"), "Brida de arista: elija las aristas de la chapa en el 3D; largo, ángulo, radio y alivios en el inspector."); return true;
            case "part.hem": Add(new Feature("", FeatureKinds.Hem).With("length", "6"), "Dobladillo: elija la arista en el 3D; cerrado o abierto en el inspector."); return true;
            case "part.sketchBend":
                if (NeedSketch(out var sb)) Add(new Feature("", FeatureKinds.SketchBend).With("sketch", sb).With("angle", "90"), "Doblez sobre la línea del boceto (dibújela sobre la chapa): ángulo, radio y qué lado queda quieto en el inspector.");
                return true;
            case "part.flatten": Add(new Feature("", FeatureKinds.Flatten), "Desplegado: el 3D enseña el desarrollo; suprímalo (o bórrelo) para volver a doblar."); return true;
            case "part.moveBody": Add(new Feature("", FeatureKinds.MoveBody).With("dz", "10"), "Mover cuerpo 10 mm en Z: elija los cuerpos, la traslación, el giro o «copiar» en el inspector."); return true;
            case "part.clearance": Add(new Feature("", FeatureKinds.Clearance).With("amount", "holgura_ajuste"), "Holgura: elija en el 3D las caras (planas o cilíndricas) que se apartan; «holgura_ajuste» es la de su impresora calibrada."); return true;
            case "part.fillet": Add(new Feature("", FeatureKinds.Fillet).With("radius", "1"), "Redondeo: elija la cara cuyas aristas redondear en el inspector."); return true;
            case "part.chamfer": Add(new Feature("", FeatureKinds.Chamfer).With("distance", "1"), "Chaflán: elija la cara en el inspector."); return true;
            case "part.shell": Add(new Feature("", FeatureKinds.Shell).With("thickness", "2"), "Vaciado: elija la cara abierta en el inspector."); return true;
            case "part.draft": Add(new Feature("", FeatureKinds.Draft).With("angle", "1"), "Salida: elija la cara y el plano neutro en el inspector."); return true;
            case "part.plane": Add(new Feature("", FeatureKinds.Plane).With("mode", "offset").With("distance", "10").WithRefs("plane", TopoRef.Origin("xy")), "Plano a 10 mm del XY: cambie el de partida y la distancia en el inspector."); return true;
            case "part.linearPattern" or "part.circularPattern" or "part.mirror":
            {
                string kind = id[5..];
                var f = new Feature("", kind);
                f = Tool() is { } t ? f.With("features", t) : f.With("body", "true");
                f = kind switch
                {
                    FeatureKinds.LinearPattern => f.With("count", "3").With("spacing", "10").WithRefs("direction", TopoRef.Origin("x")),
                    FeatureKinds.CircularPattern => f.With("count", "4").WithRefs("axis", TopoRef.Origin("z")),
                    _ => f.WithRefs("plane", TopoRef.Origin("yz")),
                };
                Add(f, $"{FeatureKinds.Label(kind)}: número, separación y dirección en el inspector.");
                return true;
            }
            case "part.moveUp" or "part.moveDown":
                if (selected is null) { Hint("Elija una operación del árbol."); return true; }
                if (!part.Move(selected.Id, def.IndexOf(selected.Id) + (id == "part.moveUp" ? -1 : 1))) Hint(part.Notice ?? "");
                Refresh();
                return true;
            case "part.suppress":
                if (selected is null) { Hint("Elija una operación del árbol."); return true; }
                part.SetSuppressed(selected.Id, !selected.Suppressed);
                Refresh(selected.Suppressed ? $"{selected.Name} vuelve a contar." : $"{selected.Name} suprimida: lo de después se regenera sin ella.");
                return true;
            case "part.rollback":
            {
                // Ctrl+B: la barra detrás de la operación elegida; otra vez, al final.
                int? at = selected is not null && def.Rollback != def.IndexOf(selected.Id) + 1 ? def.IndexOf(selected.Id) + 1 : null;
                part.SetRollback(at);
                Refresh(at is null ? "Barra de retroceso al final." : $"Barra de retroceso tras {selected!.Name}: se modela «en el pasado».");
                return true;
            }
            case "part.firstError":
            {
                var result = Canvas.Part.Result;
                string? bad = result is null ? null : part.GoToFirstError(result);
                Refresh(bad is null ? "No hay operaciones en rojo." : $"{def.Find(bad)?.Name}: {result!.Of(bad)?.Message}");
                return true;
            }
            case "edit.delete":
                if (selected is null) return true;
                if (!part.Delete(selected.Id)) Hint(part.Notice ?? "");
                Refresh();
                return true;
            case "edit.undo" or "edit.redo":
                if (id == "edit.undo") session.Undo(); else session.Redo();
                Refresh();
                return true;
            case "part.close" or "mode.cancel" or "mode.select":
                part.Activate(null);
                SetView(CanvasView.Mechanics);
                return true;
            default:
                return false;
        }
    }
}
