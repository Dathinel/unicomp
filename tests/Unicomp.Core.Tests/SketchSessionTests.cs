// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Cad;
using Unicomp.Core.Editor;
using Unicomp.Core.Serialization;

namespace Unicomp.Core.Tests;

/// <summary>C1.1 y C1.5 sin interfaz: herramientas, restricciones automáticas, cotas con expresión, arrastre, deshacer y el JSON.</summary>
public sealed class SketchSessionTests
{
    private static (EditorSession Editor, SketchSession Sketch) New()
    {
        var editor = new EditorSession(TestCatalog.Create());
        return (editor, editor.Sketch);
    }

    private static Sketch S(SketchSession s) => s.Sketch!;

    private static int Count(SketchSession s, SketchEntityKind kind) => S(s).Entities.Count(e => e.Kind == kind);

    [Fact]
    public void Rectangle_tool_draws_four_lines_with_their_constraints_and_one_undo_step()
    {
        var (editor, s) = New();
        Assert.Empty(editor.Views.Assembly.Mechanics.PartDefinitions);
        s.SetTool(SketchTool.Rectangle);
        s.Click(0, 0);
        s.Click(40, 20);
        Assert.Equal(4, Count(s, SketchEntityKind.Line));
        Assert.Equal(8, S(s).Constraints.Count);
        Assert.Equal(4, s.Result.Dof);
        Assert.Equal("Boceto 1: 4 grados de libertad", s.Status);
        editor.Undo();
        Assert.Null(s.Sketch);
        editor.Redo();
        Assert.Equal(4, Count(s, SketchEntityKind.Line));
    }

    [Fact]
    public void Line_tool_infers_horizontal_vertical_and_coincident_and_chains()
    {
        var (_, s) = New();
        s.SetTool(SketchTool.Line);
        s.Click(0, 0);
        s.Click(30, 0.8);
        s.Click(30.6, 20);
        Assert.Equal(2, Count(s, SketchEntityKind.Line));
        var kinds = S(s).Constraints.Select(c => c.Kind).ToList();
        Assert.Contains(ConstraintKind.Horizontal, kinds);
        Assert.Contains(ConstraintKind.Vertical, kinds);
        Assert.Contains(ConstraintKind.Coincident, kinds);
        var lines = S(s).Entities.Where(e => e.Kind == SketchEntityKind.Line).ToList();
        Assert.Equal(S(s).PointOf(lines[0].A!).Y, S(s).PointOf(lines[0].B!).Y, 9);
        Assert.Equal(S(s).PointOf(lines[1].A!).X, S(s).PointOf(lines[1].B!).X, 9);
        Assert.Equal(S(s).PointOf(lines[0].B!).X, S(s).PointOf(lines[1].A!).X, 9);
        Assert.Equal(S(s).PointOf(lines[0].B!).Y, S(s).PointOf(lines[1].A!).Y, 9);
        // Cerrar sobre el primer punto termina la polilínea.
        s.Click(0, 0);
        Assert.Equal(3, Count(s, SketchEntityKind.Line));
        s.Hover(50, 50, 0.5);
        Assert.Empty(s.Preview);
        Assert.Equal(3, S(s).Constraints.Count(c => c.Kind == ConstraintKind.Coincident));
    }

    [Fact]
    public void Ctrl_turns_inference_off()
    {
        var (_, s) = New();
        s.SetTool(SketchTool.Line);
        s.Click(0, 0, noInference: true);
        s.Click(30, 0.5, noInference: true);
        Assert.Empty(S(s).Constraints);
    }

    [Fact]
    public void Preview_shows_the_shape_and_the_inferred_icons()
    {
        var (_, s) = New();
        s.SetTool(SketchTool.Line);
        s.Click(0, 0);
        s.Hover(20, 0.3, 0.5);
        Assert.Contains(s.Preview, e => e.Kind == SketchEntityKind.Line);
        Assert.Contains(s.Inferred, i => i.Kind == ConstraintKind.Horizontal);
        s.Cancel();
        Assert.Empty(s.Preview);
    }

    [Fact]
    public void Dimension_with_expression_drives_the_line_and_follows_the_variable()
    {
        var (editor, s) = New();
        Assert.True(s.SetVariable("espesor", "3"));
        // kerf es el del montaje (D-018): no se crea como variable.
        Assert.False(s.SetVariable("kerf", "0.2"));
        editor.Views.EditMechanics("kerf", m => m.Kerf = 0.2);
        s.SetTool(SketchTool.Line);
        s.Click(0, 0);
        s.Click(10, 0);
        s.Cancel();
        s.SetTool(SketchTool.Select);
        var line = S(s).Entities.First(e => e.Kind == SketchEntityKind.Line);
        s.SelectOnly(line.Id);
        string? dim = s.AddDimension();
        Assert.NotNull(dim);
        Assert.Equal(dim, s.EditingDimension);
        Assert.Equal("10", S(s).Constraints.First(c => c.Id == dim).Expr);
        Assert.Equal("D1", S(s).Constraints.First(c => c.Id == dim).Name);
        Assert.True(s.SetExpression(dim!, "espesor*2 + kerf"));
        double Length() { var l = S(s).Find(line.Id)!; var (a, b) = (S(s).PointOf(l.A!), S(s).PointOf(l.B!)); return Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y)); }
        Assert.Equal(6.2, Length(), 8);
        // Cambiar la variable regenera la cota en cadena.
        Assert.True(s.SetVariable("espesor", "2.8"));
        Assert.Equal(5.8, Length(), 8);
        Assert.Equal(new[] { "D1@Boceto 1" }, s.UsesOf("kerf"));
        editor.Undo();
        Assert.Equal(6.2, Length(), 8);
        // Una expresión mala no cambia nada y dice por qué.
        Assert.False(s.SetExpression(dim!, "espesor + 30 deg"));
        Assert.NotNull(s.Notice);
        Assert.Equal(6.2, Length(), 8);
    }

    [Fact]
    public void Variable_cycle_is_rejected()
    {
        var (_, s) = New();
        Assert.True(s.SetVariable("b", "1"));
        Assert.True(s.SetVariable("a", "b + 1"));
        Assert.False(s.SetVariable("b", "a * 2"));
        Assert.Equal("1", s.Mechanics.Variables.Single(v => v.Name == "b").Expr);
        Assert.Contains("depende", s.Notice, StringComparison.Ordinal);
    }

    [Fact]
    public void Drag_respects_constraints_and_is_one_undo_step()
    {
        var (editor, s) = New();
        s.SetTool(SketchTool.Rectangle);
        s.Click(0, 0);
        s.Click(40, 20);
        s.SetTool(SketchTool.Select);
        var top = S(s).Entities.Where(e => e.Kind == SketchEntityKind.Line).ToList()[2];
        string corner = top.A!;
        var before = S(s).PointOf(corner);
        s.Press(before.X, before.Y, 0.5);
        Assert.True(s.Dragging);
        s.DragTo(before.X + 5, before.Y + 3);
        s.DragTo(before.X + 10, before.Y + 6);
        s.Release();
        Assert.False(s.Dragging);
        var r = s.Result;
        Assert.True(r.Converged);
        Assert.Empty(r.Problems);
        // Sigue siendo un rectángulo: lados opuestos horizontales y verticales.
        var lines = S(s).Entities.Where(e => e.Kind == SketchEntityKind.Line).ToList();
        Assert.Equal(S(s).PointOf(lines[0].A!).Y, S(s).PointOf(lines[0].B!).Y, 8);
        Assert.Equal(S(s).PointOf(lines[1].A!).X, S(s).PointOf(lines[1].B!).X, 8);
        Assert.Equal(before.X + 10, S(s).PointOf(corner).X, 4);
        Assert.Equal(before.Y + 6, S(s).PointOf(corner).Y, 4);
        editor.Undo();
        Assert.Equal(before, S(s).PointOf(corner));
    }

    [Fact]
    public void Fully_defined_profile_and_overdefinition()
    {
        var (_, s) = New();
        s.SetTool(SketchTool.Rectangle);
        s.Click(0, 0);
        s.Click(40, 20);
        s.SetTool(SketchTool.Select);
        var lines = S(s).Entities.Where(e => e.Kind == SketchEntityKind.Line).ToList();
        s.SelectOnly(lines[0].A!);
        Assert.True(s.Constrain(ConstraintKind.Fixed));
        s.SelectOnly(lines[0].Id);
        s.AddDimension();
        s.SelectOnly(lines[1].Id);
        s.AddDimension();
        Assert.True(s.Result.FullyConstrained);
        Assert.Equal("Boceto 1: Totalmente definido", s.Status);
        Assert.All(lines, l => Assert.Equal(EntityState.FullyConstrained, s.Result.StateOf(l.Id)));
        // Una cota más sobra: rojo y mensaje.
        s.SelectOnly(lines[2].Id);
        s.AddDimension();
        Assert.NotEmpty(s.Result.Problems);
        Assert.StartsWith("Boceto 1: Sobredefinido", s.Status, StringComparison.Ordinal);
        Assert.Contains(EntityState.OverConstrained, lines.Select(l => s.Result.StateOf(l.Id)));
        // Pasarla a referencia lo arregla.
        var extra = S(s).Constraints.Last();
        s.ToggleReference(extra.Id);
        Assert.Empty(s.Result.Problems);
        Assert.True(s.Result.FullyConstrained);
    }

    [Fact]
    public void Constraint_on_wrong_selection_says_why()
    {
        var (_, s) = New();
        s.SetTool(SketchTool.Circle);
        s.Click(0, 0);
        s.Click(5, 0);
        s.SetTool(SketchTool.Select);
        s.SelectOnly(S(s).Entities.First(e => e.Kind == SketchEntityKind.Circle).Id);
        Assert.False(s.Constrain(ConstraintKind.Parallel));
        Assert.Contains("dos líneas", s.Notice, StringComparison.Ordinal);
        string? d = s.AddDimension();
        Assert.Equal(ConstraintKind.Diameter, S(s).Constraints.First(c => c.Id == d).Kind);
        Assert.Equal("10", S(s).Constraints.First(c => c.Id == d).Expr);
    }

    [Fact]
    public void Slot_arc_and_point_tools()
    {
        var (_, s) = New();
        s.SetTool(SketchTool.Slot);
        s.Click(0, 0);
        s.Click(30, 0.4);
        s.Click(15, 5);
        Assert.Equal(2, Count(s, SketchEntityKind.Arc));
        Assert.Equal(2, Count(s, SketchEntityKind.Line));
        Assert.True(s.Result.Converged);
        // Ranura horizontal inferida: centro, largo, radio = 4 grados.
        Assert.Equal(4, s.Result.Dof);
        Assert.Empty(s.Result.Problems);

        s.SetTool(SketchTool.Arc);
        s.Click(0, 40);
        s.Click(10, 40);
        s.Click(0, 50);
        var arc = S(s).Entities.Last(e => e.Kind == SketchEntityKind.Arc);
        Assert.Equal(10, S(s).RadiusOf(arc), 8);

        s.SetTool(SketchTool.Point);
        s.Click(100, 100);
        Assert.Contains(S(s).Entities, e => e.Kind == SketchEntityKind.Point && e.Owner is null);
    }

    [Fact]
    public void Construction_and_delete()
    {
        var (_, s) = New();
        s.SetTool(SketchTool.Line);
        s.Click(0, 0);
        s.Click(10, 10);
        s.Cancel();
        s.SetTool(SketchTool.Select);
        var line = S(s).Entities.First(e => e.Kind == SketchEntityKind.Line);
        s.SelectOnly(line.Id);
        s.ToggleConstruction();
        Assert.True(S(s).Find(line.Id)!.Construction);
        Assert.True(S(s).Find(line.A!)!.Construction);
        s.SelectOnly(line.Id);
        Assert.True(s.DeleteSelection());
        Assert.Empty(S(s).Entities);
        Assert.Empty(S(s).Constraints);
    }

    [Fact]
    public void Dimension_tool_places_the_label_where_clicked()
    {
        var (_, s) = New();
        s.SetTool(SketchTool.Line);
        s.Click(0, 0);
        s.Click(20, 0);
        s.SetTool(SketchTool.Dimension);
        s.Press(10, 0, 0.5);
        s.Press(10, -8, 0.5);
        var dim = Assert.Single(S(s).Constraints, c => c.IsDimension);
        Assert.Equal((10.0, -8.0), (dim.X, dim.Y));
        Assert.Empty(s.Selection);
    }

    [Fact]
    public void New_dimension_labels_go_outside_and_do_not_overlap()
    {
        var (_, s) = New();
        s.SetTool(SketchTool.Rectangle);
        s.Click(0, 0);
        s.Click(100, 50);
        s.SetTool(SketchTool.Select);
        var bottom = S(s).Entities.First(e => e.Kind == SketchEntityKind.Line);
        s.SelectOnly(bottom.Id);
        string? id1 = s.AddDimension();
        s.SelectOnly(bottom.A!, bottom.B!);
        string? id2 = s.AddDimension(ConstraintKind.HorizontalDistance);
        var (d1, d2) = (S(s).Constraints.Single(c => c.Id == id1), S(s).Constraints.Single(c => c.Id == id2));
        Assert.True(d1.Y < 0 && d2.Y < 0, "las dos cotas de la base van debajo de la figura");
        Assert.True(Math.Abs(d1.Y - d2.Y) >= 4, $"rótulos a {d1.Y} y {d2.Y}: se pisan");
    }

    [Fact]
    public void Sketch_round_trips_in_montaje_json_and_old_files_load()
    {
        var (editor, s) = New();
        s.SetVariable("holgura", "3", "mm", "holgura de la tapa");
        s.SetTool(SketchTool.Slot);
        s.Click(0, 0);
        s.Click(30, 0);
        s.Click(15, 4);
        s.SetTool(SketchTool.Select);
        s.SelectOnly(S(s).Entities.First(e => e.Kind == SketchEntityKind.Arc).Id);
        string? d = s.AddDimension();
        s.SetExpression(d!, "holgura + 1");
        string json = AssemblyJson.Write(editor.Views.Assembly);
        Assert.DoesNotContain("\"cad\"", json, StringComparison.Ordinal);
        var back = AssemblyJson.Read(json);
        Assert.Equal(AssemblyJson.Write(back), json);
        var sketch = back.Mechanics.PartDefinitions.Single().Features.Single().Sketch!;
        Assert.Equal(S(s).Entities, sketch.Entities);
        Assert.Equal("holgura + 1", sketch.Constraints.First(c => c.Id == d).Expr);
        Assert.Equal(new CadVariable("holgura", "3", "mm", "holgura de la tapa"), back.Mechanics.Variables.Single());
        Assert.Equal(S(s).Constraints.Select(c => (c.Id, c.Kind, string.Join(",", c.Refs))), sketch.Constraints.Select(c => (c.Id, c.Kind, string.Join(",", c.Refs))));

        Assert.Equal(FormatVersion.Current, AssemblyJson.Read(json).Version);

        // Un v3 de la rama C1, con la sección «cad» aparte, carga con sus bocetos y variables en Mechanics y ya no la escribe.
        var old = new Assembly { Version = 3, Cad = new CadSection { Variables = [.. back.Mechanics.Variables], Sketches = [sketch] } };
        string v3 = AssemblyJson.Write(old);
        Assert.Contains("\"cad\"", v3, StringComparison.Ordinal);
        var migrated = AssemblyJson.Read(v3);
        Assert.Null(migrated.Cad);
        // Un v3 no guardaba cuándo se creó cada operación.
        Assert.Equal(System.Text.RegularExpressions.Regex.Replace(json, "\\s*\"createdAt\": \"[^\"]*\",", ""), AssemblyJson.Write(migrated));
    }

    [Fact]
    public void Null_lists_in_the_sketches_are_rejected()
    {
        var a = new Assembly();
        a.Mechanics.Sketches = [new Sketch()];
        string json = AssemblyJson.Write(a).Replace("\"entities\": []", "\"entities\": null", StringComparison.Ordinal);
        var e = Assert.Throws<System.Text.Json.JsonException>(() => AssemblyJson.Read(json));
        Assert.Contains("mechanics.sketches.entities", e.Message, StringComparison.Ordinal);
        string v3 = AssemblyJson.Write(new Assembly { Version = 3, Cad = new CadSection { Sketches = [new Sketch()] } }).Replace("\"entities\": []", "\"entities\": null", StringComparison.Ordinal);
        e = Assert.Throws<System.Text.Json.JsonException>(() => AssemblyJson.Read(v3));
        Assert.Contains("cad.sketches.entities", e.Message, StringComparison.Ordinal);
    }
}
