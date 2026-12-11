// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Cad;
using Unicomp.Core.Catalog;
using Unicomp.Core.Collab;
using Unicomp.Core.Editor;
using Unicomp.Core.Fabrication;
using Unicomp.Core.Geometry;
using Unicomp.Core.Serialization;
using Unicomp.Core.Simulation;

namespace Unicomp.Core.Tests.Cad;

public sealed class EnclosureIntegrationTests
{
    [Fact]
    public void Caja_con_especificacion_no_predeterminada_va_y_vuelve_por_json()
    {
        var spec = new EnclosureSpec(new(new(-.03f, .01f, -.04f), new(.08f, .06f, .09f)), ["U7", "J2"])
        {
            Wall = 3.5, Clearance = .6, Metal = true, Ip = true,
        };
        var assembly = new Assembly();
        assembly.Mechanics.PartDefinitions.Add(new PartDefinition { Id = "caja", Name = "Caja", Enclosure = spec });

        string json = AssemblyJson.Write(assembly);
        var back = AssemblyJson.Read(json);
        var restored = Assert.Single(back.Mechanics.PartDefinitions).Enclosure;
        Assert.NotNull(restored);
        Assert.Equal(spec.Interior, restored.Interior);
        Assert.Equal(spec.Components, restored.Components);
        Assert.Equal(spec.Wall, restored.Wall);
        Assert.Equal(spec.Clearance, restored.Clearance);
        Assert.Equal(spec.Metal, restored.Metal);
        Assert.Equal(spec.Ip, restored.Ip);
        Assert.Equal(json, AssemblyJson.Write(back));
    }

    [OcctFact]
    public void ProjectMerge_comprueba_la_caja_sana_y_detecta_el_componente_borrado_y_la_especificacion_invalida()
    {
        var definition = new ComponentDefinition("placa", "Placa", "micros", "U", [], new(ElectricalModel.None), new(SymbolKind.Module))
        {
            Ports = [new("usb", "jack", "rect", 8, 4, 0, new(.01f, .01f, 0), new(1, 0, 0))],
        };
        var catalog = new ComponentCatalog(3, [definition]);
        var assembly = new Assembly();
        assembly.Circuit.Components.Add(new("U1", "placa"));
        assembly.Layout3D.Place(new("U1", Vector3.Zero));
        var s = new EditorSession(catalog, assembly);
        var spec = new EnclosureSpec(new(new(-.02f, -.005f, -.02f), new(.02f, .04f, .02f)), ["U1"]);
        string id = s.Part.NewEnclosure(spec);
        var snapshot = new ProjectSnapshot(AssemblyJson.Read(AssemblyJson.Write(assembly)), new Dictionary<string, byte[]>());
        Assert.DoesNotContain(ProjectMerge.Check(snapshot, catalog), p => p.Domain == "mechanics" && p.Id.StartsWith("cad:", StringComparison.Ordinal));

        snapshot.Assembly.Circuit.Components.RemoveAll(c => c.Reference == "U1");
        snapshot.Assembly.Layout3D.Remove("U1");
        Assert.Contains(ProjectMerge.Check(snapshot, catalog), p => p.Domain == "mechanics" && p.Id.StartsWith("cad:", StringComparison.Ordinal));

        snapshot.Assembly.Mechanics.PartDefinitions.Single().Enclosure = spec with { Wall = 0 };
        Assert.Contains(ProjectMerge.Check(snapshot, catalog), p => p.Domain == "mechanics" && p.Id == $"cad:{id}:caja");
    }

    [Fact]
    public void Calor_usa_solo_las_cargas_simuladas_dentro_de_la_caja()
    {
        var sim = new Simulator(2);
        sim.Add(new VoltageSource(1, 0, new Dc(5)) { Name = "V1" });
        sim.Add(new Resistor(1, 0, 25) { Name = "U1" });
        sim.Add(new Resistor(1, 0, 25) { Name = "fuera" });
        sim.Step(.001);
        var spec = new EnclosureSpec(new(new(0, 0, 0), new(.1f, .04f, .06f)), ["U1", "V1"]);
        var heat = EnclosurePhysics.FromSimulation(spec, sim, 25);
        Assert.Equal(1, heat.Power, 7);
        double exteriorArea = 2 * (.104 * .044 + .104 * .064 + .044 * .064);
        Assert.Equal(25 + 1 / (5 * exteriorArea), heat.Temperature, 4);
        Assert.Throws<ArgumentOutOfRangeException>(() => EnclosurePhysics.FromSimulation(spec, sim, double.NaN));
    }

    [OcctFact]
    public async Task Sesion_mueve_huecos_bloquea_Fabricar_y_deshace_el_asistente_entero()
    {
        var definition = new ComponentDefinition("placa", "Placa", "micros", "U", [], new(ElectricalModel.None), new(SymbolKind.Module))
        {
            Ports = [new("usb", "jack", "rect", 8, 4, 0, new(.01f, .01f, 0), new(1, 0, 0))],
        };
        var assembly = new Assembly();
        assembly.Circuit.Components.Add(new("U1", "placa"));
        assembly.Layout3D.Place(new("U1", Vector3.Zero));
        var s = new EditorSession(new(3, [definition]), assembly);
        var spec = new EnclosureSpec(new(new(-.02f, -.005f, -.02f), new(.02f, .04f, .02f)), ["U1"]);
        string id = s.Part.NewEnclosure(spec);
        var first = await s.Part.RegenerateAsync(s.Part.Definition!);
        Assert.False(first.Blocks, string.Join(";", first.Features.Select(f => f.Message)));
        s.Views.PlaceFree("U1", new(0, .005f, 0));
        var moved = await s.Part.RegenerateAsync(s.Part.Definition!);
        Assert.False(moved.Blocks);
        Assert.NotEqual(first.FinalHash, moved.FinalHash);
        var refreshed = EnclosureCad.Refresh(s.Part.Definition!, s.Part.Context(s.Part.Definition!).EnclosurePlan);
        var original = s.Part.Definition!.Features.First(f => f.Origin == "U1/usb" && f.Kind == FeatureKinds.Point);
        Assert.Equal(5, double.Parse(refreshed.Find(original.Id)!.Param("z")!, System.Globalization.CultureInfo.InvariantCulture)
            - double.Parse(original.Param("z")!, System.Globalization.CultureInfo.InvariantCulture), 4);
        s.Views.RemoveComponent("U1");
        var lost = await s.Part.RegenerateAsync(s.Part.Definition!);
        Assert.True(lost.Blocks);
        var export = new FabricationExport(s.Part.Mechanics, MechanicsLibraryTests.Materials(), MechanicsLibraryTests.Commercials()) { Modeled = s.Part.ResultOf };
        string folder = Path.Combine(Path.GetTempPath(), "no-exportar-" + Guid.NewGuid());
        Assert.Throws<FabricationBlockedException>(() => export.Write(folder));
        Assert.False(Directory.Exists(folder));
        s.Views.History.Undo();
        s.Views.History.Undo();
        Assert.Equal(first.FinalHash, (await s.Part.RegenerateAsync(s.Part.Definition!)).FinalHash);
        s.Views.History.Undo();
        Assert.Empty(s.Part.Mechanics.PartDefinitions);
        s.Views.History.Redo();
        Assert.Equal(id, Assert.Single(s.Part.Mechanics.PartDefinitions).Id);
    }
}
