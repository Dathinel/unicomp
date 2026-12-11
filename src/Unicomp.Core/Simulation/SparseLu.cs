// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Runtime.InteropServices;

namespace Unicomp.Core.Simulation;

/// <summary>Qué factorización usa el MNA: densa, dispersa o la que convenga por tamaño (<see cref="Simulator.SparseThreshold"/>).</summary>
public enum MnaSolver { Auto, Dense, Sparse }

/// <summary>
/// LU dispersa para el MNA (diseno-micros-fisica.md §8.2): orden de columnas por mínimo grado sobre el patrón de A+Aᵀ, calculado
/// solo cuando el patrón cambia (al rearmar el circuito), y en cada paso la factorización numérica de Gilbert y Peierls
/// (izquierda a derecha, cada columna por un recorrido en profundidad de su alcance) con pivoteo parcial que prefiere la
/// diagonal (umbral 0,001, como KLU) porque las filas de rama de las fuentes tienen la diagonal a cero. Resuelve P·A·Q = L·U.
/// </summary>
internal sealed class SparseLu
{
    private const double PivotTolerance = 1e-3;
    private readonly int _n;
    // Patrón de A en columnas (CSC) y de dónde sale cada valor en la matriz densa del Stamper.
    private int[] _ap = [], _ai = [], _source = [];
    private double[] _ax = [];
    private int[] _q = [];
    // L (diagonal 1 explícita, la primera de cada columna) y U (la diagonal, la última de cada columna).
    private int[] _lp, _up, _li = new int[16], _ui = new int[16];
    private double[] _lx = new double[16], _ux = new double[16];
    private readonly int[] _pinv, _xi, _stack, _pstack, _mark;
    private readonly double[] _x;
    private int _stamp;

    public SparseLu(int n)
    {
        _n = n;
        _lp = new int[n + 1];
        _up = new int[n + 1];
        _pinv = new int[n];
        _xi = new int[n];
        _stack = new int[n];
        _pstack = new int[n];
        _mark = new int[n];
        _x = new double[n];
    }

    /// <summary>Entradas no nulas de A, de L y de U tras la última factorización (para medir el relleno).</summary>
    public (int A, int L, int U) Nonzeros => (_ap.Length > 0 ? _ap[_n] : 0, _lp[_n], _up[_n]);

    /// <summary>Veces que se ha calculado el orden (una por cambio de patrón).</summary>
    public int Orderings { get; private set; }

    /// <summary>Factoriza la matriz del Stamper; falso si es singular.</summary>
    public bool Factor(Stamper s)
    {
        if (s.PatternVersion != _version || _ap.Length == 0)
        {
            Analyze(s);
            _factored = false;
        }
        var m = s.Matrix;
        for (int p = 0; p < _ax.Length; p++) _ax[p] = m[_source[p]];
        // Con el patrón y los pivotes de la vez anterior basta con rehacer los números (como klu_refactor); si un pivote
        // se queda pequeño frente a su columna, se vuelve a pivotar.
        if (_factored && Refactor())
        {
            Refactorizations++;
            return true;
        }
        _factored = Numeric();
        return _factored;
    }

    private bool _factored;
    private int _version = -1;

    /// <summary>Factorizaciones que reutilizaron los pivotes (menos las que tuvieron que volver a pivotar).</summary>
    public int Refactorizations { get; private set; }

    /// <summary>Rehace L y U con su patrón y sus pivotes: solo las cuentas, sin recorridos ni búsqueda de pivote.</summary>
    private bool Refactor()
    {
        int n = _n;
        var x = _x;
        for (int k = 0; k < n; k++)
        {
            int col = _q[k];
            for (int p = _up[k]; p < _up[k + 1]; p++) x[_ui[p]] = 0;
            for (int p = _lp[k]; p < _lp[k + 1]; p++) x[_li[p]] = 0;
            for (int p = _ap[col]; p < _ap[col + 1]; p++) x[_pinv[_ai[p]]] = _ax[p];
            int last = _up[k + 1] - 1;
            for (int p = _up[k]; p < last; p++)
            {
                int j = _ui[p];
                double xj = x[j];
                _ux[p] = xj;
                if (xj == 0) continue;
                for (int q = _lp[j] + 1; q < _lp[j + 1]; q++) x[_li[q]] -= _lx[q] * xj;
            }
            double pivot = x[k], largest = Math.Abs(pivot);
            for (int p = _lp[k] + 1; p < _lp[k + 1]; p++) largest = Math.Max(largest, Math.Abs(x[_li[p]]));
            if (pivot == 0 || !double.IsFinite(pivot) || Math.Abs(pivot) < PivotTolerance * largest)
            {
                Array.Clear(x);
                return false;
            }
            _ux[last] = pivot;
            for (int p = _lp[k] + 1; p < _lp[k + 1]; p++) _lx[p] = x[_li[p]] / pivot;
        }
        Array.Clear(x);
        return true;
    }

    /// <summary>Patrón en CSC y orden de mínimo grado de A+Aᵀ.</summary>
    private void Analyze(Stamper s)
    {
        int n = _n;
        var pattern = CollectionsMarshal.AsSpan(s.Pattern);
        int nz = pattern.Length;
        _ap = new int[n + 1];
        _ai = new int[nz];
        _source = new int[nz];
        _ax = new double[nz];
        foreach (int index in pattern) _ap[index % n + 1]++;
        for (int j = 0; j < n; j++) _ap[j + 1] += _ap[j];
        var next = _ap[..n];
        // Por columna y, dentro de cada una, por fila (el patrón llega por orden de aparición).
        var sorted = pattern.ToArray();
        Array.Sort(sorted, (a, b) => a % n != b % n ? (a % n).CompareTo(b % n) : a.CompareTo(b));
        foreach (int index in sorted)
        {
            int p = next[index % n]++;
            _ai[p] = index / n;
            _source[p] = index;
        }
        _q = MinimumDegree.Order(n, _ap, _ai);
        _version = s.PatternVersion;
        Orderings++;
    }

    private bool Numeric()
    {
        int n = _n;
        int lnz = 0, unz = 0;
        Array.Fill(_pinv, -1);
        var x = _x;
        for (int k = 0; k < n; k++)
        {
            _lp[k] = lnz;
            _up[k] = unz;
            Grow(ref _li, ref _lx, lnz + n);
            Grow(ref _ui, ref _ux, unz + n);
            int col = _q[k];
            int top = Reach(col);
            for (int p = top; p < n; p++) x[_xi[p]] = 0;
            for (int p = _ap[col]; p < _ap[col + 1]; p++) x[_ai[p]] = _ax[p];
            // x = L \ A(:, col) sobre el alcance, en orden topológico.
            for (int px = top; px < n; px++)
            {
                int j = _xi[px], jj = _pinv[j];
                if (jj < 0) continue;
                double xj = x[j];
                if (xj == 0) continue;
                for (int p = _lp[jj] + 1; p < _lp[jj + 1]; p++) x[_li[p]] -= _lx[p] * xj;
            }
            int ipiv = -1;
            double best = -1;
            for (int p = top; p < n; p++)
            {
                int i = _xi[p];
                if (_pinv[i] < 0)
                {
                    double t = Math.Abs(x[i]);
                    if (t > best) { best = t; ipiv = i; }
                }
                else
                {
                    _ui[unz] = _pinv[i];
                    _ux[unz++] = x[i];
                }
            }
            if (ipiv < 0 || best <= 0 || !double.IsFinite(best))
            {
                // Sin dejar restos en x: la próxima factorización solo limpia su propio alcance.
                Array.Clear(x);
                return false;
            }
            // La diagonal solo si está en el alcance de la columna (si no, x[col] no es de esta columna).
            if (_pinv[col] < 0 && _mark[col] == _stamp && Math.Abs(x[col]) >= best * PivotTolerance) ipiv = col;
            double pivot = x[ipiv];
            _ui[unz] = k;
            _ux[unz++] = pivot;
            _pinv[ipiv] = k;
            _li[lnz] = ipiv;
            _lx[lnz++] = 1;
            for (int p = top; p < n; p++)
            {
                int i = _xi[p];
                if (_pinv[i] < 0)
                {
                    _li[lnz] = i;
                    _lx[lnz++] = x[i] / pivot;
                }
                x[i] = 0;
            }
        }
        _lp[n] = lnz;
        _up[n] = unz;
        for (int p = 0; p < lnz; p++) _li[p] = _pinv[_li[p]];
        return true;
    }

    /// <summary>Filas que alcanza la columna <paramref name="col"/> de A por el grafo de L, en orden topológico en _xi[top..n).</summary>
    private int Reach(int col)
    {
        int n = _n, top = n;
        if (++_stamp == int.MaxValue)
        {
            Array.Clear(_mark);
            _stamp = 1;
        }
        for (int p = _ap[col]; p < _ap[col + 1]; p++)
            if (_mark[_ai[p]] != _stamp) top = Dfs(_ai[p], top);
        return top;
    }

    private int Dfs(int start, int top)
    {
        int head = 0;
        _stack[0] = start;
        var pstack = _pstack;
        while (head >= 0)
        {
            int j = _stack[head], jj = _pinv[j];
            if (_mark[j] != _stamp)
            {
                _mark[j] = _stamp;
                pstack[head] = jj < 0 ? 0 : _lp[jj] + 1;
            }
            bool done = true;
            int end = jj < 0 ? 0 : _lp[jj + 1];
            for (int p = pstack[head]; p < end; p++)
            {
                int i = _li[p];
                if (_mark[i] == _stamp) continue;
                pstack[head] = p;
                _stack[++head] = i;
                done = false;
                break;
            }
            if (done)
            {
                head--;
                _xi[--top] = j;
            }
        }
        return top;
    }

    /// <summary>Resuelve A·x = b en sitio sobre <paramref name="b"/>.</summary>
    public void Solve(Span<double> b)
    {
        int n = _n;
        var x = _x;
        for (int i = 0; i < n; i++) x[_pinv[i]] = b[i];
        for (int j = 0; j < n; j++)
        {
            double xj = x[j];
            if (xj == 0) continue;
            for (int p = _lp[j] + 1; p < _lp[j + 1]; p++) x[_li[p]] -= _lx[p] * xj;
        }
        for (int j = n - 1; j >= 0; j--)
        {
            int last = _up[j + 1] - 1;
            double xj = x[j] /= _ux[last];
            if (xj == 0) continue;
            for (int p = _up[j]; p < last; p++) x[_ui[p]] -= _ux[p] * xj;
        }
        for (int k = 0; k < n; k++) b[_q[k]] = x[k];
        Array.Clear(x);
    }

    private static void Grow(ref int[] index, ref double[] value, int need)
    {
        if (index.Length >= need) return;
        int size = Math.Max(need, index.Length * 2);
        Array.Resize(ref index, size);
        Array.Resize(ref value, size);
    }
}

/// <summary>
/// Orden de mínimo grado (Markowitz simétrico) sobre el grafo de A+Aᵀ: en cada paso se elimina el nodo de menor grado (el de
/// menor índice si empatan, para que sea determinista) y sus vecinos quedan unidos entre sí. Es el grado exacto que AMD
/// aproxima para ir más rápido; con los cientos o pocos miles de incógnitas de un montaje se calcula en milisegundos y solo
/// al rearmar. shortcut: grafo de eliminación explícito, O(n·d²); pasar a AMD con grafo cociente si un montaje llega a 10⁴ nodos.
/// </summary>
internal static class MinimumDegree
{
    public static int[] Order(int n, int[] ap, int[] ai)
    {
        var adjacent = new HashSet<int>[n];
        for (int i = 0; i < n; i++) adjacent[i] = [];
        for (int j = 0; j < n; j++)
            for (int p = ap[j]; p < ap[j + 1]; p++)
            {
                int i = ai[p];
                if (i == j) continue;
                adjacent[i].Add(j);
                adjacent[j].Add(i);
            }
        var queue = new SortedSet<(int Degree, int Node)>();
        for (int i = 0; i < n; i++) queue.Add((adjacent[i].Count, i));
        var order = new int[n];
        var done = new bool[n];
        for (int k = 0; k < n; k++)
        {
            var (_, v) = queue.Min;
            queue.Remove(queue.Min);
            order[k] = v;
            done[v] = true;
            var neighbors = adjacent[v].ToArray();
            foreach (int a in neighbors)
            {
                queue.Remove((adjacent[a].Count, a));
                adjacent[a].Remove(v);
            }
            for (int x = 0; x < neighbors.Length; x++)
                for (int y = x + 1; y < neighbors.Length; y++)
                {
                    adjacent[neighbors[x]].Add(neighbors[y]);
                    adjacent[neighbors[y]].Add(neighbors[x]);
                }
            foreach (int a in neighbors) queue.Add((adjacent[a].Count, a));
            adjacent[v].Clear();
        }
        return order;
    }
}
