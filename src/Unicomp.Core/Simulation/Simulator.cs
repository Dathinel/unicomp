namespace Unicomp.Core.Simulation;

/// <summary>Análisis nodal modificado propio: paso fijo, Newton-Raphson con recorte de paso y LU densa.</summary>
public sealed class Simulator
{
    private readonly List<Element> _elements = [];
    private readonly int _externalNodes;
    private int _internalNodes;
    private int _branches;
    private bool _hasNonlinear;
    private double _lastDt = -1;
    private DenseLu? _lu;
    private readonly Stamper _s = new();
    private double[] _work = [];
    private bool _singular;

    internal bool MatrixDirty = true;
    private bool _structureDirty = true;

    public IntegrationMethod Method { get; set; } = IntegrationMethod.BackwardEuler;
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
        _lu = new DenseLu(size);
        _structureDirty = false;
        MatrixDirty = true;
    }

    /// <summary>Avanza el circuito dt segundos. Si Newton no converge, reparte el paso en mitades (hasta <see cref="MaxSubdivisions"/> veces); <see cref="Converged"/> dice si todas las partes convergieron.</summary>
    public void Step(double dt)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(dt);
        _s.Mode = AnalysisMode.Transient;
        _allConverged = true;
        Step(dt, 0);
        Converged = _allConverged;
    }

    private bool _allConverged;

    /// <summary>Cuántas veces se puede partir por la mitad un paso que no converge (0 = paso fijo estricto).</summary>
    public int MaxSubdivisions { get; set; } = 6;

    private void Step(double dt, int depth)
    {
        if (_structureDirty) Rebuild();
        double[]? saved = depth < MaxSubdivisions && _hasNonlinear ? (double[])_s.X.Clone() : null;
        _s.Dt = dt;
        _s.Time = Time + dt;
        if (dt != _lastDt) { MatrixDirty = true; _lastDt = dt; }
        Solve();
        if (!Converged && saved is not null)
        {
            saved.CopyTo(_s.X, 0);
            Step(dt / 2, depth + 1);
            Step(dt / 2, depth + 1);
            return;
        }
        _allConverged &= Converged;
        foreach (var e in _elements) e.Accept(_s);
        Time += dt;
    }

    /// <summary>Óhmetro: resistencia entre a y b con las fuentes apagadas, C abiertos y L en corto.</summary>
    public double MeasureResistance(int a, int b)
    {
        if (_structureDirty) Rebuild();
        if (_s.Size == 0) return a == b ? 0 : double.PositiveInfinity;
        var saved = (double[])_s.X.Clone();
        double time = _s.Time, dt = _s.Dt;
        _s.Mode = AnalysisMode.Resistance;
        _s.Dt = 1;
        MatrixDirty = true;
        const double test = 1e-3;
        Solve(() => _s.CurrentFlow(b, a, test));
        double r = _singular ? double.NaN : Voltage(a, b) / test;
        saved.CopyTo(_s.X, 0);
        _s.Mode = AnalysisMode.Transient;
        _s.Time = time;
        _s.Dt = dt;
        MatrixDirty = true;
        return r;
    }

    private bool AnyLimited()
    {
        foreach (var e in _elements) if (e.Limited) return true;
        return false;
    }

    private void Stamp(Action? extraRhs)
    {
        Array.Clear(_s.Matrix);
        Array.Clear(_s.Rhs);
        foreach (var e in _elements) e.StampMatrix(_s);
        int size = _s.Size;
        for (int i = 0; i < _externalNodes - 1 + _internalNodes; i++) _s.Matrix[i * size + i] += Gmin;
        foreach (var e in _elements) e.StampRhs(_s);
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

    private void Solve(Action? extraRhs = null)
    {
        if (_structureDirty) Rebuild();
        int size = _s.Size;
        if (size == 0) { Converged = true; return; }
        _singular = false;
        if (!_hasNonlinear)
        {
            if (MatrixDirty)
            {
                Stamp(extraRhs);
                if (!_lu!.Factor(_s.Matrix)) { Singular(); return; }
                MatrixDirty = false;
            }
            else
            {
                Array.Clear(_s.Rhs);
                foreach (var e in _elements) e.StampRhs(_s);
                extraRhs?.Invoke();
            }
            _s.Rhs.CopyTo(_s.X, 0);
            _lu!.Solve(_s.X);
            if (!Finite(_s.X)) { Singular(); return; }
            LastIterations = 1;
            Converged = true;
            return;
        }

        Converged = false;
        int voltages = _externalNodes - 1 + _internalNodes;
        var x = _work;
        int budget = MaxIterations;
        for (int it = 0; it < budget; it++)
        {
            LastIterations = it + 1;
            Stamp(extraRhs);
            bool limited = AnyLimited();
            if (!_lu!.Factor(_s.Matrix)) { Singular(); return; }
            _s.Rhs.CopyTo(x, 0);
            _lu.Solve(x);
            if (!Finite(x)) { Singular(); return; }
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
            if (maxDelta < Tolerance && !limited) { Converged = true; break; }
            // Una vuelta recortada solo acerca los nodos a una fuente lejana (1000 V a 10 V por vuelta): no gasta presupuesto, hasta doblarlo.
            if (clamped && budget < 2 * MaxIterations) budget++;
        }
        // Los sellos y el estado de los elementos quedan en la solución final.
        Stamp(extraRhs);
        MatrixDirty = true;
    }
}
