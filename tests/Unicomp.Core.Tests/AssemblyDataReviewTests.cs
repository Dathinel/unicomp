// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text.Json;
using Unicomp.Core.Cad;
using Unicomp.Core.Meshes;
using Unicomp.Core.Serialization;

namespace Unicomp.Core.Tests;

public sealed class AssemblyDataReviewTests
{
    [Theory]
    [InlineData("face")]
    [InlineData("modifier")]
    [InlineData("bevel")]
    [InlineData("operand")]
    [InlineData("operand-stack")]
    [InlineData("missing-operand")]
    public void Opening_rejects_invalid_detail_before_rendering(string fault)
    {
        var detail = MeshDetail.FromMesh(new EditMesh([new(0, 0, 0), new(1, 0, 0), new(0, 1, 0)], [[0, 1, 2]]));
        switch (fault)
        {
            case "face": detail.Faces = [null!]; break;
            case "modifier": detail.Modifiers.Add(null!); break;
            case "bevel": detail.Modifiers.Add(new(MeshModifierKind.Bevel, .2f)); break;
            case "missing-operand": detail.Modifiers.Add(new(MeshModifierKind.BooleanUnion)); break;
            case "operand": detail.Modifiers.Add(new(MeshModifierKind.BooleanUnion) { Operand = new() { Faces = [[99, 100, 101]] } }); break;
            case "operand-stack":
                var operand = detail.Copy();
                operand.Modifiers.Add(new(MeshModifierKind.Bevel, .2f));
                detail.Modifiers.Add(new(MeshModifierKind.BooleanUnion) { Operand = operand });
                break;
        }
        var assembly = new Assembly();
        assembly.Mechanics.PartDefinitions.Add(new PartDefinition { Detail = detail });
        var error = Assert.Throws<JsonException>(() => AssemblyJson.Read(AssemblyJson.Write(assembly)));
        Assert.IsType<InvalidDataException>(error.InnerException);
    }

    [Fact]
    public void Null_light_is_a_format_error()
    {
        Assert.Throws<InvalidDataException>(() => new SceneLighting { Lights = [null!] }.Validate());
        var root = System.Text.Json.Nodes.JsonNode.Parse(AssemblyJson.Write(new Assembly()))!.AsObject();
        root["lighting"] = System.Text.Json.Nodes.JsonNode.Parse("""{"lights":[null]}""");
        var error = Assert.Throws<JsonException>(() => AssemblyJson.Read(root.ToJsonString()));
        Assert.IsType<InvalidDataException>(error.InnerException);
    }

    [Fact]
    public void Invalid_surface_is_a_format_error()
    {
        var assembly = new Assembly();
        assembly.Mechanics.PartDefinitions.Add(new PartDefinition { Surface = new() { Roughness = -1 } });
        Assert.Throws<JsonException>(() => AssemblyJson.Read(AssemblyJson.Write(assembly)));
    }

    [Fact]
    public void Valid_modifier_stack_remains_editable_after_opening()
    {
        var detail = MeshDetail.FromMesh(EditMesh.Cube(2));
        detail.Modifiers.Add(new(MeshModifierKind.LinearArray, 3, 2));
        var assembly = new Assembly();
        assembly.Mechanics.PartDefinitions.Add(new PartDefinition { Detail = detail });
        var read = AssemblyJson.Read(AssemblyJson.Write(assembly)).Mechanics.PartDefinitions[0].Detail!;
        Assert.Single(read.Modifiers);
        Assert.Equal(12, read.Evaluate().Faces.Count);
    }
}
