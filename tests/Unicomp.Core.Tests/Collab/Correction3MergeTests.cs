// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text.Json.Nodes;
using Unicomp.Core.Collab;
using Unicomp.Core.Mechanics;
using Unicomp.Core.Serialization;

namespace Unicomp.Core.Tests.Collab;

public sealed class Correction3MergeTests
{
    private static Assembly Simple()
    {
        var a = new Assembly();
        a.Circuit.Components.Add(new("U1", "ESP32_DevKit_38P") { Uid = "micro" });
        a.Circuit.Components.Add(new("R1", "Resistencia_10k", 10000) { Uid = "resistor" });
        return a;
    }
    private static Assembly Clone(Assembly a) => AssemblyJson.Read(AssemblyJson.Write(a));
    private static ProjectSnapshot Snapshot(Assembly a) => new(a, new Dictionary<string, byte[]>());

    [Fact]
    public void Existing_invalid_pin_does_not_hide_new_short()
    {
        var b = Simple();
        b.Schematic.Manual = true;
        b.Schematic.Symbols.Add(new("R1", new(0, 0)));
        b.Circuit.Wires.Add(new("invalid", new("U1", "missing"), new("R1", "2")));
        var m = Clone(b); var t = Clone(b);
        m.Circuit.Wires.Add(new("mine", new("U1", "5V"), new("R1", "1")));
        t.Circuit.Wires.Add(new("theirs", new("U1", "GND"), new("R1", "1")));
        var merge = new ProjectMerge(Snapshot(b), Snapshot(m), Snapshot(t), EstacionMeteoTests.Catalog);
        Assert.False(merge.CanAccept);
        Assert.NotEmpty(merge.Problems);
    }

    [Fact]
    public void Rename_translates_new_mechanical_device_reference()
    {
        var b = Simple(); var m = Clone(b); var t = Clone(b);
        m.Circuit.Components[0] = m.Circuit.Components[0] with { Reference = "U2" };
        t.Mechanics.Parts.Add(new MechPart("P1", "Actuador", PartKind.Imported) { Device = "U1" });
        t.Mechanics.Loads.Add(new MechLoad("L1", LoadKind.Mass, 1) { BodyReference = "U1" });
        t.Mechanics.MotionStudies.Add(new MotionStudy("S1", "Movimiento")
        {
            Motors = [new Motor("motor", MotorKind.Rotary, new MateRef("P1", MateGeometry.Axis, default, default)) { Sensor = "U1" }],
        });
        var merge = new ProjectMerge(Snapshot(b), Snapshot(m), Snapshot(t), EstacionMeteoTests.Catalog, MechanicsLibraryTests.Commercials());
        Assert.Equal("U2", merge.Snapshot!.Assembly.Mechanics.Parts[0].Device);
        Assert.Equal("U2", merge.Snapshot.Assembly.Mechanics.Loads[0].BodyReference);
        Assert.Equal("U2", merge.Snapshot.Assembly.Mechanics.MotionStudies[0].Motors[0].Sensor);
    }

    [Fact]
    public void Mechanical_reference_to_deleted_component_blocks_acceptance()
    {
        var b = Simple(); var m = Clone(b); var t = Clone(b);
        m.Circuit.Remove("U1");
        t.Mechanics.Parts.Add(new MechPart("P1", "Actuador", PartKind.Imported) { Device = "U1" });
        var merge = new ProjectMerge(Snapshot(b), Snapshot(m), Snapshot(t), EstacionMeteoTests.Catalog, MechanicsLibraryTests.Commercials());
        Assert.False(merge.CanAccept);
        Assert.Contains(merge.Problems, p => p.Id.StartsWith("referencia:", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Insertions_keep_each_branch_internal_order(bool concurrent)
    {
        var b = JsonNode.Parse("""[{"id":"F1","value":0}]""");
        var m = JsonNode.Parse("""[{"id":"F1","value":0},{"id":"F3","createdAt":"2026-03-01"},{"id":"F2","createdAt":"2026-02-01"}]""");
        var t = JsonNode.Parse(concurrent
            ? """[{"id":"F1","value":1},{"id":"F5","createdAt":"2026-01-01"},{"id":"F4","createdAt":"2025-01-01"}]"""
            : """[{"id":"F1","value":1}]""");
        var merge = Merge.Json(b, m, t, "cad/features");
        var ids = ((JsonArray)merge.Value!).Select(n => n!["id"]!.GetValue<string>()).ToList();
        Assert.True(ids.IndexOf("F3") < ids.IndexOf("F2"));
        if (concurrent) Assert.True(ids.IndexOf("F5") < ids.IndexOf("F4"));
        Assert.True(merge.CanAccept);
    }
}
