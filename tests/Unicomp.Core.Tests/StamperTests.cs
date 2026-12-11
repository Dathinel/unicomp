// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Simulation;

namespace Unicomp.Core.Tests;

/// <summary>
/// El estampado MNA: las entradas concretas de la matriz y del vector para un circuito que se puede estampar a mano.
/// Sistema de referencia: fuente de 5 V entre nodo 1 y tierra, R1 = 1 kΩ de 1 a 2, R2 = 2 kΩ de 2 a tierra.
/// La matriz 3×3 (V1, V2, I de la fuente) queda:
///   [ 1/1000,  -1/1000,  1 ]
///   [ -1/1000,  1/1000 + 1/2000,  0 ]
///   [    1,        0,      0 ]       con rhs = (0, 0, 5).
/// </summary>
public class StamperTests
{
    private static Stamper Stamper3()
    {
        var s = new Stamper { Size = 3 };
        s.Matrix = new double[9];
        s.Rhs = new double[3];
        s.X = new double[3];
        return s;
    }

    private static double M(Stamper s, int row, int col) => s.Matrix[row * s.Size + col];

    [Fact]
    public void Una_resistencia_estampa_su_conductancia_en_la_diagonal_y_cruzada()
    {
        var s = Stamper3();
        new Resistor(1, 2, 1000).StampMatrix(s);

        // g = 1/1000: +g en (a,a) y (b,b), −g cruzado.
        Assert.Equal(1e-3, M(s, 0, 0), 15);
        Assert.Equal(-1e-3, M(s, 0, 1), 15);
        Assert.Equal(-1e-3, M(s, 1, 0), 15);
        Assert.Equal(1e-3, M(s, 1, 1), 15);
    }

    [Fact]
    public void Una_resistencia_a_tierra_solo_estampa_en_su_nodo()
    {
        var s = Stamper3();
        new Resistor(2, 0, 2000).StampMatrix(s);

        // g = 1/2000 solo en (2,2); nada en la fila/columna de la tierra (índice −1 no se escribe).
        Assert.Equal(5e-4, M(s, 1, 1), 15);
        Assert.Equal(0, M(s, 0, 0));
        Assert.Equal(0, M(s, 0, 1));
    }

    [Fact]
    public void La_fuente_de_tension_estampa_su_rama_y_el_valor_en_el_vector()
    {
        var s = Stamper3();
        var source = new VoltageSource(1, 0, new Dc(5));
        source.Bind(new Simulator(3), internalStart: 0, branchStart: 2);
        s.Time = 0;
        source.StampMatrix(s);
        source.StampRhs(s);

        // Fila y columna de la rama: KCL en el + con +1, restricción V(+) = e.
        Assert.Equal(1, M(s, 0, 2));
        Assert.Equal(1, M(s, 2, 0));
        Assert.Equal(0, M(s, 2, 1));
        Assert.Equal(5, s.Rhs[2]);
    }

    [Fact]
    public void El_circuito_completo_estampa_la_matriz_MNA_de_referencia()
    {
        var s = Stamper3();
        var owner = new Simulator(3);
        var source = new VoltageSource(1, 0, new Dc(5));
        source.Bind(owner, internalStart: 0, branchStart: 2);
        new Resistor(1, 2, 1000).StampMatrix(s);
        new Resistor(2, 0, 2000).StampMatrix(s);
        source.StampMatrix(s);
        source.StampRhs(s);

        // La matriz de la cabecera de la clase, entrada a entrada.
        double[,] expected =
        {
            { 1e-3, -1e-3, 1 },
            { -1e-3, 1.5e-3, 0 },
            { 1, 0, 0 },
        };
        for (int i = 0; i < 3; i++)
        {
            for (int j = 0; j < 3; j++)
            {
                Assert.Equal(expected[i, j], M(s, i, j), 15);
            }
        }

        Assert.Equal(0, s.Rhs[0]);
        Assert.Equal(0, s.Rhs[1]);
        Assert.Equal(5, s.Rhs[2]);

        // Comprobación cruzada: la solución de ese sistema es V1 = 5, V2 = 10/3, I = −1/600 A
        // (I sale negativa porque entra al terminal + de la fuente).
        var lu = new DenseLu(3);
        Assert.True(lu.Factor(s.Matrix));
        lu.Solve(s.Rhs);
        Assert.Equal(5, s.Rhs[0], 12);
        Assert.Equal(10.0 / 3, s.Rhs[1], 12);
        Assert.Equal(-1.0 / 600, s.Rhs[2], 12);
    }

    [Fact]
    public void La_fuente_de_corriente_estampa_en_el_vector_no_en_la_matriz()
    {
        var s = Stamper3();
        new CurrentSource(1, 2, new Dc(2e-3)).StampRhs(s);

        // 2 mA que salen del nodo 1 (−i) y entran en el 2 (+i); la matriz no se toca.
        Assert.Equal(-2e-3, s.Rhs[0], 15);
        Assert.Equal(2e-3, s.Rhs[1], 15);
        Assert.Equal(0, M(s, 0, 0));
        Assert.Equal(0, M(s, 1, 1));
    }
}
