// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text.Json.Nodes;
using Unicomp.Core.Collab;

namespace Unicomp.Core.Tests.Collab;

public sealed class MergeRoundsTests
{
    public static IEnumerable<object[]> Cases()
    {
        foreach (string domain in new[] { "circuit", "layout3D", "mechanics", "animation", "cad" })
            foreach (int scenario in Enumerable.Range(0, 6)) yield return [domain, scenario];
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Thirty_three_way_cases_preserve_independent_edits_and_report_collisions(string domain, int scenario)
    {
        var original = JsonNode.Parse("""{"items":[{"id":"one","value":1,"name":"A"},{"id":"two","value":2}]}""")!;
        var mine = original.DeepClone();
        var theirs = original.DeepClone();
        mine["items"]![0]!["value"] = 3;
        switch (scenario)
        {
            case 0: theirs["items"]![1]!["value"] = 4; break;
            case 1: theirs["items"]![0]!["name"] = "B"; break;
            case 2: theirs["items"]![0]!["value"] = 3; break;
            case 3: theirs["items"]![0]!["value"] = 4; break;
            case 4: ((JsonArray)theirs["items"]!).RemoveAt(0); break;
            case 5: ((JsonArray)theirs["items"]!).Add(JsonNode.Parse("""{"id":"three","value":5}""")); break;
        }
        var result = Merge.Json(original, mine, theirs, domain);
        Assert.Equal(scenario is 3 or 4 ? 1 : 0, result.Conflicts.Count);
        if (scenario is 3 or 4)
        {
            Assert.False(result.CanAccept);
            result.Resolve(result.Conflicts[0].Id, MergeChoice.Theirs);
            Assert.True(result.CanAccept);
        }
        else
        {
            Assert.Equal(3, result.Value!["items"]![0]!["value"]!.GetValue<int>());
            if (scenario == 0) Assert.Equal(4, result.Value["items"]![1]!["value"]!.GetValue<int>());
            if (scenario == 1) Assert.Equal("B", result.Value["items"]![0]!["name"]!.GetValue<string>());
            if (scenario == 5) Assert.Equal(3, ((JsonArray)result.Value["items"]!).Count);
        }
        Assert.Equal(1, original["items"]![0]!["value"]!.GetValue<int>());
    }

    [Fact]
    public void Code_merges_separate_lines_and_keeps_markers_out_of_json()
    {
        Assert.Equal("A\nb\nC\n", Merge.Code("a\nb\nc\n", "A\nb\nc\n", "a\nb\nC\n").Text);
        var conflict = Merge.Code("a\n", "b\n", "c\n");
        Assert.False(conflict.Clean);
        Assert.Contains("<<<<<<<", conflict.Text);
    }

    [Fact]
    public void Cad_insertions_in_same_gap_are_sorted_by_date_and_reported()
    {
        var b = JsonNode.Parse("""[{"id":"f1"}]""");
        var m = JsonNode.Parse("""[{"id":"f1"},{"id":"f3","createdAt":"2026-11-23T12:00:00Z"}]""");
        var t = JsonNode.Parse("""[{"id":"f1"},{"id":"f2","createdAt":"2026-11-23T11:00:00Z"}]""");
        var merged = Merge.Json(b, m, t, "cad/features");
        Assert.True(merged.CanAccept);
        Assert.NotEmpty(merged.Notices);
        Assert.Equal("f2", merged.Value![1]!["id"]!.GetValue<string>());
    }

    [Fact]
    public void Different_reorders_are_a_conflict_and_choices_preserve_edited_properties()
    {
        var b = JsonNode.Parse("""[{"id":"a","x":0},{"id":"b"},{"id":"c"}]""");
        var m = JsonNode.Parse("""[{"id":"b"},{"id":"a","x":1},{"id":"c"}]""");
        var t = JsonNode.Parse("""[{"id":"a","x":0},{"id":"c"},{"id":"b"}]""");
        var merged = Merge.Json(b, m, t, "cad/features");
        merged.Resolve(Assert.Single(merged.Conflicts).Id, MergeChoice.Theirs);
        Assert.Equal("a", merged.Value![0]!["id"]!.GetValue<string>());
        Assert.Equal(1, merged.Value[0]!["x"]!.GetValue<int>());
    }
}
