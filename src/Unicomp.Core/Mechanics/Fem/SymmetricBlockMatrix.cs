// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

namespace Unicomp.Core.Mechanics.Fem;

/// <summary>
/// Matriz simétrica dispersa en CSR por bloques de 3 × 3 (un bloque por par de nodos), solo el triángulo superior (§5.2, ronda M4.2): por
/// fila de nodos, sus columnas ordenadas (la diagonal primero) y los 9 valores de cada bloque por filas. El producto por un vector va en
/// paralelo por tramos de filas: cada tramo escribe sus filas y deja la parte traspuesta (lo que el triángulo de abajo aportaría) en un
/// búfer propio que después se suma. Aritmética pura, sin reflexión: vale en AOT. <c>DenseLu</c> se queda para el MNA.
/// </summary>
public sealed class SymmetricBlockMatrix
{
    public SymmetricBlockMatrix(int[] rowStart, int[] columns)
    {
        ArgumentNullException.ThrowIfNull(rowStart);
        ArgumentNullException.ThrowIfNull(columns);
        RowStart = rowStart;
        Columns = columns;
        Values = new double[9 * columns.Length];
        int n = rowStart.Length - 1;
        int chunks = Math.Clamp(Environment.ProcessorCount, 1, Math.Max(1, n / 256));
        _chunks = new (int From, int To, int Last)[chunks];
        _buffers = new double[chunks][];
        for (int c = 0; c < chunks; c++)
        {
            int from = (int)((long)n * c / chunks), to = (int)((long)n * (c + 1) / chunks), last = to;
            for (int r = from; r < to; r++)
                for (int k = rowStart[r]; k < rowStart[r + 1]; k++) last = Math.Max(last, columns[k] + 1);
            _chunks[c] = (from, to, last);
            _buffers[c] = new double[3 * (last - from)];
        }
    }

    private readonly (int From, int To, int Last)[] _chunks;
    private readonly double[][] _buffers;

    public int[] RowStart { get; }
    public int[] Columns { get; }
    public double[] Values { get; }
    public int BlockRows => RowStart.Length - 1;
    public int Size => 3 * BlockRows;

    /// <summary>Valores no nulos de la matriz entera (los dos triángulos), como cuenta el diseño (≈ 45 por fila).</summary>
    public long FullNonZeros => 9L * (2 * Columns.Length - BlockRows);

    /// <summary>Bytes de la matriz guardada (valores, columnas e inicios de fila).</summary>
    public long Bytes => 8L * Values.Length + 4L * Columns.Length + 4L * RowStart.Length;

    /// <summary>El bloque (fila, columna) con columna ≥ fila: su posición en Columns, o −1.</summary>
    public int Find(int row, int column)
    {
        for (int k = RowStart[row]; k < RowStart[row + 1]; k++)
            if (Columns[k] == column) return k;
        return -1;
    }

    /// <summary>Suma <paramref name="block"/> (9 valores por filas) en el bloque (fila, columna); con columna &lt; fila suma su traspuesta en (columna, fila).</summary>
    public void Add(int row, int column, ReadOnlySpan<double> block)
    {
        bool transpose = column < row;
        if (transpose) (row, column) = (column, row);
        int k = Find(row, column);
        if (k < 0) throw new InvalidOperationException($"El bloque ({row}, {column}) no está en el patrón.");
        var v = Values.AsSpan(9 * k, 9);
        for (int a = 0; a < 3; a++)
            for (int b = 0; b < 3; b++) v[3 * a + b] += transpose ? block[3 * b + a] : block[3 * a + b];
    }

    /// <summary>y = A·x, en paralelo.</summary>
    public void Multiply(double[] x, double[] y)
    {
        ArgumentNullException.ThrowIfNull(x);
        ArgumentNullException.ThrowIfNull(y);
        Parallel.For(0, _chunks.Length, c => MultiplyChunk(c, x, y));
        // La parte traspuesta de cada tramo, sobre las filas que toca.
        Parallel.For(0, _chunks.Length, c =>
        {
            var (from, to, _) = _chunks[c];
            for (int other = 0; other < _chunks.Length; other++)
            {
                var (of, _, ol) = _chunks[other];
                int lo = Math.Max(from, of), hi = Math.Min(to, ol);
                var buffer = _buffers[other];
                for (int i = 3 * lo; i < 3 * hi; i++) y[i] += buffer[i - 3 * of];
            }
        });
    }

    private void MultiplyChunk(int c, double[] x, double[] y)
    {
        var (from, to, _) = _chunks[c];
        var buffer = _buffers[c];
        Array.Clear(buffer);
        int offset = 3 * from;
        for (int r = from; r < to; r++)
        {
            double x0 = x[3 * r], x1 = x[3 * r + 1], x2 = x[3 * r + 2];
            double y0 = 0, y1 = 0, y2 = 0;
            for (int k = RowStart[r]; k < RowStart[r + 1]; k++)
            {
                int col = Columns[k];
                int v = 9 * k;
                double c0 = x[3 * col], c1 = x[3 * col + 1], c2 = x[3 * col + 2];
                y0 += Values[v] * c0 + Values[v + 1] * c1 + Values[v + 2] * c2;
                y1 += Values[v + 3] * c0 + Values[v + 4] * c1 + Values[v + 5] * c2;
                y2 += Values[v + 6] * c0 + Values[v + 7] * c1 + Values[v + 8] * c2;
                if (col == r) continue;
                int o = 3 * col - offset;
                buffer[o] += Values[v] * x0 + Values[v + 3] * x1 + Values[v + 6] * x2;
                buffer[o + 1] += Values[v + 1] * x0 + Values[v + 4] * x1 + Values[v + 7] * x2;
                buffer[o + 2] += Values[v + 2] * x0 + Values[v + 5] * x1 + Values[v + 8] * x2;
            }

            y[3 * r] = y0;
            y[3 * r + 1] = y1;
            y[3 * r + 2] = y2;
        }
    }

    /// <summary>El bloque diagonal de cada fila de nodos (9 valores).</summary>
    public ReadOnlySpan<double> Diagonal(int row)
    {
        int k = RowStart[row];
        if (k >= RowStart[row + 1] || Columns[k] != row) throw new InvalidOperationException($"La fila {row} no tiene su bloque diagonal.");
        return Values.AsSpan(9 * k, 9);
    }
}
