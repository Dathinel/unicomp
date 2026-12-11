// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text.Json;
using System.Text.Json.Nodes;
using Unicomp.Core.Catalog;
using Unicomp.Core.Geometry;
using Unicomp.Core.Mechanics;
using Unicomp.Core.Nets;
using Unicomp.Core.Serialization;
using Unicomp.Core.Sync;

namespace Unicomp.Core.Tests;

/// <summary>montaje.json v4 con la sección mecánica (D-013): un v3 carga, la v4 va y vuelve y el Circuit manda sobre los cuerpos.</summary>
public class MechanicsModelTests
{
    private static Assembly WithMechanics(out string led)
    {
        var views = new CircuitViews(TestCatalog.Create());
        led = views.AddComponent("led_5mm_rojo", anchor3D: new Hole("c", 20));
        var m = views.Assembly.Mechanics;
        m.Parts.Add(new MechPart("P1", "Muro largo", PartKind.Sheet, new Pose(new Vector3(0, 0, 3))) { MaterialId = "mdf", Process = Process.Laser, Thickness = "T", Quantity = 2, Group = "Caseta" });
        m.Parts.Add(new MechPart("P2", "Mástil", PartKind.Stock) { MaterialId = "pvc-presion", Process = Process.Saw, Section = new StockSection(SectionShape.Tube, 21.34, 1.58), Length = 400 });
        m.Parts.Add(new MechPart("P3", "Tornillo", PartKind.Commercial) { DefinitionId = "DIN933-M8x60" });
        m.Bodies.Add(new MechBody(led, new Pose(new Vector3(10, 20, 30), Qw: 1)));
        m.Joints.Add(new MechJoint("J1", JointKind.Bolted, ["P1", "P2"], ["DIN933-M8x60", "DIN934-M8"], new Vector3(0, 1, 0)));
        m.Supports.Add(new MechSupport("P2", SupportKind.Fixed, Normal: new Vector3(0, 1, 0)));
        m.Loads.Add(new MechLoad("L1", LoadKind.Mass, 0.01, LoadDuration.Sustained) { BodyReference = led });
        m.Loads.Add(new MechLoad("L2", LoadKind.Wind, 11.1) { PartId = "P2", Direction = new Vector3(1, 0, 0) });
        return views.Assembly;
    }

    [Fact]
    public void A_v4_assembly_round_trips_its_mechanics()
    {
        var a = WithMechanics(out var led);
        string json = AssemblyJson.Write(a);
        Assert.Contains($"\"version\": {FormatVersion.Current}", json, StringComparison.Ordinal);
        var back = AssemblyJson.Read(json);
        Assert.Equal(json, AssemblyJson.Write(back));
        Assert.Equal("ISO 2768-m", back.Mechanics.GeneralTolerance);
        Assert.Equal(ProjectionMethod.First, back.Mechanics.Projection);
        Assert.Equal(2, back.Mechanics.Parts[0].Quantity);
        Assert.Equal(21.34, back.Mechanics.Parts[1].Section!.D);
        Assert.Equal(led, back.Mechanics.Bodies.Single().Reference);
        Assert.Equal(["DIN933-M8x60", "DIN934-M8"], back.Mechanics.Joints[0].Hardware!);
    }

    [Fact]
    public void A_v3_assembly_loads_with_empty_mechanics()
    {
        var node = JsonNode.Parse(AssemblyJson.Write(WithMechanics(out _)))!.AsObject();
        node.Remove("mechanics");
        node["version"] = 3;
        var a = AssemblyJson.Read(node.ToJsonString());
        Assert.Equal(FormatVersion.Current, a.Version);
        Assert.Empty(a.Mechanics.Parts);
        Assert.Empty(a.Mechanics.Bodies);
        Assert.Single(a.Circuit.Components);
        // El v1 de siempre también.
        Assert.Empty(AssemblyJson.Read(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Datos", "montaje-v1.json"))).Mechanics.Loads);
    }

    [Theory]
    [InlineData("\"mechanics\": null")]
    [InlineData("\"mechanics\": {\"parts\": null}")]
    [InlineData("\"mechanics\": {\"bodies\": [null]}")]
    public void Null_mechanics_or_null_items_are_rejected(string fragment)
    {
        var node = JsonNode.Parse(AssemblyJson.Write(new Assembly()))!.AsObject();
        node.Remove("mechanics");
        string json = node.ToJsonString().TrimEnd('}') + ", " + fragment + "}";
        var ex = Assert.Throws<JsonException>(() => AssemblyJson.Read(json));
        Assert.Contains("mechanics", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Removing_a_component_from_the_circuit_drops_its_body_and_mass_loads()
    {
        var a = WithMechanics(out var led);
        var views = new CircuitViews(TestCatalog.Create(), a);
        views.RemoveComponent(led);
        Assert.Empty(a.Mechanics.Bodies);
        Assert.Equal(["L2"], a.Mechanics.Loads.Select(l => l.Id));
        Assert.Equal(3, a.Mechanics.Parts.Count);
        views.Undo();
        Assert.Single(views.Assembly.Mechanics.Bodies);
    }

    [Fact]
    public void Renaming_a_component_moves_its_body_and_drop_unknown_removes_it()
    {
        var a = WithMechanics(out var led);
        var views = new CircuitViews(TestCatalog.Create(), a);
        Assert.True(views.SetReference(led, "D9"));
        Assert.Equal("D9", a.Mechanics.Bodies.Single().Reference);
        Assert.Equal("D9", a.Mechanics.Loads[0].BodyReference);
        var dropped = AssemblyJson.DropUnknown(a, new ComponentCatalog(1, []));
        Assert.Single(dropped);
        Assert.Empty(a.Mechanics.Bodies);
        Assert.Single(a.Mechanics.Loads);
    }
}
