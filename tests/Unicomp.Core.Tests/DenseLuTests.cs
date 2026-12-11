// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Simulation;

namespace Unicomp.Core.Tests;

/// <summary>LU densa con pivoteo parcial: soluciones conocidas, pivoteo obligado y singularidad.</summary>
public class DenseLuTests
{
    private static double[] Solve(double[] a, double[] b, int n)
    {
        var lu = new DenseLu(n);
        Assert.True(lu.Factor(a));
        lu.Solve(b);
        return b;
    }

    [Fact]
    public void Sistema_3x3_con_solucion_entera()
    {
        // A·x = b con x = (1, 1, 2): filas (2,1,1)·x=5, (4,-6,0)·x=-2, (-2,7,2)·x=9.
        double[] a = [2, 1, 1, 4, -6, 0, -2, 7, 2];
        double[] x = Solve(a, [5, -2, 9], 3);
        Assert.Equal(1, x[0], 12);
        Assert.Equal(1, x[1], 12);
        Assert.Equal(2, x[2], 12);
    }

    [Fact]
    public void Pivote_cero_en_la_diagonal_se_resuelve_con_pivoteo()
    {
        // A[0,0]=0 obliga a intercambiar filas; x = (1, 2, 3): filas (0,2,1)·x=7, (1,-2,-3)·x=-12, (-1,1,2)·x=7.
        double[] a = [0, 2, 1, 1, -2, -3, -1, 1, 2];
        double[] x = Solve(a, [7, -12, 7], 3);
        Assert.Equal(1, x[0], 12);
        Assert.Equal(2, x[1], 12);
        Assert.Equal(3, x[2], 12);
    }

    [Fact]
    public void Matriz_singular_se_detecta_en_la_factorizacion()
    {
        // La tercera fila repite la primera: rango 2.
        double[] a = [1, 2, 3, 4, 5, 6, 1, 2, 3];
        var lu = new DenseLu(3);
        Assert.False(lu.Factor(a));
    }

    [Fact]
    public void Una_columna_de_ceros_tambien_es_singular()
    {
        double[] a = [1, 0, 3, 4, 0, 6, 7, 0, 9];
        var lu = new DenseLu(3);
        Assert.False(lu.Factor(a));
    }

    [Fact]
    public void La_misma_factorizacion_resuelve_dos_lados_derechos()
    {
        // A·x1 = (5,-2,9) → (1,1,2); con x2 = (1,0,1): (2,1,1)·x2=3, (4,-6,0)·x2=4, (-2,7,2)·x2=0 → b2 = (3,4,0).
        double[] a = [2, 1, 1, 4, -6, 0, -2, 7, 2];
        var lu = new DenseLu(3);
        Assert.True(lu.Factor(a));

        double[] b1 = [5, -2, 9];
        lu.Solve(b1);
        Assert.Equal(1, b1[0], 12);
        Assert.Equal(1, b1[1], 12);
        Assert.Equal(2, b1[2], 12);

        double[] b2 = [3, 4, 0];
        lu.Solve(b2);
        Assert.Equal(1, b2[0], 12);
        Assert.Equal(0, b2[1], 12);
        Assert.Equal(1, b2[2], 12);
    }
}
