// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Cad;
using Unicomp.Core.Editor;
using Unicomp.Core.Fabrication;
using Unicomp.Core.Mechanics;

namespace Unicomp.Core.Tests.Cad;

/// <summary>
/// Las piezas modeladas dentro del montaje (revisión de C2): cada instancia con su T y su variante, las cerradas siguen al
/// material, T es siempre la de la instancia (D-018), las operaciones en rojo o ámbar bloquean la fabricación y renombrar un
/// boceto arrastra sus cotas.
/// </summary>
public sealed class PartAssemblyTests
{
    /// <summary>Una pared de 150 × 90 extruida T, de MDF de 3; devuelve la sesión, el id de la pieza y el de la extrusión.</summary>
    private static (EditorSession Session, string Part, string Extrude) Wall()
    {
        var session = new EditorSession(TestCatalog.Create());
        string id = session.Part.NewPart("Pared", "mdf", 3);
        session.Sketch.NewSketch();
        session.Sketch.SetTool(SketchTool.Rectangle);
        session.Sketch.Click(0, 0);
        session.Sketch.Click(150, 90);
        string sk = session.Part.Definition!.Features[0].Id;
        string e = session.Part.Add(new Feature("", FeatureKinds.Extrude).With("sketch", sk).With("distance", "T"));
        return (session, id, e);
    }

    private static double Volume(PartResult r) => Kernel.Occt.MassProperties(r.Body!.Shape).Volume;

    [OcctFact]
    public async Task A_closed_part_follows_the_material_and_shows_its_last_mesh_in_the_meantime()
    {
        var (session, id, _) = Wall();
        var p = session.Part;
        p.Activate(null);
        Assert.Single(p.Stale());
        Assert.Equal(1, await p.RegenerateStaleAsync());
        var def = session.Views.Assembly.Mechanics.FindDefinition(id)!;
        var (mesh, fresh, result) = p.Shown(def, p.Instances(def).Single());
        Assert.True(fresh);
        Assert.NotNull(mesh);
        Assert.Equal(150 * 90 * 3, Volume(result!), 3);

        session.Views.EditMechanics("a cartón", m => MechanicsEdits.ReplaceSheetMaterial(m, "mdf", 3, "carton-corrugado-c", 3.3));
        def = session.Views.Assembly.Mechanics.FindDefinition(id)!;
        var instance = p.Instances(def).Single();
        var meanwhile = p.Shown(def, instance);
        Assert.False(meanwhile.Fresh);
        Assert.Same(mesh, meanwhile.Mesh);
        Assert.Equal(1, await p.RegenerateStaleAsync());
        var now = p.Shown(def, instance);
        Assert.True(now.Fresh);
        Assert.Equal(150 * 90 * 3.3, Volume(now.Result!), 3);
    }

    /// <summary>
    /// Unión C2 + M2: la pestaña Mecánica refresca en otro hilo y lanza RegenerateStaleAsync después de que la pieza abierta
    /// empezó a regenerarse; no debe cancelarla ni lanzar la misma huella otra vez.
    /// </summary>
    [OcctFact]
    public async Task Regenerating_the_open_part_is_not_cancelled_by_the_stale_pass()
    {
        var (session, id, _) = Wall();
        var p = session.Part;
        var def = session.Views.Assembly.Mechanics.FindDefinition(id)!;
        var open = p.RegenerateAsync(def);
        Assert.Equal(0, await p.RegenerateStaleAsync());
        var r = await open;
        Assert.Equal(150 * 90 * 3, Volume(r), 3);
        Assert.Same(r, p.Current(def));
        Assert.Empty(p.Stale());
    }

    [OcctFact]
    public async Task T_is_always_the_thickness_of_the_instance_and_a_global_T_cannot_shadow_it()
    {
        var (session, id, _) = Wall();
        var p = session.Part;
        Assert.False(session.Sketch.SetVariable("T", "5"));
        Assert.Contains("espesor del material", session.Sketch.Notice, StringComparison.Ordinal);
        Assert.False(p.SetVariable("T", "5"));
        Assert.False(p.SetVariable("kerf", "0.2"));
        // Un archivo anterior con T del montaje: se ignora, y el cambio de material sí llega.
        session.Views.EditMechanics("T a mano", m => m.Variables.Add(new CadVariable("T", "5")));
        Assert.Equal(150 * 90 * 3, Volume(p.Regenerate()), 3);
        session.Views.EditMechanics("a cartón", m => MechanicsEdits.ReplaceSheetMaterial(m, "mdf", 3, "carton-corrugado-c", 3.3));
        await p.RegenerateStaleAsync();
        var def = session.Views.Assembly.Mechanics.FindDefinition(id)!;
        Assert.Equal(150 * 90 * 3.3, Volume(p.Current(def)!), 3);
    }

    [OcctFact]
    public async Task Each_instance_regenerates_with_its_own_thickness()
    {
        var (session, id, _) = Wall();
        var p = session.Part;
        session.Views.EditMechanics("otra pared", m => m.Parts.Add(m.Parts.Single() with { Id = "M9", NominalThickness = 6 }));
        Assert.Equal(2, p.Stale().Count);
        Assert.Equal(2, await p.RegenerateStaleAsync());
        var def = session.Views.Assembly.Mechanics.FindDefinition(id)!;
        var volumes = p.Instances(def).Select(i => Volume(p.Shown(def, i).Result!)).ToList();
        Assert.Equal(150 * 90 * 3, volumes[0], 3);
        Assert.Equal(150 * 90 * 6, volumes[1], 3);
        Assert.NotSame(p.Shown(def, p.Instances(def).First()).Mesh, p.Shown(def, p.Instances(def).Last()).Mesh);
    }

    [OcctFact]
    public async Task An_operation_in_red_blocks_fabrication()
    {
        var (session, _, extrude) = Wall();
        var p = session.Part;
        var mechanics = session.Views.Assembly.Mechanics;
        FabricationExport Export() => new(session.Views.Assembly.Mechanics, MechanicsLibraryTests.Materials(), MechanicsLibraryTests.Commercials()) { Modeled = p.ResultOf };
        // Sin regenerar todavía, o sin la sesión, no se sabe: bloquea.
        Assert.Contains(new FabricationExport(mechanics, MechanicsLibraryTests.Materials(), MechanicsLibraryTests.Commercials()).Blockers(), r => r.Contains("«Pared» aún no está regenerada", StringComparison.Ordinal));
        await p.RegenerateStaleAsync();
        Assert.DoesNotContain(Export().Blockers(), r => r.Contains("Pared", StringComparison.Ordinal));
        Assert.True(p.SetParam(extrude, "distance", "no_existe"));
        await p.RegenerateStaleAsync();
        Assert.Contains(Export().Blockers(), r => r.Contains("«Pared»: la operación «Extrusión 1» está en rojo", StringComparison.Ordinal));
    }

    [OcctFact]
    public void Renaming_a_sketch_feature_renames_its_sketch_too()
    {
        var (session, id, _) = Wall();
        Assert.True(session.Part.Rename(session.Part.Definition!.Features[0].Id, "Muro sur"));
        Assert.Equal("Muro sur", session.Views.Assembly.Mechanics.FindDefinition(id)!.Features[0].Sketch!.Name);
        session.Views.History.Undo();
        Assert.NotEqual("Muro sur", session.Views.Assembly.Mechanics.FindDefinition(id)!.Features[0].Sketch!.Name);
    }

    [OcctFact]
    public void Renaming_a_sketch_rewrites_the_expressions_that_use_its_dimensions()
    {
        var (session, id, extrude) = Wall();
        var p = session.Part;
        var def = p.Definition!;
        var sketchFeature = def.Features[0];
        string line = sketchFeature.Sketch!.Entities.First(e => e.Kind == SketchEntityKind.Line).Id;
        string old = PartRegenerator.DimensionSuffix(sketchFeature);
        session.Views.EditCad("cota", () =>
            p.Definition!.Features[0].Sketch!.Constraints.Add(new SketchConstraint("K99", ConstraintKind.Distance, [line]) { Expr = "150", Name = "D9" }));
        Assert.True(p.SetParam(extrude, "distance", $"D9@{old} / 50"));
        double before = Volume(p.Regenerate());
        Assert.Equal(150 * 90 * 3, before, 3);

        Assert.True(p.Rename(sketchFeature.Id, "Muro sur"));
        def = session.Views.Assembly.Mechanics.FindDefinition(id)!;
        Assert.Equal("D9@Murosur / 50", def.Find(extrude)!.Param("distance"));
        var after = p.Regenerate();
        Assert.All(after.Features, f => Assert.Equal(FeatureStatus.Ok, f.Status));
        Assert.Equal(before, Volume(after), 6);
        // Un solo paso de deshacer vuelve todo atrás.
        session.Views.History.Undo();
        Assert.Equal($"D9@{old} / 50", session.Views.Assembly.Mechanics.FindDefinition(id)!.Find(extrude)!.Param("distance"));
    }
}
