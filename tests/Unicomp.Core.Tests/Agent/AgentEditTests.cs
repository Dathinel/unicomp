// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Layout3D;
using Unicomp.Core.Nets;

namespace Unicomp.Core.Tests.Agent;

public class AgentEditTests
{
    [Fact]
    public void Project_setInfo_is_one_undo_step()
    {
        using var f = new AgentFixture();
        string before = f.Fingerprint();
        Assert.Equal("ok", AgentFixture.Code(f.Send("project.setInfo", """{"name":"LED","student":"Daniel","subject":"Física","notes":"Prueba","date":"2026-12-09"}""")));
        Assert.Equal("LED", f.Session.Views.Circuit.Name);
        Assert.Equal("Daniel", f.Session.Views.Assembly.Student);
        Assert.Equal("Física", f.Session.Views.Assembly.Subject);
        Assert.Equal("Prueba", f.Session.Views.Assembly.Notes);
        Assert.Equal("2026-12-09", f.Session.Views.Assembly.ReportDate);
        f.Send("edit.undo");
        Assert.Equal(before, f.Fingerprint());
    }

    [Fact]
    public void Board_add_and_remove_use_the_core_and_require_confirmation()
    {
        using var f = new AgentFixture();
        int index = f.Send("board.add", """{"kind":"400","splitRails":true}""").GetProperty("result").GetProperty("index").GetInt32();
        Assert.Equal(BreadboardKind.Points400, f.Session.Views.Layout.Boards[index].Kind);
        Assert.True(f.Session.Views.Layout.Boards[index].SplitRails);
        string args = $$"""{"index":{{index}}}""";
        Assert.Equal("confirmation_required", AgentFixture.Code(f.Send("board.remove", args)));
        Assert.Equal(2, f.Session.Views.Layout.Boards.Count);
        Assert.Equal("ok", AgentFixture.Code(f.Send("board.remove", args, ",\"confirm\":true")));
        Assert.Single(f.Session.Views.Layout.Boards);
    }

    [Fact]
    public void Component_place_moves_to_a_hole_and_to_free_space()
    {
        using var f = new AgentFixture();
        f.Send("component.add", """{"definition":"Resistencia_330","reference":"R1","hole":"e10"}""");
        Assert.Equal("ok", AgentFixture.Code(f.Send("component.place", """{"reference":"R1","hole":"e20","rotation":90}""")));
        Assert.Equal(new Hole("e", 20), f.Session.Views.Layout.PlacementOf("R1")!.Anchor);
        Assert.Equal("ok", AgentFixture.Code(f.Send("component.place", """{"reference":"R1","free":[0.2,0.1,0.3]}""")));
        Assert.Null(f.Session.Views.Layout.PlacementOf("R1")!.Anchor);
        Assert.Equal(0.2f, f.Session.Views.Layout.PlacementOf("R1")!.Position.X);
    }

    [Fact]
    public void Component_set_groups_properties_and_validates_reference()
    {
        using var f = new AgentFixture();
        f.Send("component.add", """{"definition":"Resistencia_330","reference":"R1","free":[0.2,0,0]}""");
        string before = f.Fingerprint();
        Assert.Equal("ok", AgentFixture.Code(f.Send("component.set", """{"reference":"R1","value":331,"newReference":"RT1","notes":"medida","closed":true,"position":0.3,"stimulus":20,"legSpan":5}""")));
        var component = f.Session.Views.Circuit.Component("RT1");
        Assert.Equal(331, component.Value);
        Assert.Equal("medida", component.Notes);
        Assert.True(component.Closed);
        Assert.Equal(0.3, component.Position);
        Assert.Equal(20, component.Stimulus);
        Assert.Equal(5, component.LegSpan);
        f.Send("edit.undo");
        Assert.Equal(before, f.Fingerprint());
        Assert.Equal("bad_args", AgentFixture.Code(f.Send("component.set", """{"reference":"R1","newReference":"R.2"}""")));
    }

    [Theory]
    [InlineData("firmware")]
    [InlineData("fqbn")]
    [InlineData("signal")]
    public void Component_set_rejects_fields_outside_version_one(string field)
    {
        using var f = new AgentFixture();
        Assert.Equal("bad_args", AgentFixture.Code(f.Send("component.set", $$"""{"reference":"R1","{{field}}":"x"}""")));
    }

    [Fact]
    public void Component_replace_preserves_the_reference()
    {
        using var f = new AgentFixture();
        f.Send("component.add", """{"definition":"Resistencia_330","reference":"R1","free":[0.2,0,0]}""");
        string id = f.Session.Views.Catalog.Compatible(f.Session.Views.Catalog.Get("Resistencia_330")).First(d => d.Id != "Resistencia_330").Id;
        Assert.Equal("ok", AgentFixture.Code(f.Send("component.replace", $$"""{"reference":"R1","definition":"{{id}}"}""")));
        Assert.Equal(id, f.Session.Views.Circuit.Component("R1").DefinitionId);
    }

    [Fact]
    public void Wire_set_and_remove_edit_the_layout_with_confirmation()
    {
        using var f = new AgentFixture();
        string id = f.Send("wire.connect", """{"a":"c10","b":"j20","shape":"straight"}""").GetProperty("result").GetProperty("id").GetString()!;
        Assert.Equal(WireShape.Straight, Assert.Single(f.Session.Views.Layout.Wires).Shape);
        string before = f.Fingerprint();
        Assert.Equal("ok", AgentFixture.Code(f.Send("wire.set", $$"""{"id":"{{id}}","color":"red","shape":"bridge"}""")));
        Assert.Equal("red", Assert.Single(f.Session.Views.Layout.Wires).Color);
        Assert.Equal(WireShape.Bridge, Assert.Single(f.Session.Views.Layout.Wires).Shape);
        f.Send("edit.undo");
        Assert.Equal(before, f.Fingerprint());
        string args = $$"""{"id":"{{id}}"}""";
        Assert.Equal("confirmation_required", AgentFixture.Code(f.Send("wire.remove", args)));
        Assert.Equal("ok", AgentFixture.Code(f.Send("wire.remove", args, ",\"confirm\":true")));
        Assert.Empty(f.Session.Views.Layout.Wires);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Schematic_arrange_populates_symbols(bool all)
    {
        using var f = new AgentFixture();
        f.Send("component.add", """{"definition":"Resistencia_330","reference":"R1"}""");
        Assert.Equal("ok", AgentFixture.Code(f.Send("schematic.arrange", all ? "{\"all\":true}" : "{}")));
        Assert.Contains(f.Session.Views.Schematic.Symbols, s => s.Reference == "R1");
    }
}
