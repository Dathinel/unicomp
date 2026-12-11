// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text.Json;
using Rodaje.Core.Model;
using Rodaje.Core.Timing;
using Unicomp.Core.Animation;

namespace Unicomp.Core.Tests.Animation;

/// <summary>
/// El evaluador contra Blender 5.1 (ronda A0): Datos\blender-fcurves.json lo escribe build\blender-fcurves.py con
/// <c>blender -b --python</c> (18 curvas: constante, lineal, Bézier con los cinco manejadores y sus mezclas, manejadores que se
/// cruzan, tramos desiguales, extrapolación constante, lineal y en ciclo), cada una en 200 instantes.
/// </summary>
public class FCurveBlenderTests
{
    private static readonly Rational Rate = Rational.Fps24;
    private static readonly double PerFrame = (double)Time.TicksPerSecond / 24;

    public static TheoryData<string> Cases()
    {
        var data = new TheoryData<string>();
        foreach (var c in Reference().RootElement.GetProperty("cases").EnumerateArray()) data.Add(c.GetProperty("name").GetString()!);
        return data;
    }

    private static JsonDocument Reference() => JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Datos", "blender-fcurves.json")));

    private static (AnimChannel Channel, JsonElement Case) Load(string name)
    {
        var doc = Reference();
        var c = doc.RootElement.GetProperty("cases").EnumerateArray().Single(x => x.GetProperty("name").GetString() == name).Clone();
        var channel = new AnimChannel
        {
            Property = AnimProperties.Location,
            Extrapolation = Enum.Parse<Extrapolation>(c.GetProperty("extrapolation").GetString()!),
        };
        foreach (var k in c.GetProperty("keys").EnumerateArray())
        {
            double frame = k.GetProperty("frame").GetDouble(), value = k.GetProperty("value").GetDouble();
            Handle Given(string side) => k.GetProperty(side).ValueKind == JsonValueKind.Array
                ? new Handle(k.GetProperty(side)[0].GetDouble() * PerFrame, k.GetProperty(side)[1].GetDouble())
                : new Handle(frame * PerFrame, value);
            channel.Keys.Add(new AnimKey((long)(frame * PerFrame), value, Interp(k.GetProperty("interp").GetString()!))
            {
                HandleTypeL = Type(k.GetProperty("left").GetString()!),
                HandleTypeR = Type(k.GetProperty("right").GetString()!),
                HandleL = Given("handleLeft"),
                HandleR = Given("handleRight"),
            });
        }
        return (channel, c);
    }

    private static KeyInterpolation Interp(string blender) => blender switch
    {
        "CONSTANT" => KeyInterpolation.Constant,
        "LINEAR" => KeyInterpolation.Linear,
        _ => KeyInterpolation.Bezier,
    };

    private static HandleType Type(string blender) => blender switch
    {
        "AUTO_CLAMPED" => HandleType.AutoClamped,
        "AUTO" => HandleType.Auto,
        "VECTOR" => HandleType.Vector,
        "ALIGNED" => HandleType.Aligned,
        _ => HandleType.Free,
    };

    [Fact]
    public void The_reference_comes_from_Blender_with_200_instants_per_curve()
    {
        var root = Reference().RootElement;
        Assert.StartsWith("5.", root.GetProperty("blender").GetString(), StringComparison.Ordinal);
        Assert.Equal(18, root.GetProperty("cases").GetArrayLength());
        Assert.All(root.GetProperty("cases").EnumerateArray(), c => Assert.Equal(200, c.GetProperty("values").GetArrayLength()));
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Matches_Blender_at_200_instants_within_1e_6(string name)
    {
        var (channel, c) = Load(name);
        var prepared = FCurveEvaluator.Prepare(channel, Rate);
        var frames = c.GetProperty("frames").EnumerateArray().Select(f => f.GetDouble()).ToList();
        var values = c.GetProperty("values").EnumerateArray().Select(v => v.GetDouble()).ToList();
        double worst = 0;
        for (int i = 0; i < frames.Count; i++)
        {
            // En cuadros y en ticks (a 24 fps, un cuarto de cuadro son 7 350 000 ticks exactos).
            worst = Math.Max(worst, Math.Abs(prepared.EvaluateFrame(frames[i]) - values[i]));
            worst = Math.Max(worst, Math.Abs(prepared.Evaluate((long)(frames[i] * PerFrame)) - values[i]));
        }
        Assert.True(worst < 1e-6, $"{name}: error máximo {worst:E2}");
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Recalculated_handles_are_Blenders(string name)
    {
        var (channel, c) = Load(name);
        FCurveEvaluator.RecalculateHandles(channel, Rate);
        var keys = c.GetProperty("keys").EnumerateArray().ToList();
        if (keys.Count < 2) return;
        for (int i = 0; i < keys.Count; i++)
        {
            var bl = keys[i].GetProperty("blenderLeft");
            var br = keys[i].GetProperty("blenderRight");
            // Blender calcula en float: 1e-5 en cuadros y en valor.
            Assert.Equal(bl[0].GetDouble(), channel.Keys[i].HandleL.Time / PerFrame, 1e-5);
            Assert.Equal(bl[1].GetDouble(), channel.Keys[i].HandleL.Value, 1e-5);
            Assert.Equal(br[0].GetDouble(), channel.Keys[i].HandleR.Time / PerFrame, 1e-5);
            Assert.Equal(br[1].GetDouble(), channel.Keys[i].HandleR.Value, 1e-5);
        }
    }
}
