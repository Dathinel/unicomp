// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Rodaje.Core.Serialization;
using Rodaje.Core.Model;
using Rodaje.Core.Timing;
using Unicomp.Core.Animation;
using System.Text.Json;

namespace Unicomp.Core.Tests.Animation;

public class AnimationRodajeTests
{
    [Fact]
    public void Rodaje_opens_shots_titles_and_markers_with_relative_media()
    {
        var model = new AnimationModel
        {
            Range = new(0, 2 * Time.TicksPerSecond),
            Cameras = [new() { Id = "a" }, new() { Id = "b" }],
            Markers = [new(0, "Paso 1: coloca R1", "a"), new(Time.TicksPerSecond, "Paso 2: conecta", "b")],
            Generated = [new() { Id = "guia", Kind = GeneratedKind.Assembly, Params = new() { ["markers"] = "0\n705600000" } }],
        };
        var plan = new AnimationRenderPlan(model, 1920, 1080);
        string json = ProjectSerializer.Serialize(AnimationRodaje.Create(model, plan, "Estación"));
        using var schema = JsonDocument.Parse(File.ReadAllText(Path.Combine(StudentTestSupport.Root, "externo", "rodaje", "schema", "rodaje-proyecto.v13.schema.json")));
        using var document = JsonDocument.Parse(json);
        Assert.True(MatchesSchema(document.RootElement, schema.RootElement, schema.RootElement), "El proyecto no cumple el esquema publicado v13.");
        var project = ProjectSerializer.Deserialize(json);
        Assert.Empty(ModelValidator.Validate(project));
        Assert.Equal(2, project.Media.Count);
        Assert.All(project.Media, m => { Assert.StartsWith("video/plano_", m.Path, StringComparison.Ordinal); Assert.False(Path.IsPathRooted(m.Path)); });
        var sequence = Assert.Single(project.Sequences);
        Assert.Equal(1920, sequence.Width);
        Assert.Equal(1080, sequence.Height);
        Assert.Equal(Rational.Fps30, sequence.FrameRate);
        Assert.Equal(2, sequence.Markers.Count);
        Assert.Equal(2, sequence.VideoTracks.Count);
        var titles = sequence.VideoTracks.Single(t => t.Name == "Rótulos").Clips;
        Assert.Equal("Paso 1: coloca R1", titles[0].Generator!.Text);
        Assert.Equal(Time.TicksPerSecond, titles[0].SourceOut.Ticks);
        Assert.Equal(Time.TicksPerSecond, titles[1].Start.Ticks);
    }

    [Fact]
    public void Explode_paths_follow_the_edited_location_keys()
    {
        var model = new AnimationModel
        {
            Generated = [new() { Kind = GeneratedKind.Explode, Params = new() { ["targets"] = "pieza" } }],
            Actions = [new() { Target = "pieza", Channels = [new() { Property = AnimProperties.Location, Index = 0,
                Keys = [new(0, 0), new(Time.TicksPerSecond, 100), new(2 * Time.TicksPerSecond, 50)] }] }],
        };
        var trail = Assert.Single(AnimationTrails.Build(model));
        Assert.Equal("pieza", trail.Target);
        Assert.Contains(trail.Points, p => Math.Abs(p.X - 0.1f) < 1e-6f);
        Assert.Equal(0.05f, trail.Points[^1].X, 5);
        Assert.Empty(AnimationTrails.Build(new AnimationModel()));
    }

    private static bool MatchesSchema(JsonElement value, JsonElement schema, JsonElement root)
    {
        if (schema.ValueKind == JsonValueKind.True) return true;
        if (schema.ValueKind == JsonValueKind.False) return false;
        if (schema.TryGetProperty("$ref", out var reference))
        {
            var target = root;
            foreach (string part in reference.GetString()![2..].Split('/'))
                target = target.GetProperty(part.Replace("~1", "/", StringComparison.Ordinal).Replace("~0", "~", StringComparison.Ordinal));
            return MatchesSchema(value, target, root);
        }
        if (schema.TryGetProperty("anyOf", out var alternatives) && !alternatives.EnumerateArray().Any(s => MatchesSchema(value, s, root))) return false;
        if (schema.TryGetProperty("const", out var constant) && !JsonElement.DeepEquals(value, constant)) return false;
        if (schema.TryGetProperty("enum", out var choices) && !choices.EnumerateArray().Any(c => JsonElement.DeepEquals(value, c))) return false;
        if (schema.TryGetProperty("type", out var type))
        {
            bool IsType(string? name) => name switch
            {
                "object" => value.ValueKind == JsonValueKind.Object,
                "array" => value.ValueKind == JsonValueKind.Array,
                "string" => value.ValueKind == JsonValueKind.String,
                "number" => value.ValueKind == JsonValueKind.Number,
                "integer" => value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out _),
                "boolean" => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
                "null" => value.ValueKind == JsonValueKind.Null,
                _ => throw new InvalidDataException("Tipo de esquema no comprobado: " + name),
            };
            if (!(type.ValueKind == JsonValueKind.Array ? type.EnumerateArray().Any(t => IsType(t.GetString())) : IsType(type.GetString()))) return false;
        }
        if (value.ValueKind == JsonValueKind.Number)
        {
            if (schema.TryGetProperty("minimum", out var min) && value.GetDouble() < min.GetDouble()) return false;
            if (schema.TryGetProperty("maximum", out var max) && value.GetDouble() > max.GetDouble()) return false;
        }
        if (value.ValueKind == JsonValueKind.Array && schema.TryGetProperty("items", out var items))
            return value.EnumerateArray().All(v => MatchesSchema(v, items, root));
        if (value.ValueKind != JsonValueKind.Object) return true;
        if (schema.TryGetProperty("required", out var required) && required.EnumerateArray().Any(r => !value.TryGetProperty(r.GetString()!, out _))) return false;
        foreach (var property in value.EnumerateObject())
        {
            if (schema.TryGetProperty("properties", out var properties) && properties.TryGetProperty(property.Name, out var child))
            { if (!MatchesSchema(property.Value, child, root)) return false; }
            else if (schema.TryGetProperty("additionalProperties", out var extra) && !MatchesSchema(property.Value, extra, root)) return false;
        }
        return true;
    }
}
