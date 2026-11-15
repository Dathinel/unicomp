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

    /// <summary>true si la acción era del contexto Pieza y ya se hizo.</summary>
    private bool ExecutePart(EditorSession session, string id)
    {
        var part = session.Part;
        var def = part.Definition;
        if (def is null) return false;
        Feature? selected = part.Selected is { } s ? def.Find(s) : null;
        // El boceto de la operación: el elegido, el de la operación elegida o el último del árbol.
        string? Sketch() => selected?.Kind == FeatureKinds.Sketch ? selected.Id : selected?.Param("sketch") ?? def.Active.LastOrDefault(f => f.Kind == FeatureKinds.Sketch)?.Id;
        string? Tool() => selected?.Kind is FeatureKinds.Extrude or FeatureKinds.Revolve or FeatureKinds.Hole or FeatureKinds.Rib ? selected.Id : def.Active.LastOrDefault(f => f.Kind is FeatureKinds.Extrude or FeatureKinds.Revolve or FeatureKinds.Hole)?.Id;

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
                if (NeedSketch(out var h)) Add(new Feature("", FeatureKinds.Hole).With("sketch", h).With("size", "M3").With("type", "clearance"), "Agujero M3 pasante en cada punto del boceto: tipo, métrica y ajuste en el inspector.");
                return true;
            case "part.rib":
                if (NeedSketch(out var rb)) Add(new Feature("", FeatureKinds.Rib).With("sketch", rb).With("thickness", "3"), "Nervio desde la línea del boceto: espesor, lado y dirección en el inspector.");
                return true;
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
