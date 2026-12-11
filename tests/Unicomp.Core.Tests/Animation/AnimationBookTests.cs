// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Rodaje.Core.Timing;
using Unicomp.Core.Animation;

namespace Unicomp.Core.Tests.Animation;

/// <summary>
/// Pruebas de libro del evaluador de animación (ronda A0): cada número esperado se calcula a mano —la fórmula va en
/// el comentario de al lado—, por un camino independiente de <see cref="FCurveBlenderTests"/>, que compara contra la
/// referencia que genera Blender. Los tramos que el evaluador calcula en float (lineal, constante, manejadores y
/// extrapolación) se comprueban a 1e-5; lo que va en double (las facilidades de Rodaje), a 1e-9.
/// </summary>
public class AnimationBookTests
{
    private static AnimChannel Channel(params AnimKey[] keys) => new() { Property = AnimProperties.Location, Keys = [.. keys] };

    // Un cuadro a num/den fps dura 705 600 000·den/num ticks; en las tasas comunes (incluidas las NTSC) sale entero.
    [Theory]
    [InlineData(24000, 1001, 29_429_400)]   // 705 600 000·1001/24 000 (23,976)
    [InlineData(24, 1, 29_400_000)]         // 705 600 000/24
    [InlineData(25, 1, 28_224_000)]         // 705 600 000/25
    [InlineData(30000, 1001, 23_543_520)]   // 705 600 000·1001/30 000 (29,97)
    [InlineData(30, 1, 23_520_000)]         // 705 600 000/30
    [InlineData(50, 1, 14_112_000)]         // 705 600 000/50
    [InlineData(60000, 1001, 11_771_760)]   // 705 600 000·1001/60 000 (59,94)
    [InlineData(60, 1, 11_760_000)]         // 705 600 000/60
    [InlineData(120, 1, 5_880_000)]         // 705 600 000/120
    public void Ticks_per_frame_are_exact_at_every_common_rate(long num, long den, long ticksPerFrame)
    {
        var model = new AnimationModel { FrameRate = new Rational(num, den) };
        Assert.Equal(ticksPerFrame, model.FrameTicks(1));
        Assert.Equal(1000 * ticksPerFrame, model.FrameTicks(1000));
        // El inicio del cuadro n es suyo y el tick anterior sigue en el cuadro n − 1.
        Assert.Equal(1, model.FrameAt(model.FrameTicks(1)));
        Assert.Equal(0, model.FrameAt(model.FrameTicks(1) - 1));
        Assert.Equal(999, model.FrameAt(model.FrameTicks(1000) - 1));
    }

    [Fact]
    public void Vector_handles_point_a_third_toward_each_neighbour()
    {
        // A 30 fps un cuadro son 23 520 000 ticks; claves en los cuadros 0, 30 y 90.
        static AnimKey Vector(long time, double value) => new(time, value) { HandleTypeL = HandleType.Vector, HandleTypeR = HandleType.Vector };
        var channel = Channel(Vector(0, 0), Vector(Time.TicksPerSecond, 3), Vector(3 * Time.TicksPerSecond, -3));
        FCurveEvaluator.RecalculateHandles(channel, Rational.Fps30);
        var mid = channel.Keys[1];
        // Izquierdo: (30 − (30 − 0)/3, 3 − (3 − 0)/3) = (cuadro 20, 2).
        Assert.Equal(470_400_000, mid.HandleL.Time, 1e-5);    // 20·23 520 000
        Assert.Equal(2, mid.HandleL.Value, 1e-5);
        // Derecho: (30 + (90 − 30)/3, 3 + (−3 − 3)/3) = (cuadro 50, 1).
        Assert.Equal(1_176_000_000, mid.HandleR.Time, 1e-5);  // 50·23 520 000
        Assert.Equal(1, mid.HandleR.Value, 1e-5);
        // En las puntas la vecina que falta se refleja: la de 0 s queda en los cuadros −10 y 10.
        Assert.Equal(-235_200_000, channel.Keys[0].HandleL.Time, 1e-5);   // (0 − (30 − 0)/3)·23 520 000
        Assert.Equal(-1, channel.Keys[0].HandleL.Value, 1e-5);            // 0 − (3 − 0)/3
        Assert.Equal(235_200_000, channel.Keys[0].HandleR.Time, 1e-5);    // (0 + (30 − 0)/3)·23 520 000
        Assert.Equal(1, channel.Keys[0].HandleR.Value, 1e-5);             // 0 + (3 − 0)/3
        // La de 3 s: izquierdo (90 − (90 − 30)/3, −3 − (−3 − 3)/3) = (70, −1), derecho (90 + 20, −3 − 2) = (110, −5).
        Assert.Equal(1_646_400_000, channel.Keys[2].HandleL.Time, 1e-5);  // 70·23 520 000
        Assert.Equal(-1, channel.Keys[2].HandleL.Value, 1e-5);
        Assert.Equal(2_587_200_000, channel.Keys[2].HandleR.Time, 1e-5);  // 110·23 520 000
        Assert.Equal(-5, channel.Keys[2].HandleR.Value, 1e-5);
    }

    [Fact]
    public void Linear_extrapolation_extends_the_first_and_last_slopes()
    {
        // Claves (0 s, 1) y (2 s, 5): la recta vale 1 + 2·t.
        var channel = Channel(new AnimKey(0, 1, KeyInterpolation.Linear), new AnimKey(2 * Time.TicksPerSecond, 5, KeyInterpolation.Linear));
        channel.Extrapolation = Extrapolation.Linear;
        var prepared = FCurveEvaluator.Prepare(channel, Rational.Fps30);
        Assert.Equal(-1, prepared.Evaluate(-Time.TicksPerSecond), 1e-5);  // 1 + 2·(−1)
        Assert.Equal(9, prepared.Evaluate(4 * Time.TicksPerSecond), 1e-5);    // 1 + 2·4
    }

    [Theory]
    [InlineData(2.5, 5.0)]      // 2,5 s ≡ 0,5 s dentro del ciclo de 2 s: subida de 0 a 10 en 1 s → 10·0,5
    [InlineData(3.25, 7.5)]     // 3,25 s ≡ 1,25 s: bajada de 10 a 0 en 1 s → 10·(1 − 0,25)
    [InlineData(-0.25, 2.5)]    // −0,25 s ≡ 1,75 s → 10·(1 − 0,75)
    public void Cyclic_extrapolation_wraps_the_time_into_the_key_range(double seconds, double expected)
    {
        // Claves lineales (0 s, 0), (1 s, 10) y (2 s, 0): el ciclo repite el tramo 0–2 s.
        var channel = Channel(
            new AnimKey(0, 0, KeyInterpolation.Linear),
            new AnimKey(Time.TicksPerSecond, 10, KeyInterpolation.Linear),
            new AnimKey(2 * Time.TicksPerSecond, 0, KeyInterpolation.Linear));
        channel.Extrapolation = Extrapolation.Cycle;
        var prepared = FCurveEvaluator.Prepare(channel, Rational.Fps30);
        Assert.Equal(expected, prepared.Evaluate((long)(seconds * Time.TicksPerSecond)), 1e-5);
    }

    [Fact]
    public void Constant_interpolation_holds_until_the_next_key()
    {
        var channel = Channel(new AnimKey(0, 2, KeyInterpolation.Constant), new AnimKey(Time.TicksPerSecond, 7));
        var prepared = FCurveEvaluator.Prepare(channel, Rational.Fps30);
        // En 0,999 s (cuadro 29,97 a 30 fps) sigue mandando la clave constante de 0 s.
        Assert.Equal(2, prepared.Evaluate(999 * Time.TicksPerSecond / 1000), 1e-5);
        // En la segunda clave misma manda su valor.
        Assert.Equal(7, prepared.Evaluate(Time.TicksPerSecond), 1e-5);
    }

    // Las facilidades de Rodaje entre (0 s, 0) y (1 s, 1): con claves a 0 y 1 el valor es la facilidad de t.
    [Theory]
    [InlineData(KeyInterpolation.EaseIn, 0.25, 0.015625)]      // t³ = 0,25³
    [InlineData(KeyInterpolation.EaseIn, 0.5, 0.125)]          // 0,5³
    [InlineData(KeyInterpolation.EaseIn, 0.75, 0.421875)]      // 0,75³
    [InlineData(KeyInterpolation.EaseOut, 0.25, 0.578125)]     // 1 − (1 − t)³ = 1 − 0,75³
    [InlineData(KeyInterpolation.EaseOut, 0.5, 0.875)]         // 1 − 0,5³
    [InlineData(KeyInterpolation.EaseOut, 0.75, 0.984375)]     // 1 − 0,25³
    [InlineData(KeyInterpolation.EaseInOut, 0.25, 0.0625)]     // 4t³ = 4·0,25³ (t < 0,5)
    [InlineData(KeyInterpolation.EaseInOut, 0.5, 0.5)]         // 1 − (−2·0,5 + 2)³/2 = 1 − 1/2
    [InlineData(KeyInterpolation.EaseInOut, 0.75, 0.9375)]     // 1 − (−2·0,75 + 2)³/2 = 1 − 0,5³/2
    [InlineData(KeyInterpolation.Bounce, 0.25, 0.47265625)]    // t < 1/2,75: 7,5625·0,25²
    [InlineData(KeyInterpolation.Bounce, 0.5, 0.765625)]       // 7,5625·(0,5 − 1,5/2,75)² + 0,75 = 7,5625/22² + 0,75 = 0,015625 + 0,75
    [InlineData(KeyInterpolation.Bounce, 0.75, 0.97265625)]    // 7,5625·(0,75 − 2,25/2,75)² + 0,9375 = 7,5625·(3/44)² + 0,9375 = 0,03515625 + 0,9375
    public void Rodaje_eases_follow_their_formulas(KeyInterpolation interp, double t, double expected)
    {
        var channel = Channel(new AnimKey(0, 0, interp), new AnimKey(Time.TicksPerSecond, 1));
        var prepared = FCurveEvaluator.Prepare(channel, Rational.Fps30);
        Assert.Equal(expected, prepared.Evaluate((long)(t * Time.TicksPerSecond)), 1e-9);
    }

    [Fact]
    public void A_quarter_turn_around_Z_passes_through_30_degrees_at_a_third_of_the_way()
    {
        // De la identidad a 90° alrededor de Z (w = z = cos 45° = √2/2), lineal en 1 s.
        var action = new AnimAction { Id = "a", Target = "u" };
        double[] from = [1, 0, 0, 0], to = [0.7071067811865476, 0, 0, 0.7071067811865476];
        for (int i = 0; i < 4; i++)
            action.Channels.Add(new AnimChannel { Property = AnimProperties.Rotation, Index = i, Keys = [new AnimKey(0, from[i], KeyInterpolation.Linear), new AnimKey(Time.TicksPerSecond, to[i], KeyInterpolation.Linear)] });
        var v = new AnimationSampler(new AnimationModel { Actions = { action } }).Sample(Time.TicksPerSecond / 3)[0].Value;
        // A 1/3 s el slerp recorre 30°: w = cos 15° = (√6 + √2)/4, z = sen 15° = (√6 − √2)/4.
        Assert.Equal(0.9659258262890683, v[0], 1e-6);
        Assert.Equal(0, v[1], 1e-6);
        Assert.Equal(0, v[2], 1e-6);
        Assert.Equal(0.25881904510252074, v[3], 1e-6);
    }
}
