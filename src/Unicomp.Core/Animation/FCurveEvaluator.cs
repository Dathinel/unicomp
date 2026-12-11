// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Rodaje.Core.Model;
using Rodaje.Core.Timing;

namespace Unicomp.Core.Animation;

/// <summary>
/// Evaluador de F-curves con la lógica de Blender (<c>fcurve.cc</c> y <c>curve.cc</c>): manejadores automáticos,
/// auto-limitados, vectoriales, alineados y libres; corrección de los manejadores que se cruzan; extrapolación constante,
/// lineal y en ciclo. La geometría de los manejadores va en cuadros a la tasa de la animación, como en Blender (la longitud
/// de un manejador alineado depende de la escala del eje de tiempo). Probado contra <c>fcurve.evaluate</c> de Blender 5.1.
/// </summary>
public static class FCurveEvaluator
{
    /// <summary>Lo que Blender da por «en la clave» (<c>BKE_fcurve_bezt_binarysearch_index_ex</c>, umbral 0,0001 cuadros).</summary>
    private const double KeyThreshold = 0.0001;

    /// <summary>Prepara el canal para evaluarlo muchas veces (60 fps): calcula los manejadores sin tocar las claves.</summary>
    public static PreparedChannel Prepare(AnimChannel channel, Rational rate, bool forceConstant = false)
    {
        ArgumentNullException.ThrowIfNull(channel);
        var keys = ToFrames(channel.Keys, rate);
        CalculateHandles(keys, channel.Extrapolation);
        return new PreparedChannel(keys, channel.Extrapolation, rate, forceConstant);
    }

    /// <summary>Recalcula y escribe en las claves los manejadores que no son libres (lo que hace Blender al editar una curva).</summary>
    public static void RecalculateHandles(AnimChannel channel, Rational rate)
    {
        ArgumentNullException.ThrowIfNull(channel);
        var keys = ToFrames(channel.Keys, rate);
        CalculateHandles(keys, channel.Extrapolation);
        double perFrame = TicksPerFrame(rate);
        for (int i = 0; i < keys.Length; i++)
            channel.Keys[i] = channel.Keys[i] with { HandleL = new Handle(keys[i].LX * perFrame, keys[i].LY), HandleR = new Handle(keys[i].RX * perFrame, keys[i].RY) };
    }

    /// <summary>Valor del canal en ese tick (un uso suelto; para muchos, <see cref="Prepare"/>).</summary>
    public static double Evaluate(AnimChannel channel, long ticks, Rational rate) => Prepare(channel, rate).Evaluate(ticks);

    internal static double TicksPerFrame(Rational rate) => (double)Time.TicksPerSecond * rate.Den / rate.Num;

    private static Bez[] ToFrames(List<AnimKey> source, Rational rate)
    {
        double perFrame = TicksPerFrame(rate);
        var keys = new Bez[source.Count];
        for (int i = 0; i < keys.Length; i++)
        {
            var k = source[i];
            keys[i] = new Bez
            {
                X = (float)(k.Time / perFrame), Y = (float)k.Value,
                LX = (float)(k.HandleL.Time / perFrame), LY = (float)k.HandleL.Value, RX = (float)(k.HandleR.Time / perFrame), RY = (float)k.HandleR.Value,
                L = k.HandleTypeL, R = k.HandleTypeR, Interp = k.Interp, Easing = k.Easing,
            };
        }
        return keys;
    }

    internal struct Bez
    {
        public float X, Y, LX, LY, RX, RY;
        public HandleType L, R;
        public KeyInterpolation Interp;
        public BezierEase? Easing;
    }

    private static bool IsAuto(HandleType h) => h is HandleType.Auto or HandleType.AutoClamped;

    private static bool BothAuto(in Bez b) => IsAuto(b.L) && IsAuto(b.R);

    /// <summary><c>BKE_fcurve_handles_recalc_ex</c> sin suavizado (Auto Smoothing «None»).</summary>
    internal static void CalculateHandles(Bez[] b, Extrapolation extrapolation)
    {
        int n = b.Length;
        if (n < 2) return;
        // Manejadores que conocen el ciclo solo si las dos puntas son automáticas, como en Blender.
        bool cycle = extrapolation == Extrapolation.Cycle && BothAuto(b[0]) && BothAuto(b[n - 1]);
        bool firstLocked = false, lastLocked = false;
        for (int i = 0; i < n; i++)
        {
            ref var k = ref b[i];
            if (k.LX > k.X) k.LX = k.X;
            if (k.RX < k.X) k.RX = k.X;
            (float X, float Y)? prev = i > 0 ? (b[i - 1].X, b[i - 1].Y) : cycle ? (b[n - 2].X + (b[0].X - b[n - 1].X), b[n - 2].Y + (b[0].Y - b[n - 1].Y)) : null;
            (float X, float Y)? next = i < n - 1 ? (b[i + 1].X, b[i + 1].Y) : cycle ? (b[1].X + (b[n - 1].X - b[0].X), b[1].Y + (b[n - 1].Y - b[0].Y)) : null;
            bool locked = Calculate(ref k, prev, next);
            // Entrada y salida suaves en las puntas con extrapolación constante.
            if (BothAuto(k) && !cycle && (i == 0 || i == n - 1) && extrapolation != Extrapolation.Linear)
            {
                k.LY = k.RY = k.Y;
                locked = true;
            }
            if (i == 0) firstLocked = locked;
            if (i == n - 1) lastLocked = locked;
        }
        if (cycle && (firstLocked || lastLocked))
        {
            b[0].LY = b[0].RY = b[0].Y;
            b[n - 1].LY = b[n - 1].RY = b[n - 1].Y;
        }
    }

    /// <summary><c>calchandleNurb_intern</c> para F-curves (longitudes por el eje del tiempo). Devuelve si un auto-limitado quedó plano en un extremo.</summary>
    private static bool Calculate(ref Bez k, (float X, float Y)? prev, (float X, float Y)? next)
    {
        if (k.L == HandleType.Free && k.R == HandleType.Free) return false;
        float p2x = k.X, p2y = k.Y, p1x, p1y, p3x, p3y;
        if (prev is { } p) (p1x, p1y) = p;
        else (p1x, p1y) = (2f * p2x - next!.Value.X, 2f * p2y - next.Value.Y);
        if (next is { } q) (p3x, p3y) = q;
        else (p3x, p3y) = (2f * p2x - p1x, 2f * p2y - p1y);
        float dax = p2x - p1x, day = p2y - p1y, dbx = p3x - p2x, dby = p3y - p2y;
        float lenA = dax == 0 ? 1 : dax, lenB = dbx == 0 ? 1 : dbx;
        bool locked = false;
        if (IsAuto(k.L) || IsAuto(k.R))
        {
            float tx = dbx / lenB + dax / lenA, ty = dby / lenB + day / lenA;
            float len = tx * 2.5614f;
            if (len != 0)
            {
                bool leftViolate = false, rightViolate = false;
                if (lenA > 5f * lenB) lenA = 5f * lenB;
                if (lenB > 5f * lenA) lenB = 5f * lenA;
                if (IsAuto(k.L))
                {
                    float a = lenA / len;
                    k.LX = p2x - tx * a;
                    k.LY = p2y - ty * a;
                    if (k.L == HandleType.AutoClamped && prev is { } pv && next is { } nx)
                    {
                        float d1 = pv.Y - k.Y, d2 = nx.Y - k.Y;
                        if ((d1 <= 0 && d2 <= 0) || (d1 >= 0 && d2 >= 0))
                        {
                            k.LY = k.Y;
                            locked = true;
                        }
                        else if (d1 <= 0 ? pv.Y > k.LY : pv.Y < k.LY)
                        {
                            k.LY = pv.Y;
                            leftViolate = true;
                        }
                    }
                }
                if (IsAuto(k.R))
                {
                    float bLen = lenB / len;
                    k.RX = p2x + tx * bLen;
                    k.RY = p2y + ty * bLen;
                    if (k.R == HandleType.AutoClamped && prev is { } pv && next is { } nx)
                    {
                        float d1 = pv.Y - k.Y, d2 = nx.Y - k.Y;
                        if ((d1 <= 0 && d2 <= 0) || (d1 >= 0 && d2 >= 0))
                        {
                            k.RY = k.Y;
                            locked = true;
                        }
                        else if (d1 <= 0 ? nx.Y < k.RY : nx.Y > k.RY)
                        {
                            k.RY = nx.Y;
                            rightViolate = true;
                        }
                    }
                }
                if (leftViolate || rightViolate)
                {
                    float h1 = k.LX - p2x, h2 = p2x - k.RX;
                    if (leftViolate) k.RY = p2y + (p2y - k.LY) / h1 * h2;
                    else k.LY = p2y + (p2y - k.RY) / h2 * h1;
                }
            }
        }
        if (k.L == HandleType.Vector)
        {
            k.LX = p2x - dax / 3f;
            k.LY = p2y - day / 3f;
        }
        if (k.R == HandleType.Vector)
        {
            k.RX = p2x + dbx / 3f;
            k.RY = p2y + dby / 3f;
        }
        if (k.L == HandleType.Free || k.R == HandleType.Free || (k.L != HandleType.Aligned && k.R != HandleType.Aligned)) return locked;
        // Alineados: con los dos alineados manda el izquierdo (en Blender, el que esté elegido).
        const float Eps = 1e-5f;
        float la = MathF.Sqrt((p2x - k.LX) * (p2x - k.LX) + (p2y - k.LY) * (p2y - k.LY));
        float lb = MathF.Sqrt((p2x - k.RX) * (p2x - k.RX) + (p2y - k.RY) * (p2y - k.RY));
        if (la == 0) la = 1;
        if (lb == 0) lb = 1;
        float ratio = la / lb;
        if (k.R == HandleType.Aligned && la > Eps)
        {
            k.RX = p2x + (p2x - k.LX) / ratio;
            k.RY = p2y + (p2y - k.LY) / ratio;
        }
        if (k.L == HandleType.Aligned && lb > Eps)
        {
            k.LX = p2x + ratio * (p2x - k.RX);
            k.LY = p2y + ratio * (p2y - k.RY);
        }
        return locked;
    }

    /// <summary>Un canal listo para evaluar: claves y manejadores en cuadros.</summary>
    public sealed class PreparedChannel
    {
        private readonly Bez[] _keys;
        private readonly Extrapolation _extrapolation;
        private readonly bool _constant;
        private readonly double _perFrame;

        internal PreparedChannel(Bez[] keys, Extrapolation extrapolation, Rational rate, bool forceConstant)
        {
            _keys = keys;
            _extrapolation = extrapolation;
            _constant = forceConstant;
            _perFrame = TicksPerFrame(rate);
        }

        public int KeyCount => _keys.Length;

        public double Evaluate(long ticks) => EvaluateFrame(ticks / _perFrame);

        /// <summary>
        /// Valor en un cuadro (fraccionario), como <c>fcurve.evaluate</c> de Blender: en float, como Blender, para dar sus
        /// mismos números; las facilidades de Rodaje van en double con <c>KeyframeMath</c>.
        /// </summary>
        public double EvaluateFrame(double frame)
        {
            var b = _keys;
            int n = b.Length;
            if (n == 0) return 0;
            if (n == 1) return b[0].Y;
            float f = (float)frame;
            if (_extrapolation == Extrapolation.Cycle) f = CycleFrame(f);
            if (b[0].X >= f) return Extrapolate(0, 1, f);
            if (b[n - 1].X <= f) return Extrapolate(n - 1, -1, f);
            // Primera clave a la derecha del cuadro (o en él, dentro del umbral).
            int lo = 0, hi = n - 1;
            while (lo < hi)
            {
                int mid = (lo + hi) / 2;
                if (b[mid].X < f) lo = mid + 1;
                else hi = mid;
            }
            if (Math.Abs(b[lo].X - f) < KeyThreshold) return b[lo].Y;
            if (lo > 0 && Math.Abs(b[lo - 1].X - f) < KeyThreshold) return b[lo - 1].Y;
            ref readonly var a = ref b[lo - 1];
            ref readonly var c = ref b[lo];
            float duration = c.X - a.X, time = f - a.X;
            if (_constant || a.Interp == KeyInterpolation.Constant || duration == 0) return a.Y;
            return a.Interp switch
            {
                KeyInterpolation.Linear => (c.Y - a.Y) * time / duration + a.Y,
                KeyInterpolation.Bezier => Bezier(a, c, f),
                _ => a.Y + (c.Y - a.Y) * KeyframeMath.Ease(ToRodaje(a.Interp), a.Easing, (frame - a.X) / (c.X - (double)a.X)),
            };
        }

        private static Interpolation ToRodaje(KeyInterpolation interp) => interp switch
        {
            KeyInterpolation.EaseIn => Interpolation.EaseIn,
            KeyInterpolation.EaseOut => Interpolation.EaseOut,
            KeyInterpolation.EaseInOut => Interpolation.EaseInOut,
            KeyInterpolation.Ease => Interpolation.Bezier,
            KeyInterpolation.Bounce => Interpolation.Bounce,
            KeyInterpolation.Elastic => Interpolation.Elastic,
            _ => Interpolation.Linear,
        };

        /// <summary>El tramo Bézier de <c>fcurve_eval_keyframes_interpolate</c>: corrige los manejadores, busca con <c>findzero</c> el parámetro cuya x es el cuadro y evalúa y con <c>berekeny</c>.</summary>
        private static float Bezier(in Bez a, in Bez c, float frame)
        {
            float v1x = a.X, v1y = a.Y, v2x = a.RX, v2y = a.RY, v3x = c.LX, v3y = c.LY, v4x = c.X, v4y = c.Y;
            if (MathF.Abs(v1y - v4y) < float.Epsilon && MathF.Abs(v2y - v3y) < float.Epsilon && MathF.Abs(v3y - v4y) < float.Epsilon) return v1y;
            // BKE_fcurve_correct_bezpart de Blender 5: cada manejador, por separado, no pasa del tramo en el tiempo (medido contra Blender 5.1).
            float h1x = v1x - v2x, h1y = v1y - v2y, h2x = v4x - v3x, h2y = v4y - v3y;
            float len = v4x - v1x, len1 = MathF.Abs(h1x), len2 = MathF.Abs(h2x);
            if (len1 > len)
            {
                float fac = len / len1;
                v2x = v1x - fac * h1x;
                v2y = v1y - fac * h1y;
            }
            if (len2 > len)
            {
                float fac = len / len2;
                v3x = v4x - fac * h2x;
                v3y = v4y - fac * h2y;
            }
            // findzero: coeficientes en float y la cúbica en double (Cardano), como Blender.
            double c0 = v1x - frame, c1 = 3f * (v2x - v1x), c2 = 3f * (v1x - 2f * v2x + v3x), c3 = v4x - v1x + 3f * (v2x - v3x);
            float u = SolveCubic(c0, c1, c2, c3) ?? Bisect(v1x, v2x, v3x, v4x, frame);
            // berekeny.
            float y0 = v1y, y1 = 3f * (v2y - v1y), y2 = 3f * (v1y - 2f * v2y + v3y), y3 = v4y - v1y + 3f * (v2y - v3y);
            return y0 + u * y1 + u * u * y2 + u * u * u * y3;
        }

        /// <summary><c>solve_cubic</c> de Blender: la primera raíz en [−1e−10, 1,000001], o null.</summary>
        private static float? SolveCubic(double c0, double c1, double c2, double c3)
        {
            const float Small = -1.0e-10f, Big = 1.000001f;
            static bool In(float o) => o >= Small && o <= Big;
            if (c3 != 0)
            {
                double a = c2 / c3 / 3, bb = c1 / c3, cc = c0 / c3;
                double p = bb / 3 - a * a, q = (2 * a * a * a - a * bb + cc) / 2, d = q * q + p * p * p;
                if (d > 0)
                {
                    double t = Math.Sqrt(d);
                    float o = (float)(Cbrt(-q + t) + Cbrt(-q - t) - a);
                    return In(o) ? o : null;
                }
                if (d == 0)
                {
                    double t = Cbrt(-q);
                    float o1 = (float)(2 * t - a), o2 = (float)(-t - a);
                    return In(o1) ? o1 : In(o2) ? o2 : null;
                }
                double phi = Math.Acos(-q / Math.Sqrt(-(p * p * p))), r = Math.Sqrt(-p), cp = Math.Cos(phi / 3), sq = Math.Sqrt(3 - 3 * cp * cp);
                float r1 = (float)(2 * r * cp - a), r2 = (float)(-r * (cp + sq) - a), r3 = (float)(-r * (cp - sq) - a);
                return In(r1) ? r1 : In(r2) ? r2 : In(r3) ? r3 : null;
            }
            if (c2 != 0)
            {
                double disc = c1 * c1 - 4 * c2 * c0;
                if (disc > 0)
                {
                    double s = Math.Sqrt(disc);
                    float o1 = (float)((-c1 - s) / (2 * c2)), o2 = (float)((-c1 + s) / (2 * c2));
                    return In(o1) ? o1 : In(o2) ? o2 : null;
                }
                if (disc == 0)
                {
                    float o = (float)(-c1 / (2 * c2));
                    return In(o) ? o : null;
                }
                return null;
            }
            if (c1 != 0)
            {
                float o = (float)(-c0 / c1);
                return In(o) ? o : null;
            }
            return c0 == 0 ? 0f : null;
        }

        /// <summary><c>sqrt3d</c> de Blender (raíz cúbica por exp y log).</summary>
        private static double Cbrt(double d) => d == 0 ? 0 : d < 0 ? -Math.Exp(Math.Log(-d) / 3) : Math.Exp(Math.Log(d) / 3);

        /// <summary>Donde Blender no halla raíz (y devuelve 0), Unicomp busca por bisección: x(u) es monótona tras la corrección.</summary>
        private static float Bisect(float x0, float x1, float x2, float x3, float frame)
        {
            double lo = 0, hi = 1;
            for (int i = 0; i < 60; i++)
            {
                double mid = (lo + hi) / 2;
                if (KeyframeMath.Cubic(x0, x1, x2, x3, mid) < frame) lo = mid;
                else hi = mid;
            }
            return (float)((lo + hi) / 2);
        }

        /// <summary><c>fcurve_eval_keyframes_extrapolate</c>.</summary>
        private float Extrapolate(int end, int towardNeighbor, float frame)
        {
            ref readonly var e = ref _keys[end];
            if (_constant || e.Interp == KeyInterpolation.Constant || _extrapolation != Extrapolation.Linear) return e.Y;
            float dx = e.X - frame;
            if (e.Interp == KeyInterpolation.Linear)
            {
                ref readonly var nb = ref _keys[end + towardNeighbor];
                float run = nb.X - e.X;
                return run == 0 ? e.Y : e.Y - (nb.Y - e.Y) / run * dx;
            }
            (float hx, float hy) = towardNeighbor > 0 ? (e.LX, e.LY) : (e.RX, e.RY);
            float fac = e.X - hx;
            return fac == 0 ? e.Y : e.Y - (e.Y - hy) / fac * dx;
        }

        /// <summary><c>fcm_cycles_time</c> en Repetir sin límite: lleva el cuadro dentro del tramo de la primera a la última clave.</summary>
        private float CycleFrame(float frame)
        {
            float first = _keys[0].X, last = _keys[^1].X, period = last - first;
            if (period <= 0 || (frame >= first && frame <= last)) return frame;
            float offset = frame < first ? first : last;
            float within = (frame - offset) % period;
            if (within == 0) return frame < first ? first : last;
            float t = first + within;
            return t < first ? t + period : t;
        }
    }
}