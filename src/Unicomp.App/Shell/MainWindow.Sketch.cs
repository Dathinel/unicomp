// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Cad;
using Unicomp.Core.Editor;

namespace Unicomp.App.Shell;

/// <summary>
/// Las acciones dentro del contexto Boceto (CAD, ronda C1): herramientas y restricciones de <c>sketch.*</c>, y las
/// globales que en el boceto significan otra cosa (Supr, Esc, Intro, F, +/−). Deshacer y rehacer son los del montaje:
/// el historial es uno solo (D-014).
/// </summary>
internal sealed partial class MainWindow
{
    /// <summary>true si la acción era del boceto y ya se hizo.</summary>
    private bool ExecuteSketch(EditorSession session, string id)
    {
        SketchSession sketch = session.Sketch;
        Views.Canvas.SketchView view = Canvas.Sketch;
        void Tool(SketchTool tool, string hint)
        {
            sketch.SetTool(tool);
            Refresh(hint);
        }

        void Constrain(ConstraintKind kind)
        {
            bool ok = sketch.Constrain(kind);
            Refresh(ok ? sketch.Status : sketch.Notice);
        }

        switch (id)
        {
            case "sketch.new": sketch.NewSketch(); view.Fit(); Refresh("Boceto nuevo: dibuje con Línea (L), Rectángulo (R), Circunferencia (C) o Arco (A)."); return true;
            case "sketch.select": Tool(SketchTool.Select, "Seleccionar: clic elige, Ctrl o Mayús añade; arrastrar mueve respetando las restricciones."); return true;
            case "sketch.line": Tool(SketchTool.Line, "Línea: clic en el inicio y en cada vértice; Esc o clic derecho termina. Se ponen solas horizontal, vertical y coincidente (Ctrl las evita)."); return true;
            case "sketch.rectangle": Tool(SketchTool.Rectangle, "Rectángulo: clic en una esquina y en la opuesta."); return true;
            case "sketch.circle": Tool(SketchTool.Circle, "Circunferencia: clic en el centro y otro a la distancia del radio."); return true;
            case "sketch.arc": Tool(SketchTool.Arc, "Arco: clic en el centro, en el inicio y en el fin (antihorario)."); return true;
            case "sketch.slot": Tool(SketchTool.Slot, "Ranura: clic en un centro, en el otro y a la distancia del semiancho."); return true;
            case "sketch.point": Tool(SketchTool.Point, "Punto: clic donde va."); return true;
            case "sketch.dimension": Tool(SketchTool.Dimension, "Cota: clic en lo que acotar (una línea, dos puntos, un punto y una línea, dos líneas o una curva) y clic donde va el valor."); return true;
            case "sketch.construction":
                sketch.ToggleConstruction();
                Refresh(sketch.Selection.Count > 0 ? "Construcción cambiada en lo elegido." : sketch.ConstructionMode ? "Lo nuevo sale como construcción (X otra vez lo quita)." : "Lo nuevo sale como geometría normal.");
                return true;
            case "sketch.coincident": Constrain(ConstraintKind.Coincident); return true;
            case "sketch.horizontal": Constrain(ConstraintKind.Horizontal); return true;
            case "sketch.vertical": Constrain(ConstraintKind.Vertical); return true;
            case "sketch.parallel": Constrain(ConstraintKind.Parallel); return true;
            case "sketch.perpendicular": Constrain(ConstraintKind.Perpendicular); return true;
            case "sketch.tangent": Constrain(ConstraintKind.Tangent); return true;
            case "sketch.equal": Constrain(ConstraintKind.Equal); return true;
            case "sketch.symmetric": Constrain(ConstraintKind.Symmetric); return true;
            case "sketch.fixed": Constrain(ConstraintKind.Fixed); return true;
            case "sketch.midpoint": Constrain(ConstraintKind.Midpoint); return true;
            case "sketch.onCurve": Constrain(ConstraintKind.PointOnCurve); return true;
            case "sketch.concentric": Constrain(ConstraintKind.Concentric); return true;
            case "sketch.collinear": Constrain(ConstraintKind.Collinear); return true;
            case "sketch.reference":
                if (sketch.Sketch?.Constraints.FirstOrDefault(c => sketch.Selection.Contains(c.Id) && c.IsDimension) is { } dim) { sketch.ToggleReference(dim.Id); Refresh(sketch.Status); }
                else Hint("Elija una cota para pasarla a referencia o devolverla a conductora.");
                return true;
            case "edit.delete":
                Refresh(sketch.DeleteSelection() ? sketch.Status : "Elija entidades o restricciones para borrarlas.");
                return true;
            case "edit.selectAll":
                sketch.SelectOnly([.. sketch.Sketch?.Entities.Where(e => e.Owner is null).Select(e => e.Id) ?? []]);
                Refresh();
                return true;
            case "edit.editValue":
                if (!view.EditSelectedDimension()) Hint("Elija una cota para cambiar su valor (o doble clic en ella).");
                return true;
            case "mode.select":
            case "mode.cancel":
                if (!view.CancelEditing()) sketch.Cancel();
                Refresh(sketch.Status);
                return true;
            case "view.fit": view.Fit(); return true;
            case "view.zoomIn": view.ZoomBy(1); return true;
            case "view.zoomOut": view.ZoomBy(-1); return true;
            case "edit.undo":
            case "edit.redo":
                if (id == "edit.undo") session.Undo(); else session.Redo();
                sketch.SelectOnly();
                Refresh(sketch.Status);
                return true;
            // Lo que solo tiene sentido en Montaje o Esquema no hace nada raro en el boceto.
            case "edit.rotate" or "edit.flip" or "edit.duplicate" or "edit.copy" or "edit.cut" or "edit.paste" or "edit.arrange" or "edit.relayout"
                or "mode.wire" or "mode.measure" or "mode.hand" or "view.top" or "view.pinLabels" or "view.centerSelection" or "edit.nudge" or "edit.nudgeBig":
                Hint("Eso es del montaje o del esquema: vuelva con Ctrl+1 o Ctrl+2.");
                return true;
            default:
                return false;
        }
    }
}
