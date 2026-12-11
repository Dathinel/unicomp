// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Cad;
using Unicomp.Core.Editor;
using Unicomp.Core.Mechanics;
using Unicomp.Core.Serialization;

namespace Unicomp.Core.Tests.Cad;

/// <summary>C2.1: PartDefinition, árbol, barra de retroceso, suprimir y reordenar, MechPart Modeled y montaje.json v4 de ida y vuelta.</summary>
public sealed class PartModelTests
{
    private static EditorSession NewSession() => new(TestCatalog.Create());

    private static Assembly Sample()
    {
        var a = new Assembly();
        var m = a.Mechanics;
        m.Variables.Add(new CadVariable("holgura", "0.2", "mm", "entre la tapa y la caja"));
        string id = m.AddModeledPart("Caja", "pla-fdm", 0);
        var part = m.FindDefinition(id)!;
        part.Variables.Add(new CadVariable("ancho", "80"));
        part.Configurations.Add(new PartConfiguration("grande") { Values = new Dictionary<string, string> { ["ancho"] = "120" }, Suppressed = ["F4"] });
        var sketch = new Sketch { Id = "S1", Name = "Boceto 1" };
        new SketchDraw(sketch).Rect(0, 0, 80, 60);
        part.Features.Add(new Feature("F1", FeatureKinds.Sketch) { Name = "Boceto 1", Sketch = sketch }.WithRefs("plane", TopoRef.Origin("xy")));
        part.Features.Add(new Feature("F2", FeatureKinds.Extrude) { Name = "Extrusión 1" }.With("sketch", "F1").With("distance", "ancho/2").With("end", "blind"));
        part.Features.Add(new Feature("F3", FeatureKinds.Fillet) { Name = "Redondeo 1", Note = "la tapa", Folder = "Detalle" }.With("radius", "T")
            .WithRefs("edges", new TopoRef { Faces = [new TopoRef { Feature = "F2", Role = "cap-end" }, new TopoRef { Feature = "F2", Role = "side", Entity = "S1.L1" }], Signature = [40, 0, 40, 1, 0, 0, 80, 0] }));
        part.Features.Add(new Feature("F4", FeatureKinds.Shell) { Name = "Vaciado 1", Suppressed = true }.With("thickness", "2"));
        part.Features.Add(new Feature("F5", "spline-sweep") { Name = "De una versión futura" }.With("whatever", "1"));
        part.Rollback = 4;
        return a;
    }

    [Fact]
    public void Part_definitions_round_trip_through_montaje_json_v4()
    {
        var a = Sample();
        string json = AssemblyJson.Write(a);
        Assert.Contains("\"partDefinitions\"", json, StringComparison.Ordinal);
        Assert.DoesNotContain("\"sketches\"", json, StringComparison.Ordinal);
        var back = AssemblyJson.Read(json);
        Assert.Equal(json, AssemblyJson.Write(back));
        var part = back.Mechanics.PartDefinitions.Single();
        Assert.Equal(4, part.Rollback);
        Assert.Equal(["F1", "F2", "F3", "F4", "F5"], part.Features.Select(f => f.Id));
        Assert.True(part.Find("F4")!.Suppressed);
        Assert.Equal("spline-sweep", part.Find("F5")!.Kind);
        Assert.Equal("la tapa", part.Find("F3")!.Note);
        Assert.Equal(80, part.Find("F3")!.Ref("edges")!.Signature![6]);
        Assert.Equal("120", part.Configurations.Single().Values["ancho"]);
        var instance = back.Mechanics.Parts.Single();
        Assert.Equal(PartKind.Modeled, instance.Kind);
        Assert.Equal(part.Id, instance.DefinitionId);
        Assert.Equal(FormatVersion.Current, back.Version);
    }

    [Theory]
    [InlineData("\"configurations\": [", "\"configurations\": null, \"x\": [", "partDefinitions.configurations")]
    [InlineData("\"values\": {", "\"values\": null, \"x\": {", "partDefinitions.configurations.values")]
    [InlineData("\"ancho\": \"120\"", "\"ancho\": null", "partDefinitions.configurations.values")]
    [InlineData("\"suppressed\": [", "\"suppressed\": null, \"x\": [", "partDefinitions.configurations.suppressed")]
    [InlineData("\"distance\": \"ancho/2\"", "\"distance\": null", "partDefinitions.features.params")]
    [InlineData("\"faces\": [", "\"faces\": [null, ", "partDefinitions.features.refs.faces")]
    [InlineData("\"id\": \"F2\"", "\"id\": null", "partDefinitions.features.id")]
    [InlineData("\"kind\": \"extrude\"", "\"kind\": null", "partDefinitions.features.kind")]
    public void Null_inside_a_part_is_rejected(string find, string replace, string name)
    {
        string json = AssemblyJson.Write(Sample());
        Assert.Contains(find, json, StringComparison.Ordinal);
        var e = Assert.Throws<System.Text.Json.JsonException>(() => AssemblyJson.Read(json.Replace(find, replace, StringComparison.Ordinal)));
        Assert.Contains(name, e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Loose_sketches_of_round_C1_move_into_a_part()
    {
        var a = new Assembly();
        var sketch = new Sketch { Id = "S1", Name = "Muro" };
        new SketchDraw(sketch).Rect(0, 0, 150, 90);
        a.Mechanics.Sketches = [sketch];
        var back = AssemblyJson.Read(AssemblyJson.Write(a));
        Assert.Null(back.Mechanics.Sketches);
        var feature = back.Mechanics.PartDefinitions.Single().Features.Single();
        Assert.Equal(FeatureKinds.Sketch, feature.Kind);
        Assert.Equal("Muro", feature.Name);
        Assert.Equal("xy", feature.Ref("plane")!.Role);
        Assert.Equal(PartKind.Modeled, back.Mechanics.Parts.Single().Kind);
    }

    [Fact]
    public void Move_respects_references_and_says_which_one_blocks()
    {
        var part = Sample().Mechanics.PartDefinitions.Single();
        Assert.Equal("Extrusión 1 usa Boceto 1: tiene que ir detrás.", part.Move("F1", 2));
        Assert.Equal(["F1", "F2", "F3", "F4", "F5"], part.Features.Select(f => f.Id));
        Assert.Null(part.Move("F4", 2));
        Assert.Equal(["F1", "F2", "F4", "F3", "F5"], part.Features.Select(f => f.Id));
        Assert.Contains("F3", part.Dependents("F2").Select(f => f.Id));
    }

    [Fact]
    public void Insert_goes_before_the_rollback_bar()
    {
        var part = Sample().Mechanics.PartDefinitions.Single();
        part.Insert(new Feature("F9", FeatureKinds.Plane));
        Assert.Equal(4, part.IndexOf("F9"));
        Assert.Equal(5, part.Rollback);
        Assert.Equal(5, part.Active.Count());
    }

    [Fact]
    public void Session_edits_are_one_undo_step_each()
    {
        var session = NewSession();
        var p = session.Part;
        string id = p.NewPart("Soporte");
        Assert.Equal(id, p.ActiveId);
        session.Sketch.NewSketch();
        session.Sketch.SetTool(SketchTool.Rectangle);
        session.Sketch.Click(0, 0);
        session.Sketch.Click(40, 20);
        string sketch = p.Definition!.Features[0].Id;
        string e = p.Add(new Feature("", FeatureKinds.Extrude).With("sketch", sketch).With("distance", "5"));
        Assert.Equal("Extrusión 1", p.Definition!.Find(e)!.Name);
        Assert.True(p.SetParam(e, "distance", "8"));
        Assert.True(p.SetSuppressed(e, true));
        Assert.True(p.Rename(e, "Base"));
        p.SetRollback(1);
        Assert.Equal(1, p.Definition!.Rollback);
        Assert.False(p.Delete(sketch));
        Assert.Contains("Base usa Boceto 1", p.Notice, StringComparison.Ordinal);
        Assert.True(p.Delete(sketch, withDependents: true));
        Assert.Empty(p.Definition!.Features);

        // Deshacer, paso a paso: borrar, barra, nombre, supresión, parámetro, extrusión, el rectángulo (un paso), el boceto y la pieza.
        session.Undo();
        Assert.Equal(2, p.Definition!.Features.Count);
        session.Undo();
        Assert.Null(p.Definition!.Rollback);
        session.Undo();
        Assert.Equal("Extrusión 1", p.Definition!.Find(e)!.Name);
        session.Undo();
        Assert.False(p.Definition!.Find(e)!.Suppressed);
        session.Undo();
        Assert.Equal("5", p.Definition!.Find(e)!.Param("distance"));
        session.Undo();
        Assert.Null(p.Definition!.Find(e));
        while (session.Views.Assembly.Mechanics.PartDefinitions.Count > 0 && session.Views.History.CanUndo) session.Undo();
        Assert.Empty(session.Views.Assembly.Mechanics.Parts);
    }

    [OcctFact]
    public void Unknown_kind_is_kept_and_red()
    {
        var a = Sample();
        var part = a.Mechanics.PartDefinitions.Single();
        part.Rollback = null;
        part.Features.RemoveAll(f => f.Kind == FeatureKinds.Fillet);
        var r = new PartRegenerator(Kernel.Occt, new PartCache()).Regenerate(part, PartContext.For(a.Mechanics));
        var future = r.Of("F5")!;
        Assert.Equal(FeatureStatus.Error, future.Status);
        Assert.Contains("versión más nueva", future.Message, StringComparison.Ordinal);
    }
}
