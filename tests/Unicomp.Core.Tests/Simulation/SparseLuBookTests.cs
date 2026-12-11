// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using CsCheck;
using Unicomp.Core.Simulation;

namespace Unicomp.Core.Tests.Simulation;

public sealed class SparseLuBookTests
{
    [Fact]
    public void Poisson_1D_reproduce_la_parabola_exacta_en_50_nodos()
    {
        // −u'' = 1, u(0) = u(1) = 0: u(x) = x(1 − x)/2, exacta también en diferencias centradas.
        const int n = 50;
        double h = 1.0 / (n + 1);
        var s = Create(n);
        for (int i = 0; i < n; i++)
        {
            s.Add(i, i, 2);
            if (i > 0) s.Add(i, i - 1, -1);
            if (i + 1 < n) s.Add(i, i + 1, -1);
        }
        var lu = new SparseLu(n);
        Assert.True(lu.Factor(s));
        var solution = Enumerable.Repeat(h * h, n).ToArray();
        lu.Solve(solution);
        for (int i = 0; i < n; i++)
        {
            double x = (i + 1) * h;
            Near(x * (1 - x) / 2, solution[i], 1e-12);
        }
        Assert.Equal((3 * n - 2, 2 * n - 1, 2 * n - 1), lu.Nonzeros);
    }

    [Fact]
    public void Laplaciano_2D_coincide_con_la_densa_y_reduce_el_relleno_natural()
    {
        // El modo seno es autovector del stencil de cinco puntos, con λ = 4 − 4 cos(π/13).
        const int width = 12, n = width * width;
        var s = Create(n);
        var expected = new double[n];
        for (int row = 0; row < width; row++)
            for (int col = 0; col < width; col++)
            {
                int i = row * width + col;
                s.Add(i, i, 4);
                if (row > 0) s.Add(i, i - width, -1);
                if (row + 1 < width) s.Add(i, i + width, -1);
                if (col > 0) s.Add(i, i - 1, -1);
                if (col + 1 < width) s.Add(i, i + 1, -1);
                expected[i] = Math.Sin((row + 1) * Math.PI / (width + 1))
                    * Math.Sin((col + 1) * Math.PI / (width + 1));
            }
        double eigenvalue = 4 - 4 * Math.Cos(Math.PI / (width + 1));
        var rhs = expected.Select(value => eigenvalue * value).ToArray();
        var lu = new SparseLu(n);
        Assert.True(lu.Factor(s));
        var solution = CompareWithDense(s, lu, rhs, 1e-10);
        for (int i = 0; i < n; i++) Near(expected[i], solution[i], 1e-10);
        int natural = NaturalNonzeros(s);
        var (a, l, u) = lu.Nonzeros;
        Assert.Equal(5 * n - 4 * width, a);
        Assert.True(l + u < natural, $"L+U mínimo grado = {l + u}; orden natural = {natural}.");
    }

    [Fact]
    public void La_flecha_de_30_nodos_no_introduce_relleno()
    {
        // Eliminar hojas de una estrella no crea aristas; L y U solo añaden una segunda diagonal.
        const int n = 30;
        var s = Arrowhead(n);
        var lu = new SparseLu(n);
        Assert.True(lu.Factor(s));
        var (a, l, u) = lu.Nonzeros;
        Assert.Equal(3 * n - 2, a);
        Assert.Equal(a + n, l + u);
        var expected = Enumerable.Repeat(1.0, n).ToArray();
        var solution = CompareWithDense(s, lu, Multiply(s, expected), 1e-12);
        foreach (double value in solution) Near(1, value, 1e-12);
    }

    [Fact]
    public void El_minimo_grado_deja_el_centro_de_la_flecha_para_el_final()
    {
        // Las hojas van antes que el centro; con dos nodos de grado 1 al final empatan y gana el índice menor, sin relleno.
        const int n = 30;
        var s = Arrowhead(n);
        var (ap, ai) = Columns(s);
        var order = MinimumDegree.Order(n, ap, ai);
        Assert.Equal(Enumerable.Range(0, n), order.Order());
        Assert.Contains(0, order[^2..]);
    }

    [Fact]
    public void Una_fuente_de_5_V_con_1_kohm_resuelve_la_diagonal_nula()
    {
        // Ley de Ohm y KCL: V1 = 5 V e I de la fuente = −5/1000 A.
        var s = Create(2);
        s.Add(0, 0, 1e-3);
        s.Add(0, 1, 1);
        s.Add(1, 0, 1);
        var lu = new SparseLu(2);
        Assert.True(lu.Factor(s));
        double[] solution = [0, 5];
        lu.Solve(solution);
        Near(5, solution[0], 1e-12);
        Near(-5e-3, solution[1], 1e-12);
    }

    [Fact]
    public void El_puente_de_Wheatstone_equilibrado_no_tiene_diferencia_entre_medios()
    {
        // Dos divisores 1 kΩ/2 kΩ: Vm = 20/3 V; Req = (3 kΩ || 3 kΩ) = 1,5 kΩ.
        var s = Create(4); // Vfuente, Vmedio izquierdo, Vmedio derecho, Ifuente.
        s.Conductance(1, 2, 1.0 / 1000);
        s.Conductance(2, 0, 1.0 / 2000);
        s.Conductance(1, 3, 1.0 / 1000);
        s.Conductance(3, 0, 1.0 / 2000);
        s.Conductance(2, 3, 1.0 / 1000);
        s.BranchVoltage(3, 1, 0);
        var lu = new SparseLu(4);
        Assert.True(lu.Factor(s));
        double[] solution = [0, 0, 0, 10];
        lu.Solve(solution);
        Near(10, solution[0], 1e-12);
        Near(20.0 / 3, solution[1], 1e-12);
        Near(20.0 / 3, solution[2], 1e-12);
        Near(0, solution[1] - solution[2], 1e-12);
        Near(-10.0 / 1500, solution[3], 1e-12);
    }

    [Fact]
    public void Cambiar_valores_con_el_mismo_patron_reutiliza_los_pivotes()
    {
        // 3A + I conserva la dominancia estricta de la flecha y permite reutilizar los pivotes.
        var s = Arrowhead(30);
        var lu = new SparseLu(s.Size);
        Assert.True(lu.Factor(s));
        var rhs = Enumerable.Range(1, s.Size).Select(i => (double)i).ToArray();
        CompareWithDense(s, lu, rhs, 1e-12);
        int count = lu.Refactorizations, orderings = lu.Orderings;
        var pattern = s.Pattern.ToArray();
        foreach (int index in pattern) s.Matrix[index] *= 3;
        for (int i = 0; i < s.Size; i++) s.Add(i, i, 1);
        Assert.Equal(pattern, s.Pattern);
        Assert.True(lu.Factor(s));
        Assert.Equal(count + 1, lu.Refactorizations);
        Assert.Equal(orderings, lu.Orderings);
        CompareWithDense(s, lu, rhs, 1e-12);
    }

    [Fact]
    public void Un_pivote_que_se_anula_obliga_a_pivotar_sin_contar_refactorizacion()
    {
        // Intercambiar las filas de [[2,1],[0,3]] anula el pivote previo 2, pero conserva det = −6.
        var s = Create(2);
        s.Add(0, 0, 2);
        s.Add(0, 1, 1);
        s.Add(1, 0, 0); // El cero sellado permite intercambiar valores sin cambiar el patrón.
        s.Add(1, 1, 3);
        var lu = new SparseLu(2);
        Assert.True(lu.Factor(s));
        CompareWithDense(s, lu, [4, 6], 1e-12);
        int count = lu.Refactorizations, orderings = lu.Orderings;
        for (int col = 0; col < 2; col++)
            (s.Matrix[col], s.Matrix[2 + col]) = (s.Matrix[2 + col], s.Matrix[col]);
        Assert.True(lu.Factor(s));
        Assert.Equal(count, lu.Refactorizations);
        Assert.Equal(orderings, lu.Orderings);
        var solution = CompareWithDense(s, lu, [6, 4], 1e-12);
        Near(1, solution[0], 1e-12);
        Near(2, solution[1], 1e-12);
    }

    [Fact]
    public void Dos_filas_iguales_hacen_singular_la_matriz()
    {
        // [[2,3],[2,3]] tiene determinante 2·3 − 2·3 = 0.
        var s = Create(2);
        for (int row = 0; row < 2; row++)
        {
            s.Add(row, 0, 2);
            s.Add(row, 1, 3);
        }
        Assert.False(new SparseLu(2).Factor(s));
    }

    [Fact]
    public void Matrices_dispersas_aleatorias_con_ramas_coinciden_con_la_densa()
    {
        // [G B; Bᵀ 0] es invertible: G es definida positiva y B tiene columnas independientes.
        Gen.Select(Gen.Int[5, 60], Gen.Int[0, int.MaxValue]).Sample((n, seed) =>
        {
            var random = new Random(seed);
            int branches = n / 5, nodes = n - branches;
            var s = Create(n);
            int[] permutation = Enumerable.Range(0, n).ToArray();
            random.Shuffle(permutation);
            void Add(int row, int col, double value) => s.Add(permutation[row], permutation[col], value);
            var diagonal = Enumerable.Repeat(1.0, nodes).ToArray();
            for (int i = 0; i < nodes; i++)
                for (int j = i + 1; j < nodes; j++)
                    if (random.NextDouble() < 0.08)
                    {
                        double value = 0.1 + random.NextDouble();
                        Add(i, j, -value);
                        Add(j, i, -value);
                        diagonal[i] += value;
                        diagonal[j] += value;
                    }
            for (int k = 0; k < branches; k++)
            {
                int other = random.Next(branches, nodes);
                Add(k, nodes + k, 1);
                Add(nodes + k, k, 1);
                Add(other, nodes + k, -1);
                Add(nodes + k, other, -1);
                diagonal[k]++;
                diagonal[other]++;
            }
            for (int i = 0; i < nodes; i++) Add(i, i, diagonal[i]);
            Assert.Equal(branches, Enumerable.Range(0, n).Count(i => s.Matrix[i * n + i] == 0));
            var expected = Enumerable.Range(0, n).Select(_ => 2 * random.NextDouble() - 1).ToArray();
            var lu = new SparseLu(n);
            Assert.True(lu.Factor(s), $"n = {n}, semilla = {seed}.");
            var solution = CompareWithDense(s, lu, Multiply(s, expected), 1e-9);
            double scale = expected.Max(value => Math.Abs(value));
            for (int i = 0; i < n; i++) Near(expected[i], solution[i], 1e-9 * scale);
        }, iter: 400);
    }

    private static Stamper Create(int n) => new() { Size = n, Matrix = new double[n * n], Mask = new bool[n * n] };

    private static Stamper Arrowhead(int n)
    {
        var s = Create(n);
        s.Add(0, 0, n + 1);
        for (int i = 1; i < n; i++)
        {
            s.Add(i, i, 3);
            s.Add(0, i, -1);
            s.Add(i, 0, -1);
        }
        return s;
    }

    private static double[] Multiply(Stamper s, double[] x)
    {
        var result = new double[s.Size];
        for (int i = 0; i < s.Size; i++)
            for (int j = 0; j < s.Size; j++) result[i] += s.Matrix[i * s.Size + j] * x[j];
        return result;
    }

    private static double[] CompareWithDense(Stamper s, SparseLu lu, double[] rhs, double tolerance)
    {
        var dense = new DenseLu(s.Size);
        Assert.True(dense.Factor(s.Matrix));
        var expected = (double[])rhs.Clone();
        var actual = (double[])rhs.Clone();
        dense.Solve(expected);
        lu.Solve(actual);
        double scale = expected.Max(value => Math.Abs(value));
        for (int i = 0; i < s.Size; i++) Near(expected[i], actual[i], tolerance * scale);
        return actual;
    }

    private static void Near(double expected, double actual, double tolerance) =>
        Assert.True(double.IsFinite(actual) && Math.Abs(expected - actual) <= tolerance,
            $"Esperado {expected:G17}; obtenido {actual:G17}; tolerancia {tolerance:G17}.");

    private static (int[] Ap, int[] Ai) Columns(Stamper s)
    {
        var ap = new int[s.Size + 1];
        var ai = new List<int>();
        for (int col = 0; col < s.Size; col++)
        {
            for (int row = 0; row < s.Size; row++)
                if (s.Mask![row * s.Size + col]) ai.Add(row);
            ap[col + 1] = ai.Count;
        }
        return (ap, ai.ToArray());
    }

    private static int NaturalNonzeros(Stamper s)
    {
        // Eliminación simbólica SPD en orden identidad: cada vecindario restante se convierte en clique.
        int n = s.Size, count = 2 * n;
        var pattern = (bool[])s.Mask!.Clone();
        for (int k = 0; k < n; k++)
        {
            var neighbors = Enumerable.Range(k + 1, n - k - 1).Where(i => pattern[k * n + i]).ToArray();
            count += 2 * neighbors.Length;
            foreach (int i in neighbors)
                foreach (int j in neighbors) pattern[i * n + j] = true;
        }
        return count;
    }
}
