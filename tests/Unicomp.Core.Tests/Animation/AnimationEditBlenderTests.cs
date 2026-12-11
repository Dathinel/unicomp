// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text.Json;
using Rodaje.Core.Timing;
using Unicomp.Core.Animation;

namespace Unicomp.Core.Tests.Animation;

/// <summary>
/// Las ediciones de claves contra Blender 5.1 (ronda A1): Datos\blender-edicion.json lo escribe build\blender-edicion.py con
/// <c>keyframe_points.insert</c>, <c>remove</c> y la transformación de claves; cada caso trae las claves que dejó y su F-curve en 200 instantes.
/// La misma secuencia con <see cref="AnimationEdit"/> debe dejar las mismas claves (tiempo, valor, interpolación) y la misma curva.
/// </summary>
public class AnimationEditBlenderTests
{
    private const string Target = "obj";
    private static readonly long PerFrame = Time.TicksPerSecond / 24;

    private static long T(double frame) => (long)(frame * PerFrame);

    private static void Insert(AnimationModel m, double frame, double value) => AnimationEdit.InsertKey(m, Target, AnimProperties.Location, 0, T(frame), value);

    private static KeyRef Key(double frame) => new(Target, AnimProperties.Location, 0, T(frame));

    private static void Inserts(AnimationModel m, params (double Frame, double Value)[] keys)
    {
        foreach (var (frame, value) in keys) Insert(m, frame, value);
    }

    private static void AllTo(AnimationModel m, KeyInterpolation interp) =>
        AnimationEdit.SetInterpolation(m, AnimationEdit.Keys(m), interp);

    private static readonly Dictionary<string, Action<AnimationModel>> Scenarios = new()
    {
        ["insertar-en-orden"] = m => Inserts(m, (0, 0), (10, 2), (20, -1), (30, 1.5)),
        ["insertar-desordenado"] = m => Inserts(m, (20, -1), (0, 0), (30, 1.5), (10, 2)),
        ["insertar-en-medio"] = m => Inserts(m, (0, 0), (10, 2), (20, -1), (15, 3)),
        ["insertar-tras-lineal"] = m => { Inserts(m, (0, 0), (10, 2), (20, -1)); AllTo(m, KeyInterpolation.Linear); Inserts(m, (5, 1), (30, 0.5)); },
        ["insertar-tras-constante"] = m => { Inserts(m, (0, 0), (10, 2), (20, -1)); AllTo(m, KeyInterpolation.Constant); Inserts(m, (14, 1)); },
        ["insertar-segunda-tras-lineal"] = m => { Inserts(m, (0, 0)); AllTo(m, KeyInterpolation.Linear); Inserts(m, (10, 2), (20, -1)); },
        ["insertar-antes-de-lineal"] = m => { Inserts(m, (10, 0), (20, 2), (30, -1)); AllTo(m, KeyInterpolation.Linear); Inserts(m, (0, 3)); },
        ["reemplazar"] = m => { Inserts(m, (0, 0), (10, 2), (20, -1), (30, 1)); Insert(m, 10, -2); },
        ["borrar-medio"] = m => { Inserts(m, (0, 0), (5, 2), (10, -1), (15, 1.5), (20, 0)); AnimationEdit.DeleteKey(m, Key(10)); },
        ["borrar-primera"] = m => { Inserts(m, (0, 0), (5, 2), (10, -1), (15, 1.5)); AnimationEdit.DeleteKey(m, Key(0)); },
        ["mover"] = m => { Inserts(m, (0, 0), (6, 2), (12, -1), (18, 1.5), (24, 0)); AnimationEdit.MoveKeys(m, [Key(12)], 3 * PerFrame); },
        ["mover-cruzando-otra"] = m => { Inserts(m, (0, 0), (6, 2), (12, -1), (18, 1.5), (24, 0)); AnimationEdit.MoveKeys(m, [Key(6)], 8 * PerFrame); },
        ["escalar-tiempo"] = m => { Inserts(m, (0, 0), (6, 2), (12, -1), (18, 1.5)); AnimationEdit.ScaleKeys(m, AnimationEdit.Keys(m).ToList(), 0, 2); },
        ["escalar-tiempo-pivote"] = m => { Inserts(m, (4, 0), (8, 2), (14, -1), (18, 1.5)); AnimationEdit.ScaleKeys(m, AnimationEdit.Keys(m).ToList(), T(8), 0.5); },
        ["cambiar-interpolacion"] = m =>
        {
            Inserts(m, (0, 0), (10, 2), (20, -1), (30, 1));
            AnimationEdit.SetInterpolation(m, [Key(10)], KeyInterpolation.Linear);
            AnimationEdit.SetInterpolation(m, [Key(20)], KeyInterpolation.Constant);
        },
    };

    private static JsonDocument Reference() => JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Datos", "blender-edicion.json")));

    public static TheoryData<string> Cases()
    {
        var data = new TheoryData<string>();
        foreach (var c in Reference().RootElement.GetProperty("cases").EnumerateArray()) data.Add(c.GetProperty("name").GetString()!);
        return data;
    }

    [Fact]
    public void Every_reference_case_from_Blender_has_its_scenario_and_there_are_15()
    {
        var names = Reference().RootElement.GetProperty("cases").EnumerateArray().Select(c => c.GetProperty("name").GetString()!).ToList();
        Assert.Equal(15, names.Count);
        Assert.Equal(names.Order(), Scenarios.Keys.Order());
        Assert.StartsWith("5.", Reference().RootElement.GetProperty("blender").GetString());
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void The_edited_curve_has_Blenders_keys_and_values_in_200_instants(string name)
    {
        var c = Reference().RootElement.GetProperty("cases").EnumerateArray().Single(x => x.GetProperty("name").GetString() == name);
        var model = new AnimationModel { FrameRate = Rational.Fps24 };
        Scenarios[name](model);
        var channel = AnimationEdit.Channel(model, Target, AnimProperties.Location, 0)!;

        var expected = c.GetProperty("keys").EnumerateArray().ToList();
        Assert.Equal(expected.Count, channel.Keys.Count);
        for (int i = 0; i < expected.Count; i++)
        {
            Assert.Equal(T(expected[i].GetProperty("frame").GetDouble()), channel.Keys[i].Time);
            Assert.Equal(expected[i].GetProperty("value").GetDouble(), channel.Keys[i].Value, 1e-6);
            Assert.Equal(expected[i].GetProperty("interp").GetString() switch { "CONSTANT" => KeyInterpolation.Constant, "LINEAR" => KeyInterpolation.Linear, _ => KeyInterpolation.Bezier }, channel.Keys[i].Interp);
            Assert.Equal(HandleType.AutoClamped, channel.Keys[i].HandleTypeL);
        }

        var prepared = FCurveEvaluator.Prepare(channel, Rational.Fps24);
        var frames = c.GetProperty("frames").EnumerateArray().Select(f => f.GetDouble()).ToList();
        var values = c.GetProperty("values").EnumerateArray().Select(v => v.GetDouble()).ToList();
        Assert.Equal(200, values.Count);
        for (int i = 0; i < frames.Count; i++)
            Assert.True(Math.Abs(prepared.Evaluate((long)Math.Round(frames[i] * PerFrame)) - values[i]) < 1e-5, $"{name}, cuadro {frames[i]}: {prepared.Evaluate((long)Math.Round(frames[i] * PerFrame))} contra {values[i]} de Blender.");
    }
}
