// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.App.Tests.Theme;
using Unicomp.App.Views.Mechanics.Logic;
using Unicomp.Core.Fabrication;
using Unicomp.Core.Mechanics;
using Unicomp.Core.Serialization;

namespace Unicomp.App.Tests.Views;

/// <summary>Lo que enseña la pestaña Mecánica con la estación de serie (guias\estacion-mecanica.unicomp, ronda M1.8).</summary>
public sealed class MechanicsPanelTests
{
    [Fact]
    public void Materiales_y_comerciales_se_leen_de_paquetes_sin_tablas_sueltas()
    {
        string root = NoLooseColorsTest.RepositoryRoot();
        string included = Path.Combine(root, "dist", "paquetes", "biblioteca");
        var locations = Rodaje.Packages.PackageLocations.Under(Path.Combine(Path.GetTempPath(), "sin-datos-" + Guid.NewGuid().ToString("N")), [included]);
        var (materials, commercials, error) = MechanicsPanel.Load(included, locations);
        Assert.Null(error);
        Assert.NotNull(materials);
        Assert.NotNull(commercials);
    }

    private static MechanicsPanel Station(string file = "estacion-mecanica.unicomp")
    {
        string root = NoLooseColorsTest.RepositoryRoot();
        var (materials, commercials, error) = MechanicsPanel.Load(Path.Combine(root, "build"));
        Assert.Null(error);
        using var stream = File.OpenRead(Path.Combine(root, "guias", file));
        return new MechanicsPanel(UnicompFile.Load(stream).Mechanics, materials!, commercials!);
    }

    /// <summary>C4: el panel dice los grados de libertad de cada cuerpo y lee las relaciones; las comprobaciones llevan la de las relaciones en verde.</summary>
    [Fact]
    public void The_assembly_rows_say_the_rotor_turns()
    {
        var panel = Station();
        var freedom = panel.Freedom();
        Assert.Contains(("Rotor: 1 (gira en Y)", false), freedom);
        Assert.Contains(freedom, f => f.Grounded && f.Text.StartsWith("Caseta", StringComparison.Ordinal));
        var bearing = panel.Model.Mates.First(m => m.JointId == "J14" && m.Kind == MateKind.Concentric);
        Assert.Equal("Concéntrica · Rotor en el 608: eje · Tornillo M8 × 60 (eje Y) – Rodamiento del spinner (eje Y)", panel.MateText(bearing));
        Assert.Contains(panel.Checks, c => c.Id == "relaciones" && c.Status == CheckStatus.Pass && c.Summary.Contains("queda 1 grado de libertad", StringComparison.Ordinal));
        Assert.DoesNotContain(panel.Checks, c => c.Id == "choques");
        var clean = new MechanicsPanel(panel.Model, panel.Materials, MechanicsPanel.Load(Path.Combine(NoLooseColorsTest.RepositoryRoot(), "build")).Commercials!)
        {
            Interference = new InterferenceReport(),
        };
        Assert.Contains(clean.Checks, c => c.Id == "choques" && c.Status == CheckStatus.Pass);
    }

    /// <summary>Los ejemplos de la carpeta guias salen de Mecánica sin comprobaciones en rojo y con la exportación a fabricación activa (repaso del 19-nov: el servo-botón traía «no es un rodamiento»).</summary>
    [Theory]
    [InlineData("servo-boton.unicomp")]
    [InlineData("estacion-mecanica.unicomp")]
    [InlineData("estacion-mecanica-carton.unicomp")]
    [InlineData("monedas-mecanica.unicomp")]
    public void The_examples_open_without_fabrication_errors(string file)
    {
        var panel = Station(file);
        Assert.Empty(panel.Checks.Where(c => c.Status == CheckStatus.Fail).Select(c => $"{c.Name}: {c.Summary}"));
        Assert.Empty(panel.Blockers());
        Assert.NotEmpty(panel.Model.Parts);
    }

    [Fact]
    public void The_tree_groups_the_station_and_labels_material_and_process()
    {
        var rows = Station().Tree();
        Assert.Equal(["Abrigo", "Caseta", "Mástil", "Plantillas", "Punta", "Rotor", "Ventilador"], rows.Where(r => r.PartId is null).Select(r => r.Text).Order(StringComparer.Ordinal));
        Assert.Contains(rows, r => r.Text == "Base · MDF 3 mm · láser");
        Assert.Contains(rows, r => r.Text == "Aro separador ×96 · MDF 3 mm · láser");
        Assert.Contains(rows, r => r.Text == "Mástil · 400 mm");
        Assert.All(rows, r => Assert.NotEqual(CheckStatus.Fail, r.Status));
    }

    [Fact]
    public void The_inspector_tells_material_thickness_and_checks()
    {
        var panel = Station();
        var mast = panel.Model.Parts.Single(p => p.Name == "Mástil");
        var lines = panel.Inspector(mast.Id);
        Assert.Contains(lines, l => l.Label == "Material" && l.Value.StartsWith("Tubo PVC", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.Label.StartsWith("Mástil a flexión en el zócalo, 150 km/h", StringComparison.Ordinal) && l.Value.Contains("N·m", StringComparison.Ordinal));
        var baseLines = panel.Inspector(panel.Model.Parts.Single(p => p.Name == "Base").Id);
        Assert.Contains(baseLines, l => l.Label == "Espesor" && l.Value.StartsWith("3 mm nominal", StringComparison.Ordinal));
    }

    [Fact]
    public void Blocking_checks_go_first_and_paint_their_part_red()
    {
        var panel = Station();
        MechanicsEdits.ReplacePartMaterial(panel.Model, panel.Model.Parts.Single(p => p.Name == "Base").Id, "carton-corrugado-c", 3.3);
        var fresh = new MechanicsPanel(panel.Model, LoadMaterials(), LoadCommercials());
        Assert.Equal(CheckStatus.Fail, fresh.OrderedChecks()[0].Status);
        var baseId = panel.Model.Parts.Single(p => p.Name == "Base").Id;
        Assert.Equal(CheckStatus.Fail, fresh.StatusOf(baseId));
        Assert.Contains(fresh.Scene(), i => i.PartId == baseId && i.Status == CheckStatus.Fail);
        Assert.NotEmpty(fresh.Export("x").Blockers());
    }

    private static MaterialLibrary LoadMaterials() => MechanicsPanel.Load(Path.Combine(NoLooseColorsTest.RepositoryRoot(), "build")).Materials!;

    private static CommercialLibrary LoadCommercials() => MechanicsPanel.Load(Path.Combine(NoLooseColorsTest.RepositoryRoot(), "build")).Commercials!;

    [Fact]
    public void The_scene_has_every_copy_and_the_station_size()
    {
        var panel = Station("estacion-mecanica-carton.unicomp");
        var scene = panel.Scene();
        // Los 7 anillos, las 3 escuadras y los dos muros y techos del cartón salen todos.
        var rings = panel.Model.Parts.Single(p => p.Name == "Anillo del mástil").Id;
        Assert.Equal(7, scene.Count(i => i.PartId == rings));
        var box = MechanicsPanel.Bounds(scene);
        // El mástil sube 400 mm desde la mesa (el rotor, la punta y los platos quedan bajo 0,45 m; la cúpula del difusor llega a 0,47).
        Assert.InRange(box.Max.Y, 0.39f, 0.48f);
        Assert.InRange(box.Max.X - box.Min.X, 0.5f, 1.5f);
        // El encuadre de cerca deja fuera las piezas sueltas (detrás, a z < −0,25 m) y no la base ni el rotor.
        var focus = MechanicsPanel.FocusBounds(scene);
        Assert.True(focus.Min.Z > -0.25f && focus.Max.Y > 0.4f, $"{focus}");
    }

    [Fact]
    public void The_bill_lists_sheets_profiles_and_commercials()
    {
        var bom = Station().Bom();
        Assert.Contains(bom, l => l.Group == "Láminas" && l.Name.StartsWith("MDF", StringComparison.Ordinal) && l.Detail.StartsWith("2 hojas de 600 × 400", StringComparison.Ordinal));
        Assert.Contains(bom, l => l.Group == "Comerciales" && l.Name == "Tornillo DIN 933 M8 × 60, 8.8" && l.Quantity == 1);
        Assert.Contains(bom, l => l.Group == "Comerciales" && l.Name == "Tuerca DIN 934 M8" && l.Quantity == 5);
        Assert.Contains(bom, l => l.Group == "Comerciales" && l.Name.StartsWith("Imán de neodimio Ø 5 × 3", StringComparison.Ordinal) && l.Quantity == 3);
        Assert.Contains(bom, l => l.Group == "Perfiles" && l.Name.StartsWith("Tubo PVC", StringComparison.Ordinal));
    }

    /// <summary>El organizador de monedas (ronda M2): piezas impresas con su malla, masa y tiempo; lo impreso en total y las alternativas.</summary>
    [Fact]
    public void Coin_printed_parts_show_mesh_print_and_alternatives()
    {
        var panel = Station("monedas-mecanica.unicomp");
        var tube = panel.Model.Parts.Single(p => p.Name == "t_P1-P2_2");
        Assert.Contains(panel.Tree(), r => r.Text == "t_P1-P2_2 · PLA · impresión 3D");
        var lines = panel.Inspector(tube.Id);
        Assert.Contains(lines, l => l.Label == "Malla" && l.Value.EndsWith("estanca", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.Label == "Impresión" && l.Value == "capa 0,2 mm, 4 perímetros, relleno 15 %");
        Assert.Contains(lines, l => l.Label == "Masa y tiempo" && l.Value.Contains(" g y ", StringComparison.Ordinal));
        var totals = panel.PrintTotals();
        Assert.NotNull(totals);
        Assert.InRange(totals.Value.Grams, 3200, 3400);
        Assert.Equal(4, totals.Value.Spools);
        var alternatives = panel.Alternatives(tube.Id);
        Assert.Contains(alternatives, a => MechanicsPanel.AlternativeText(a).StartsWith("Imprimir en PETG impreso: no (", StringComparison.Ordinal));
        Assert.Contains(alternatives, a => a.Ok && MechanicsPanel.AlternativeText(a).StartsWith("Relleno del 40 % · FS", StringComparison.Ordinal));
        Assert.Equal(["pla-fdm"], panel.PrintedMaterials());
    }

    /// <summary>
    /// Lo que corre un Refresh de la pestaña (fuera del hilo de la interfaz): comprobaciones, lista, impresión, bloqueos con las tandas,
    /// escena y las alternativas de la pieza elegida, en las monedas (234 mallas). La segunda vez (otro cambio, mismas mallas) reutiliza la
    /// malla en la cama, el STL y la malla de la escena de cada pieza.
    /// </summary>
    [Fact]
    public void Coin_refresh_with_a_printed_part_selected_is_fast()
    {
        var model = Station("monedas-mecanica.unicomp").Model;
        var (materials, commercials, _) = MechanicsPanel.Load(Path.Combine(NoLooseColorsTest.RepositoryRoot(), "build"));
        string tube = model.Parts.Single(p => p.Name == "t_P1-P2_2").Id;
        var cold = System.Diagnostics.Stopwatch.StartNew();
        var first = new MechanicsPanel(MechanicsPanel.Snapshot(model), materials!, commercials!).Prepare(tube);
        cold.Stop();
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var second = new MechanicsPanel(MechanicsPanel.Snapshot(model), materials!, commercials!).Prepare(tube);
        watch.Stop();
        Assert.Empty(second.Blockers());
        Assert.NotEmpty(second.Alternatives(tube));
        Assert.Same(first.Scene()[0].Mesh, second.Scene()[0].Mesh);
        // Medido: 129 ms (la primera vez, con las 234 mallas por girar a la cama y triangular, ~2 s). Antes, cada Refresh corría unas 12 veces el nivel 1 girando las 234 mallas, en el hilo de la interfaz.
        Assert.True(watch.ElapsedMilliseconds < 600, $"Refresh de las monedas con una pieza elegida: {watch.ElapsedMilliseconds} ms (la primera vez, {cold.ElapsedMilliseconds} ms)");
    }
}
