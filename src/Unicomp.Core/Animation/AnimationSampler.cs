// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Numerics;
using Rodaje.Core.Model;

namespace Unicomp.Core.Animation;

/// <summary>Lo que vale una propiedad de un objeto en un instante: un escalar o un vector (posición, cuaternión w, x, y, z).</summary>
public sealed record AnimatedValue(string Target, string Property, double[] Value);

/// <summary>
/// Evalúa la animación entera en un instante. Prepara cada canal una vez (los manejadores) y luego cada cuadro solo evalúa.
/// La rotación en cuaternión va con slerp por el camino corto cuando sus cuatro canales tienen las claves en los mismos
/// instantes; si no (un archivo editado a mano), canal a canal y normalizada, como Blender.
/// </summary>
public sealed class AnimationSampler
{
    private readonly List<Group> _groups = [];

    public AnimationSampler(AnimationModel animation)
    {
        ArgumentNullException.ThrowIfNull(animation);
        foreach (var action in animation.Actions)
        {
            foreach (var byProperty in action.Channels.GroupBy(c => c.Property, StringComparer.Ordinal))
            {
                var channels = byProperty.ToList();
                int size = channels.Max(c => c.Index) + 1;
                var prepared = new FCurveEvaluator.PreparedChannel?[size];
                var source = new AnimChannel?[size];
                bool constant = byProperty.Key == AnimProperties.Visible;
                foreach (var c in channels)
                {
                    if (c.Index < 0) continue;
                    prepared[c.Index] = FCurveEvaluator.Prepare(c, animation.FrameRate, constant);
                    source[c.Index] = c;
                }
                _groups.Add(new Group(action.Target, byProperty.Key, prepared, source));
            }
        }
    }

    /// <summary>Los valores animados en el tick dado.</summary>
    public IReadOnlyList<AnimatedValue> Sample(long ticks)
    {
        var result = new List<AnimatedValue>(_groups.Count);
        foreach (var g in _groups) result.Add(new AnimatedValue(g.Target, g.Property, g.Evaluate(ticks)));
        return result;
    }

    private sealed record Group(string Target, string Property, FCurveEvaluator.PreparedChannel?[] Channels, AnimChannel?[] Source)
    {
        public double[] Evaluate(long ticks)
        {
            if (Property == AnimProperties.Rotation && Channels.Length == 4) return Rotation(ticks);
            var value = new double[Channels.Length];
            for (int i = 0; i < value.Length; i++) value[i] = Channels[i]?.Evaluate(ticks) ?? 0;
            return value;
        }

        private double[] Rotation(long ticks)
        {
            if (SharedKeys() is { } keys) return Slerp(keys, ticks);
            double[] q = [Channels[0]?.Evaluate(ticks) ?? 1, Channels[1]?.Evaluate(ticks) ?? 0, Channels[2]?.Evaluate(ticks) ?? 0, Channels[3]?.Evaluate(ticks) ?? 0];
            double norm = Math.Sqrt(q[0] * q[0] + q[1] * q[1] + q[2] * q[2] + q[3] * q[3]);
            return norm == 0 ? [1, 0, 0, 0] : [q[0] / norm, q[1] / norm, q[2] / norm, q[3] / norm];
        }

        /// <summary>Las claves de w si los cuatro canales las tienen en los mismos ticks.</summary>
        private List<AnimKey>? SharedKeys()
        {
            if (Source.Any(s => s is null)) return null;
            var w = Source[0]!.Keys;
            if (w.Count == 0) return null;
            for (int c = 1; c < 4; c++)
            {
                var other = Source[c]!.Keys;
                if (other.Count != w.Count) return null;
                for (int i = 0; i < w.Count; i++) if (other[i].Time != w[i].Time) return null;
            }
            return w;
        }

        private double[] Slerp(List<AnimKey> keys, long ticks)
        {
            Quaternion At(int i)
            {
                var q = new Quaternion((float)Source[1]!.Keys[i].Value, (float)Source[2]!.Keys[i].Value, (float)Source[3]!.Keys[i].Value, (float)Source[0]!.Keys[i].Value);
                // Una clave (0, 0, 0, 0) escrita a mano no tiene dirección: sin giro, como el camino canal a canal, en vez de NaN.
                return q.LengthSquared() == 0 ? Quaternion.Identity : Quaternion.Normalize(q);
            }
            var extrapolation = Source[0]!.Extrapolation;
            long first = keys[0].Time, last = keys[^1].Time;
            if (extrapolation == Extrapolation.Cycle && last > first && (ticks < first || ticks > last))
            {
                long period = last - first;
                ticks = first + ((ticks - first) % period + period) % period;
            }
            Quaternion q;
            if (ticks <= first) q = At(0);
            else if (ticks >= last) q = At(keys.Count - 1);
            else
            {
                int right = keys.FindIndex(k => k.Time > ticks);
                var a = keys[right - 1];
                double t = (double)(ticks - a.Time) / (keys[right].Time - a.Time);
                double s = a.Interp switch
                {
                    KeyInterpolation.Constant => 0,
                    KeyInterpolation.Linear => t,
                    // Con slerp no hay manejadores por componente: la Bézier usa su curva de tiempo (suave si no tiene).
                    KeyInterpolation.Bezier or KeyInterpolation.Ease => KeyframeMath.Ease(Interpolation.Bezier, a.Easing, t),
                    KeyInterpolation.EaseIn => KeyframeMath.Ease(Interpolation.EaseIn, null, t),
                    KeyInterpolation.EaseOut => KeyframeMath.Ease(Interpolation.EaseOut, null, t),
                    KeyInterpolation.EaseInOut => KeyframeMath.Ease(Interpolation.EaseInOut, null, t),
                    KeyInterpolation.Bounce => KeyframeMath.Ease(Interpolation.Bounce, null, t),
                    _ => KeyframeMath.Ease(Interpolation.Elastic, null, t),
                };
                q = SlerpShort(At(right - 1), At(right), s);
            }
            return [q.W, q.X, q.Y, q.Z];
        }

        /// <summary>Slerp por el camino corto en double; admite s fuera de 0–1 (elástico) sin recortarlo.</summary>
        internal static Quaternion SlerpShort(Quaternion a, Quaternion b, double s)
        {
            double dot = Quaternion.Dot(a, b);
            if (dot < 0)
            {
                b = -b;
                dot = -dot;
            }
            double wa, wb;
            if (dot > 0.9995)
            {
                wa = 1 - s;
                wb = s;
            }
            else
            {
                double theta = Math.Acos(Math.Min(1, dot)), sin = Math.Sin(theta);
                wa = Math.Sin((1 - s) * theta) / sin;
                wb = Math.Sin(s * theta) / sin;
            }
            return Quaternion.Normalize(new Quaternion((float)(wa * a.X + wb * b.X), (float)(wa * a.Y + wb * b.Y), (float)(wa * a.Z + wb * b.Z), (float)(wa * a.W + wb * b.W)));
        }
    }
}
