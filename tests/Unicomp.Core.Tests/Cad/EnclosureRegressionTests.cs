// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text.Json.Nodes;
using Unicomp.Core.Cad;
using Unicomp.Core.Cad.Kernel;
using Unicomp.Core.Catalog;
using Unicomp.Core.Collab;
using Unicomp.Core.Editor;
using Unicomp.Core.Geometry;
using Unicomp.Core.Serialization;

namespace Unicomp.Core.Tests.Cad;

public sealed class EnclosureRegressionTests
{
    private static EnclosureSpec Spec => new(new(new(-.02f, -.005f, -.02f), new(.02f, .04f, .02f)), ["U1"]);

    private static PartResult Regenerate(PartDefinition part, EnclosurePlan plan)
    {
        var result = new PartRegenerator(Kernel.Occt, new PartCache()).Regenerate(part, new([]) { EnclosurePlan = plan });
        Assert.False(result.Blocks, string.Join(";", result.Features.Select(f => f.Message)));
        Assert.NotNull(result.Body);
        Assert.True(Kernel.Occt.IsValid(result.Body.Shape));
        return result;
    }

    private static double VolumeIn(PartResult result, Point3d at, double x, double y, double z)
    {
        using var probe = Kernel.Occt.Box(at, x, y, z);
        using var common = Kernel.Occt.Combine(BooleanOp.Common, result.Body!.Shape, probe);
        return Kernel.Occt.MassProperties(common).Volume;
    }

    [OcctFact]
    public void Giro_del_USB_corta_la_pared_nueva_y_cierra_la_anterior()
    {
        var (circuit, layout, catalog) = EnclosurePlanTests.Station();
        var initial = EnclosurePlanner.Plan(Spec, circuit, layout, catalog);
        var part = EnclosureCad.Create(Spec, initial);
        var before = Regenerate(part, initial);
        layout.Place(new("U1", Vector3.Zero, 90));
        var plan = EnclosurePlanner.Plan(Spec, circuit, layout, catalog);
        Assert.False(plan.Blocks);
        var after = Regenerate(part, plan);
        Assert.Equal(8, VolumeIn(before, new(-1, 20, 9), 2, 2, 2), 4);
        Assert.Equal(0, VolumeIn(after, new(-1, 20, 9), 2, 2, 2), 4);
        Assert.Equal(0, VolumeIn(before, new(20, -1, 9), 2, 2, 2), 4);
        Assert.Equal(8, VolumeIn(after, new(20, -1, 9), 2, 2, 2), 4);
    }

    [OcctFact]
    public void LED_inferido_hacia_arriba_perfora_la_tapa()
    {
        var (circuit, layout, _) = EnclosurePlanTests.Station();
        var led = new ComponentDefinition("NodeMCU", "LED", "led", "D", [], new(ElectricalModel.Led), new(SymbolKind.Module));
        layout.Place(new("U1", new(0, .035f, 0)));
        var plan = EnclosurePlanner.Plan(Spec, circuit, layout, new(3, [led]));
        var port = Assert.Single(plan.Operations);
        Assert.True(port.Inferred);
        Assert.Null(port.Error);
        var result = Regenerate(EnclosureCad.Create(Spec, plan), plan);
        double lidVolume = 44 * 44 * 2 - Math.PI * Math.Pow(port.Diameter / 2, 2) * 2;
        Assert.InRange(Math.Abs(lidVolume - VolumeIn(result, new(-22, -22, 40 + Spec.Clearance), 44, 44, 2)), 0, .05);
    }

    [OcctTheory]
    [InlineData(.005f)]
    [InlineData(-.001f)]
    public void Torre_sigue_unida_al_suelo_y_el_taladro_al_subir_o_bajar_la_placa(float height)
    {
        var (circuit, layout, catalog) = EnclosurePlanTests.Station();
        var initial = EnclosurePlanner.Plan(Spec, circuit, layout, catalog);
        var part = EnclosureCad.Create(Spec, initial);
        var before = Regenerate(part, initial);
        layout.Place(new("U1", new(0, height, 0)));
        var plan = EnclosurePlanner.Plan(Spec, circuit, layout, catalog);
        var after = Regenerate(part, plan);
        Assert.Equal(2, Kernel.Occt.Count(after.Body!.Shape, SubshapeKind.Solid));
        Assert.Equal(Kernel.Occt.Bounds(before.Body!.Shape).Min.Z, Kernel.Occt.Bounds(after.Body.Shape).Min.Z, 5);
        var mount = Assert.Single(plan.Operations, o => o.Kind == "mount");
        double annulus = Math.PI * (mount.Width * mount.Width - mount.Diameter * mount.Diameter) / 4;
        Assert.Equal(annulus * height * 1000, Kernel.Occt.MassProperties(after.Body.Shape).Volume
            - Kernel.Occt.MassProperties(before.Body.Shape).Volume, 3);
        Assert.Equal(0, VolumeIn(after, new(-.5, -.5, -5), 1, 1, mount.Height), 4);
    }

    [OcctTheory]
    [InlineData(0)]
    [InlineData(6)]
    public void Refresh_actualiza_las_medidas_del_boceto(double diameter)
    {
        var op = new EnclosureOperation("U1/usb", "port", new(20, 0, 10), new(1, 0, 0), 4, 3, diameter == 0 ? 0 : 3);
        var initial = new EnclosurePlan("antes", [op], []);
        var part = EnclosureCad.Create(Spec, initial);
        var plan = new EnclosurePlan("despues", [op with { Width = 10, Height = 8, Diameter = diameter }], []);
        var empty = Regenerate(EnclosureCad.Create(Spec, new("vacia", [], [])), new("vacia", [], []));
        var result = Regenerate(part, plan);
        double area = diameter == 0 ? 80 : Math.PI * diameter * diameter / 4;
        Assert.Equal(area * Spec.Wall, Kernel.Occt.MassProperties(empty.Body!.Shape).Volume
            - Kernel.Occt.MassProperties(result.Body!.Shape).Volume, 3);
        Assert.Equal(part.Features.Select(f => f.Id), EnclosureCad.Refresh(part, plan).Features.Select(f => f.Id));
    }

    [Theory]
    [InlineData("ESP")]
    [InlineData("ZZZ")]
    public void Zona_reservada_detecta_fijaciones_de_otros_componentes_sin_depender_del_orden(string reference)
    {
        var (circuit, layout, catalog) = EnclosurePlanTests.Station();
        var antenna = new ComponentDefinition("radio", "Radio", "micros", "U", [], new(ElectricalModel.None), new(SymbolKind.Module))
        {
            Keepouts = [new("antena", "rf", new(new(-.001f, -.001f, -.001f), new(.001f, .001f, .001f)))],
        };
        circuit.Components.Add(new(reference, "radio"));
        layout.Place(new(reference, Vector3.Zero));
        var plan = EnclosurePlanner.Plan(Spec with { Components = [reference, "U1"] }, circuit, layout,
            new(3, [catalog.Find("NodeMCU")!, antenna]));
        Assert.Contains(reference + "/antena", Assert.Single(plan.Operations, o => o.Kind == "mount").Error!);
    }

    [Theory]
    [InlineData(0f, 1f)]
    [InlineData(90f, 1f)]
    [InlineData(180f, 1f)]
    [InlineData(270f, 1f)]
    [InlineData(0f, 2f)]
    public void Puerto_dentro_del_grueso_de_la_pared_se_proyecta_al_plano_interior(float rotation, float scale)
    {
        var (circuit, layout, catalog) = EnclosurePlanTests.Station();
        var definition = catalog.Find("NodeMCU")!;
        var port = definition.Ports![0] with { Direction = new(scale, 0, 0) };
        layout.Place(new("U1", new Vector3(.0105f, 0, 0).RotateY(rotation), rotation));
        var plan = EnclosurePlanner.Plan(Spec, circuit, layout, new(3, [definition with { Ports = [port] }]));
        var opening = Assert.Single(plan.Operations, o => o.Kind == "port");
        Assert.Null(opening.Error);
        Assert.Equal(20, Math.Max(Math.Abs(opening.Position.X), Math.Abs(opening.Position.Y)), 4);
        layout.Place(new("U1", new Vector3(.0125f, 0, 0).RotateY(rotation), rotation));
        Assert.True(EnclosurePlanner.Plan(Spec, circuit, layout, catalog).Blocks);
    }

    [OcctTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void Json_sin_components_o_con_null_se_lee_como_lista_vacia(bool explicitNull)
    {
        var assembly = new Assembly();
        assembly.Mechanics.PartDefinitions.Add(EnclosureCad.Create(Spec, new("vacia", [], [])));
        var root = JsonNode.Parse(AssemblyJson.Write(assembly))!;
        var enclosure = (JsonObject)root["mechanics"]!["partDefinitions"]![0]!["enclosure"]!;
        if (explicitNull) enclosure["components"] = null;
        else enclosure.Remove("components");
        var restored = AssemblyJson.Read(root.ToJsonString());
        var part = Assert.Single(restored.Mechanics.PartDefinitions);
        var (_, _, catalog) = EnclosurePlanTests.Station();
        var session = new EditorSession(catalog, restored);
        Assert.Empty(session.Part.Context(part).EnclosurePlan!.Operations);
        Assert.DoesNotContain(ProjectMerge.Check(new(restored, new Dictionary<string, byte[]>()), catalog), p => p.Domain == "mechanics");
        Assert.Empty(part.Enclosure!.Components);
        _ = session.Part.FinalHash(part);
        _ = session.Part.Current(part);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Especificacion_invalida_no_derrumba_el_contexto_de_la_sesion(bool nullElement)
    {
        var (circuit, layout, catalog) = EnclosurePlanTests.Station();
        var part = EnclosureCad.Create(Spec, EnclosurePlanner.Plan(Spec, circuit, layout, catalog));
        part.Enclosure = nullElement ? Spec with { Components = [null!] } : Spec with { Wall = 0 };
        var assembly = new Assembly();
        assembly.Mechanics.PartDefinitions.Add(part);
        var session = new EditorSession(catalog, assembly);
        Assert.Null(session.Part.Context(part).EnclosurePlan);
        Assert.All(EnclosureCad.Refresh(part, null).Features.Where(f => f.Origin is not null), f => Assert.NotEmpty(f.Param("originError")!));
        _ = session.Part.FinalHash(part);
        _ = session.Part.Current(part);
    }
}
