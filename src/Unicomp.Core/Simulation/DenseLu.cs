// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

namespace Unicomp.Core.Simulation;

/// <summary>Factorización LU densa con pivoteo parcial, en sitio sobre una matriz n×n por filas.</summary>
internal sealed class DenseLu
{
    private readonly int _n;
    private readonly double[] _lu;
    private readonly int[] _perm;

    public DenseLu(int n)
    {
        _n = n;
        _lu = new double[n * n];
        _perm = new int[n];
    }

    /// <summary>Factoriza una copia de <paramref name="a"/>. Falso si la matriz es singular.</summary>
    public bool Factor(ReadOnlySpan<double> a)
    {
        int n = _n;
        a.CopyTo(_lu);
        var lu = _lu;
        for (int k = 0; k < n; k++)
        {
            int pivot = k;
            double max = Math.Abs(lu[k * n + k]);
            for (int i = k + 1; i < n; i++)
            {
                double v = Math.Abs(lu[i * n + k]);
                if (v > max) { max = v; pivot = i; }
            }
            if (max == 0) return false;
            _perm[k] = pivot;
            if (pivot != k)
            {
                for (int j = 0; j < n; j++)
                {
                    (lu[k * n + j], lu[pivot * n + j]) = (lu[pivot * n + j], lu[k * n + j]);
                }
            }
            double inv = 1.0 / lu[k * n + k];
            for (int i = k + 1; i < n; i++)
            {
                double f = lu[i * n + k] * inv;
                if (f == 0) continue;
                lu[i * n + k] = f;
                for (int j = k + 1; j < n; j++) lu[i * n + j] -= f * lu[k * n + j];
            }
        }
        return true;
    }

    /// <summary>Resuelve A·x = b en sitio sobre <paramref name="b"/>.</summary>
    public void Solve(Span<double> b)
    {
        int n = _n;
        var lu = _lu;
        for (int k = 0; k < n; k++)
        {
            int p = _perm[k];
            if (p != k) (b[k], b[p]) = (b[p], b[k]);
        }
        for (int k = 0; k < n; k++)
        {
            double bk = b[k];
            if (bk == 0) continue;
            for (int i = k + 1; i < n; i++) b[i] -= lu[i * n + k] * bk;
        }
        for (int i = n - 1; i >= 0; i--)
        {
            double s = b[i];
            for (int j = i + 1; j < n; j++) s -= lu[i * n + j] * b[j];
            b[i] = s / lu[i * n + i];
        }
    }
}
