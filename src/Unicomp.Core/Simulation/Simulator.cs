// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

namespace Unicomp.Core.Simulation;

/// <summary>Análisis nodal modificado propio: paso fijo, Newton-Raphson con recorte de paso y LU densa o dispersa (<see cref="Solver"/>).</summary>
public sealed class Simulator
{
    private readonly List<Element> _elements = [];
    private readonly int _externalNodes;
    private int _internalNodes;
    private int _branches;
    private bool _hasNonlinear;
    private double _lastDt = -1;
    private DenseLu? _lu;
    private SparseLu? _sparse, _measure;
    private MnaSolver _solver = MnaSolver.Auto;
    private readonly Stamper _s = new();
    private double[] _work = [];
    // Solución al entrar en Solve (lo que queda si nada converge) y ancla móvil de la continuación.
    private double[] _entry = [];
    private double[] _anchor = [];
    private bool _singular;

    internal bool MatrixDirty = true;
    /// <summary>Sube cada vez que un elemento cambia de estado (Invalidate): el punto de operación repite hasta que se queda quieto.</summary>
    internal int StateVersion;
    private bool _structureDirty = true;

    public IntegrationMethod Method { get; set; } = IntegrationMethod.BackwardEuler;

    /// <summary>LU densa, dispersa o según el tamaño (por omisión); cambiarla rearma la matriz.</summary>
    public MnaSolver Solver
    {
        get => _solver;
        set
        {
            if (_solver == value) return;
            _solver = value;
            _structureDirty = true;
        }
    }

    /// <summary>Con <see cref="MnaSolver.Auto"/>, incógnitas a partir de las que la LU dispersa gana a la densa (experimentos.md, «F4. MNA disperso»).</summary>
    public static int SparseThreshold { get; set; } = 20;

    /// <summary>La factorización del último rearme es la dispersa.</summary>
    public bool IsSparse => _sparse is not null;

    /// <summary>Incógnitas del sistema (tensiones de nodo, nodos internos y corrientes de rama) tras el último rearme.</summary>
    public int Unknowns => _s.Size;

    /// <summary>Entradas no nulas de A, L y U de la última factorización dispersa (null en densa).</summary>
    public (int A, int L, int U)? SparseNonzeros => _sparse?.Nonzeros;
    public int MaxIterations { get; set; } = 100;
    /// <summary>Recorte del paso de Newton sobre las tensiones de nodo (V); las uniones PN además se limitan solas.</summary>
    public double MaxVoltageStep { get; set; } = 10;
    /// <summary>Tolerancia relativa de Newton sobre cada incógnita (SPICE usa 1e-3).</summary>
    public double Tolerance { get; set; } = 1e-4;
    /// <summary>Conductancia mínima de cada nodo a tierra para que ningún nodo quede flotando.</summary>
    public double Gmin { get; set; } = 1e-12;

    public double Time { get; private set; }
    public bool Converged { get; private set; } = true;
    public int LastIterations { get; private set; }
    public IReadOnlyList<Element> Elements => _elements;

    /// <param name="nodeCount">Número de nodos incluida la tierra (nodo 0).</param>
    public Simulator(int nodeCount)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(nodeCount, 1);
        _externalNodes = nodeCount;
    }

    public T Add<T>(T element) where T : Element
    {
        foreach (int n in element.Nodes)
        {
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(n, _externalNodes, nameof(element));
            ArgumentOutOfRangeException.ThrowIfNegative(n, nameof(element));
        }
        _elements.Add(element);
        _structureDirty = true;
        MatrixDirty = true;
        return element;
    }

    /// <summary>Tensión del nodo respecto a tierra (V). Un nodo que no existe es una violación de contrato: se señala, no devuelve 0.</summary>
    public double Voltage(int node)
    {
        if (node < 0 || node >= _externalNodes)
        {
            throw new ArgumentOutOfRangeException(nameof(node), node, $"El circuito tiene {_externalNodes} nodos (0 a {_externalNodes - 1}).");
        }

        return node == 0 || _s.X.Length == 0 ? 0 : _s.X[node - 1];
    }

    /// <summary>Tensión entre dos nodos (V).</summary>
    public double Voltage(int a, int b) => Voltage(a) - Voltage(b);

    private void Rebuild()
    {
        _internalNodes = 0;
        _branches = 0;
        _hasNonlinear = false;
        int branchBase = _externalNodes - 1;
        foreach (var e in _elements) branchBase += e.InternalNodeCount;
        int node = _externalNodes;
        int branch = branchBase;
        foreach (var e in _elements)
        {
            e.Bind(this, node, branch);
            node += e.InternalNodeCount;
            branch += e.BranchCount;
            _internalNodes += e.InternalNodeCount;
            _branches += e.BranchCount;
            _hasNonlinear |= e.IsNonlinear;
        }
        int size = _externalNodes - 1 + _internalNodes + _branches;
        var x = new double[size];
        Array.Copy(_s.X, x, Math.Min(_s.X.Length, size));
        _s.X = x;
        _s.Size = size;
        _s.Matrix = new double[size * size];
        _s.Rhs = new double[size];
        _work = new double[size];
        _entry = new double[size];
        _anchor = new double[size];
        bool sparse = _solver == MnaSolver.Sparse || (_solver == MnaSolver.Auto && size >= SparseThreshold);
        _lu = sparse ? null : new DenseLu(size);
        _sparse = sparse ? new SparseLu(size) : null;
        _measure = sparse ? new SparseLu(size) : null;
        _s.Mask = sparse ? new bool[size * size] : null;
        _s.Pattern = [];
        _s.PatternVersion++;
        _structureDirty = false;
        MatrixDirty = true;
    }

    /// <summary>Punto de operación en continua (el .op de SPICE): condensadores abiertos, bobinas en corto y las fuentes en su valor del instante actual. Deja en esa solución el estado de C y L y el de los elementos que conmutan al aceptar el paso (latches, relés, recortes), repitiendo hasta que ninguno cambie; un oscilador no tiene punto fijo y se queda con la última vuelta. Sin llamarlo, el transitorio arranca de cero. Devuelve si convergió; si no, las tensiones quedan como estaban.</summary>
    public bool OperatingPoint()
    {
        if (_structureDirty) Rebuild();
        _s.Mode = AnalysisMode.OperatingPoint;
        _s.Dt = 0;
        _s.Time = Time;
        for (int round = 0; round < 20; round++)
        {
            MatrixDirty = true;
            Solve();
            if (!Converged) break;
            int version = StateVersion;
            foreach (var e in _elements) e.Accept(_s);
            if (StateVersion == version) break;
        }
        _s.Mode = AnalysisMode.Transient;
        MatrixDirty = true;
        _lastDt = -1;
        return Converged;
    }

    /// <summary>Avanza el circuito dt segundos. Si Newton no converge ni de un salto ni por continuación, reparte el paso en mitades (hasta <see cref="MaxSubdivisions"/> veces); <see cref="Converged"/> dice si todas las partes convergieron. Un tramo que no converge deja las tensiones del anterior, nunca un iterado a medias.</summary>
    public void Step(double dt)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(dt);
        _s.Mode = AnalysisMode.Transient;
        _allConverged = true;
        StepIterations = 0;
        Step(dt, 0);
        Converged = _allConverged;
    }

    private bool _allConverged;

    /// <summary>Vueltas de Newton que puede gastar un Step entre todos sus tramos; pasado ese tope los tramos que queden se dan por no convergidos sin intentarlo, para que un circuito sin solución no retenga el hilo.</summary>
    public int MaxStepIterations { get; set; } = 4000;
    /// <summary>Vueltas de Newton gastadas en el último Step.</summary>
    public int StepIterations { get; private set; }

    /// <summary>Cuántas veces se puede partir por la mitad un paso que no converge (0 = paso fijo estricto).</summary>
    public int MaxSubdivisions { get; set; } = 6;

    private void Step(double dt, int depth)
    {
        if (_structureDirty) Rebuild();
        _s.Dt = dt;
        _s.Time = Time + dt;
        if (dt != _lastDt) { MatrixDirty = true; _lastDt = dt; }
        Solve();
        if (!Converged && depth < MaxSubdivisions && _hasNonlinear)
        {
            Step(dt / 2, depth + 1);
            Step(dt / 2, depth + 1);
            return;
        }
        _allConverged &= Converged;
        foreach (var e in _elements) e.Accept(_s);
        Time += dt;
    }

    /// <summary>Óhmetro: resistencia entre a y b con las fuentes apagadas, C abiertos y L en corto. Se mide en pequeña señal alrededor de 0 V (una sola solución lineal): las uniones sin polarizar no conducen, como ante la tensión de prueba de un óhmetro real, y la lectura no tiene tope.</summary>
    /// <param name="a">Un extremo (nodo).</param>
    /// <param name="b">El otro extremo (nodo).</param>
    /// <param name="shortSources">Las fuentes de tensión en corto: la resistencia que ve un nodo hasta la masa de alterna (el pull-up de un bus a su riel), no la de un óhmetro con el circuito apagado.</param>
    public double MeasureResistance(int a, int b, bool shortSources = false)
    {
        if (_structureDirty) Rebuild();
        if (_s.Size == 0) return a == b ? 0 : double.PositiveInfinity;
        var saved = (double[])_s.X.Clone();
        double time = _s.Time, dt = _s.Dt;
        _s.Mode = AnalysisMode.Resistance;
        _s.ShortSources = shortSources;
        _s.Dt = 1;
        const double test = 1e-3;
        Array.Clear(_s.X);
        Stamp(() => _s.CurrentFlow(b, a, test), 0);
        _singular = !Factor(measure: true);
        if (!_singular)
        {
            _s.Rhs.CopyTo(_s.X, 0);
            SolveLinear(_s.X, measure: true);
            _singular = !Finite(_s.X);
        }
        double r = _singular ? double.NaN : Voltage(a, b) / test;
        saved.CopyTo(_s.X, 0);
        _s.Mode = AnalysisMode.Transient;
        _s.ShortSources = false;
        _s.Time = time;
        _s.Dt = dt;
        MatrixDirty = true;
        return r;
    }

    // El óhmetro factoriza con su propia LU dispersa: así la de la marcha solo ve los pasos y su refactorización (con los
    // pivotes de la vez anterior) da lo mismo midan o no por el camino, como la densa. Sin eso la traza dependía de los tramos.
    private bool Factor(bool measure = false) => (measure ? _measure : _sparse) is { } sparse ? sparse.Factor(_s) : _lu!.Factor(_s.Matrix);

    private void SolveLinear(Span<double> b, bool measure = false)
    {
        if ((measure ? _measure : _sparse) is { } sparse) sparse.Solve(b);
        else _lu!.Solve(b);
    }

    private bool AnyLimited()
    {
        foreach (var e in _elements) if (e.Limited) return true;
        return false;
    }

    /// <summary>Con hold &gt; 0 cada nodo queda además sujeto con esa conductancia a su tensión del ancla (continuación).</summary>
    private void Stamp(Action? extraRhs, double hold)
    {
        _s.ClearMatrix();
        Array.Clear(_s.Rhs);
        foreach (var e in _elements) e.StampMatrix(_s);
        int voltages = _externalNodes - 1 + _internalNodes;
        for (int i = 0; i < voltages; i++) _s.Add(i, i, Gmin + hold);
        foreach (var e in _elements) e.StampRhs(_s);
        if (hold > 0) for (int i = 0; i < voltages; i++) _s.Rhs[i] += hold * _anchor[i];
        extraRhs?.Invoke();
    }

    /// <summary>Matriz singular (fuentes ideales en paralelo o en lazo) o tan mal condicionada que la LU no da números (un condensador enorme entre nodos al aire frente a Gmin): no hay solución que publicar. Todo a cero y sin converger, nunca NaN ni infinito, que además envenenarían el estado de C y L.</summary>
    private void Singular()
    {
        Array.Clear(_s.X);
        _singular = true;
        Converged = false;
    }

    private static bool Finite(ReadOnlySpan<double> x)
    {
        foreach (double v in x) if (!double.IsFinite(v)) return false;
        return true;
    }

    private void Solve()
    {
        if (_structureDirty) Rebuild();
        int size = _s.Size;
        if (size == 0) { Converged = true; return; }
        _singular = false;
        if (!_hasNonlinear)
        {
            if (MatrixDirty)
            {
                Stamp(null, 0);
                if (!Factor()) { Singular(); return; }
                MatrixDirty = false;
            }
            else
            {
                Array.Clear(_s.Rhs);
                foreach (var e in _elements) e.StampRhs(_s);
            }
            _s.Rhs.CopyTo(_s.X, 0);
            SolveLinear(_s.X);
            if (!Finite(_s.X)) { Singular(); return; }
            LastIterations = 1;
            Converged = true;
            return;
        }

        LastIterations = 0;
        if (StepIterations > MaxStepIterations) { Converged = false; return; }
        _s.X.CopyTo(_entry, 0);
        if (!Newton(0, MaxIterations) && !_singular && !Continuation())
        {
            _entry.CopyTo(_s.X, 0);
            Converged = false;
        }
        StepIterations += LastIterations;
        // Los sellos y el estado de los elementos quedan en la solución final.
        Stamp(null, 0);
        MatrixDirty = true;
    }

    /// <summary>Continuación en pseudo-tiempo cuando Newton no llega de un salto: un disparador regenerativo sin capacidades cambia de rama y no hay camino continuo en la solución, pero sí en el tiempo. Cada nodo se sujeta con una conductancia a la solución anterior y se va soltando: es Euler implícito con la misma capacidad en todos los nodos y pasos de pseudo-tiempo crecientes, así que acaba en el equilibrio estable al que iría el circuito real.</summary>
    private bool Continuation()
    {
        _entry.CopyTo(_s.X, 0);
        _entry.CopyTo(_anchor, 0);
        double hold = 1e-2;
        // Paso de pseudo-tiempo adaptativo: crece (se suelta) solo si Newton llegó en pocas vueltas y encoge si no llegó; así cruza despacio el tramo regenerativo.
        for (int n = 0; n < 300 && hold > 1e-11; n++)
        {
            int before = LastIterations;
            if (Newton(hold, 20))
            {
                _s.X.CopyTo(_anchor, 0);
                if (LastIterations - before <= 6) hold /= 4;
                continue;
            }
            if (_singular || hold > 1e3) return false;
            _anchor.CopyTo(_s.X, 0);
            hold *= 4;
        }
        return hold <= 1e-11 && Newton(0, 50);
    }

    private bool Newton(double hold, int maxIterations)
    {
        int size = _s.Size;
        Converged = false;
        int voltages = _externalNodes - 1 + _internalNodes;
        var x = _work;
        int budget = maxIterations, travel = maxIterations;
        for (int it = 0; it < budget; it++)
        {
            LastIterations++;
            Stamp(null, hold);
            // Las vueltas recortadas son el viaje hasta la fuente más lejana: caben las que hagan falta para llegar a ella.
            if (it == 0) for (int k = voltages; k < size; k++) travel = Math.Max(travel, (int)Math.Min(Math.Abs(_s.Rhs[k]) / MaxVoltageStep, 1e6));
            bool limited = AnyLimited();
            if (!Factor()) { Singular(); return false; }
            _s.Rhs.CopyTo(x, 0);
            SolveLinear(x);
            if (!Finite(x)) { Singular(); return false; }
            double maxDelta = 0;
            bool clamped = false;
            for (int i = 0; i < size; i++)
            {
                double d = x[i] - _s.X[i];
                if (i < voltages && Math.Abs(d) > MaxVoltageStep)
                {
                    d = Math.Clamp(d, -MaxVoltageStep, MaxVoltageStep);
                    clamped = true;
                }
                double scaled = Math.Abs(d) / (1 + Math.Abs(_s.X[i]));
                if (scaled > maxDelta) maxDelta = scaled;
                _s.X[i] += d;
            }
            if (maxDelta < Tolerance && !limited) { Converged = true; return true; }
            // Una vuelta recortada solo acerca los nodos a una fuente lejana (1000 V a 10 V por vuelta): no gasta presupuesto, hasta doblarlo.
            if (clamped && budget < maxIterations + travel) budget++;
        }
        return false;
    }
}
