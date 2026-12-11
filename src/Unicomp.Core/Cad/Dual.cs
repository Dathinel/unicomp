// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Runtime.Intrinsics;

namespace Unicomp.Core.Cad;

/// <summary>
/// Número dual de diferenciación automática hacia delante: valor y gradiente exacto respecto a las (hasta 8) incógnitas
/// locales de una ecuación. Cada restricción se escribe una vez como fórmula y su jacobiano analítico sale solo. El
/// gradiente va en dos registros SIMD de 4 dobles, sin reservar memoria.
/// </summary>
internal struct Dual
{
    public const int Slots = 8;
    public double V;
    private Vector256<double> _g0, _g1;

    public static Dual Var(double value, int slot)
    {
        var d = new Dual { V = value };
        if (slot < 4) d._g0 = Vector256<double>.Zero.WithElement(slot, 1.0);
        else d._g1 = Vector256<double>.Zero.WithElement(slot - 4, 1.0);
        return d;
    }

    public static Dual Const(double value) => new() { V = value };

    public readonly double Grad(int slot) => slot < 4 ? _g0.GetElement(slot) : _g1.GetElement(slot - 4);

    public static implicit operator Dual(double value) => Const(value);

    public static Dual operator +(Dual a, Dual b) => new() { V = a.V + b.V, _g0 = a._g0 + b._g0, _g1 = a._g1 + b._g1 };

    public static Dual operator -(Dual a, Dual b) => new() { V = a.V - b.V, _g0 = a._g0 - b._g0, _g1 = a._g1 - b._g1 };

    public static Dual operator -(Dual a) => new() { V = -a.V, _g0 = -a._g0, _g1 = -a._g1 };

    public static Dual operator *(Dual a, Dual b) => new() { V = a.V * b.V, _g0 = a._g0 * b.V + b._g0 * a.V, _g1 = a._g1 * b.V + b._g1 * a.V };

    public static Dual operator *(Dual a, double k) => new() { V = a.V * k, _g0 = a._g0 * k, _g1 = a._g1 * k };

    public static Dual operator /(Dual a, Dual b)
    {
        double inv = 1 / b.V, v = a.V * inv;
        return new() { V = v, _g0 = (a._g0 - b._g0 * v) * inv, _g1 = (a._g1 - b._g1 * v) * inv };
    }

    /// <summary>Raíz; en 0 la derivada no existe y se toma 0 para no meter infinitos (dos puntos encima uno del otro).</summary>
    public static Dual Sqrt(Dual a)
    {
        double s = Math.Sqrt(a.V);
        double k = s > 1e-300 ? 0.5 / s : 0;
        return new() { V = s, _g0 = a._g0 * k, _g1 = a._g1 * k };
    }

    public static Dual Hypot(Dual x, Dual y) => Sqrt(x * x + y * y);

    public static Dual Abs(Dual a) => a.V < 0 ? -a : a;

    public static Dual Atan2(Dual y, Dual x)
    {
        double d = x.V * x.V + y.V * y.V;
        var r = new Dual { V = Math.Atan2(y.V, x.V) };
        if (d < 1e-300) return r;
        double kx = x.V / d, ky = y.V / d;
        r._g0 = y._g0 * kx - x._g0 * ky;
        r._g1 = y._g1 * kx - x._g1 * ky;
        return r;
    }
}
