// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Diagnostics;

namespace Unicomp.Core.Mechanics.Fem;

/// <summary>Lo que dio un cálculo: desplazamientos (mm), tensiones por tetraedro y por nodo (MPa) y cómo fue el gradiente conjugado.</summary>
public sealed class FemSolution
{
    internal FemSolution(TetMesh mesh, double[] u, double[] tetStress, double[] nodeStress, int iterations, double residual, bool converged, TimeSpan assemble, TimeSpan solve, long matrixBytes, long nonZeros)
    {
        Mesh = mesh;
        Displacements = u;
        TetStress = tetStress;
        NodeStress = nodeStress;
        Iterations = iterations;
        Residual = residual;
        Converged = converged;
        AssembleTime = assemble;
        SolveTime = solve;
        MatrixBytes = matrixBytes;
        NonZeros = nonZeros;
        NodeVonMises = new double[mesh.NodeCount];
        NodeDisplacement = new double[mesh.NodeCount];
        for (int n = 0; n < mesh.NodeCount; n++)
        {
            NodeVonMises[n] = VonMises(nodeStress.AsSpan(6 * n, 6));
            NodeDisplacement[n] = Math.Sqrt(u[3 * n] * u[3 * n] + u[3 * n + 1] * u[3 * n + 1] + u[3 * n + 2] * u[3 * n + 2]);
        }
    }

    public TetMesh Mesh { get; }

    /// <summary>ux, uy, uz de cada nodo (mm).</summary>
    public double[] Displacements { get; }

    /// <summary>σxx, σyy, σzz, τxy, τyz, τzx de cada tetraedro (6 por vóxel, en el orden de <see cref="TetMesh.Kuhn"/>), en MPa.</summary>
    public double[] TetStress { get; }

    /// <summary>Las mismas seis componentes promediadas en cada nodo (los tetraedros que lo tocan).</summary>
    public double[] NodeStress { get; }

    public double[] NodeVonMises { get; }
    public double[] NodeDisplacement { get; }
    public int Iterations { get; }
    /// <summary>‖r‖/‖f‖ al terminar.</summary>
    public double Residual { get; }
    public bool Converged { get; }
    public TimeSpan AssembleTime { get; }
    public TimeSpan SolveTime { get; }
    public long MatrixBytes { get; }
    /// <summary>Valores no nulos de la matriz entera.</summary>
    public long NonZeros { get; }

    public static double VonMises(ReadOnlySpan<double> s)
    {
        double a = s[0] - s[1], b = s[1] - s[2], c = s[2] - s[0];
        return Math.Sqrt(0.5 * (a * a + b * b + c * c) + 3 * (s[3] * s[3] + s[4] * s[4] + s[5] * s[5]));
    }

    /// <summary>Tensiones principales de mayor a menor (valores propios del tensor simétrico).</summary>
    public static (double S1, double S2, double S3) Principal(ReadOnlySpan<double> s)
    {
        var m = new double[3, 3] { { s[0], s[3], s[5] }, { s[3], s[1], s[4] }, { s[5], s[4], s[2] } };
        var (values, _) = AssemblySolver.Eigen(m);
        var sorted = values.OrderByDescending(v => v).ToArray();
        return (sorted[0], sorted[1], sorted[2]);
    }

    /// <summary>La componente normal en la dirección unitaria d = (dx, dy, dz): dᵀ·σ·d (σ entre capas con d la de construcción).</summary>
    public static double Normal(ReadOnlySpan<double> s, double dx, double dy, double dz) =>
        s[0] * dx * dx + s[1] * dy * dy + s[2] * dz * dz + 2 * (s[3] * dx * dy + s[4] * dy * dz + s[5] * dz * dx);

    /// <summary>El desplazamiento interpolado en un punto (mm).</summary>
    public (double X, double Y, double Z) DisplacementAt(double x, double y, double z) =>
        (Mesh.Sample(Displacements, 3, 0, x, y, z), Mesh.Sample(Displacements, 3, 1, x, y, z), Mesh.Sample(Displacements, 3, 2, x, y, z));

    /// <summary>Von Mises interpolado en un punto (el de los nodos).</summary>
    public double VonMisesAt(double x, double y, double z) => Mesh.Sample(NodeVonMises, 1, 0, x, y, z);

    /// <summary>El nodo de mayor von Mises.</summary>
    public int WorstNode()
    {
        int best = 0;
        for (int n = 1; n < NodeVonMises.Length; n++)
            if (NodeVonMises[n] > NodeVonMises[best]) best = n;
        return best;
    }
}

/// <summary>
/// Un cálculo lineal elástico por elementos finitos (§5.2, rondas M4.2 y M4.3): tetraedros lineales de deformación constante,
/// K_e = V·Bᵀ·D·B con D isótropo (E, ν). Como todos los vóxeles son iguales, la rigidez de un vóxel (24 × 24, la suma de sus 6
/// tetraedros) se calcula una vez y se ensambla en cada uno por su fracción llena. Los apoyos quitan direcciones de un nodo (todas: empotrado; la normal:
/// apoyo deslizante) y se imponen proyectando el gradiente conjugado, que así no toca la matriz; un desplazamiento impuesto distinto de
/// cero (prueba de la parcela) pasa al lado derecho. Precondicionador multimalla (<see cref="Multigrid"/>) o, en mallas chicas, Jacobi por bloques de 3 × 3; tolerancia
/// ‖r‖/‖f‖ &lt; 1e-8 y como mucho 5000 iteraciones.
/// </summary>
// shortcut: tetraedro lineal, demasiado rígido en flexión (con 3 capas en el espesor la flecha sale 10–25 % corta); el bloqueo lo decide el nivel 1 hasta que haya tetraedros de 10 nodos.
public sealed class FemProblem
{
    public const double Tolerance = 1e-8;
    public const int MaxIterations = 5000;

    private readonly double[] _forces;
    private readonly double[] _prescribed;
    private readonly Dictionary<int, List<(double X, double Y, double Z)>> _fixed = [];

    public FemProblem(TetMesh mesh, double youngModulus, double poisson)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        if (!(youngModulus > 0)) throw new ArgumentOutOfRangeException(nameof(youngModulus), "E tiene que ser positivo.");
        if (!(poisson >= 0 && poisson < 0.5)) throw new ArgumentOutOfRangeException(nameof(poisson), "ν tiene que estar en [0; 0,5).");
        Mesh = mesh;
        E = youngModulus;
        Nu = poisson;
        _forces = new double[3 * mesh.NodeCount];
        _prescribed = new double[3 * mesh.NodeCount];
    }

    public TetMesh Mesh { get; }

    /// <summary>Precondicionar con multimalla (por defecto) o solo con Jacobi por bloques (las pruebas comparan los dos).</summary>
    internal bool UseMultigrid { get; set; } = true;

    public double E { get; }
    public double Nu { get; }

    /// <summary>Las fuerzas en cada nodo (N), 3 por nodo.</summary>
    public ReadOnlySpan<double> Forces => _forces;

    /// <summary>Nodos con algún apoyo.</summary>
    public int ConstrainedNodes => _fixed.Count;

    public void AddForce(int node, double fx, double fy, double fz)
    {
        _forces[3 * node] += fx;
        _forces[3 * node + 1] += fy;
        _forces[3 * node + 2] += fz;
    }

    /// <summary>Fija el nodo en todas las direcciones (con un desplazamiento impuesto, si se da).</summary>
    public void Fix(int node, double ux = 0, double uy = 0, double uz = 0)
    {
        _fixed[node] = [(1, 0, 0), (0, 1, 0), (0, 0, 1)];
        _prescribed[3 * node] = ux;
        _prescribed[3 * node + 1] = uy;
        _prescribed[3 * node + 2] = uz;
    }

    /// <summary>Fija solo la dirección (dx, dy, dz) del nodo (apoyo deslizante: la normal de la cara), sin moverla.</summary>
    public void FixDirection(int node, double dx, double dy, double dz)
    {
        if (!_fixed.TryGetValue(node, out var list)) _fixed[node] = list = [];
        if (list.Count >= 3) return;
        // Gram-Schmidt contra las ya fijas: el proyector queda bien aunque dos caras con normales cercanas compartan el nodo.
        foreach (var (x, y, z) in list)
        {
            double dot = dx * x + dy * y + dz * z;
            (dx, dy, dz) = (dx - dot * x, dy - dot * y, dz - dot * z);
        }

        double n = Math.Sqrt(dx * dx + dy * dy + dz * dz);
        if (n < 1e-6) return;
        list.Add((dx / n, dy / n, dz / n));
    }

    /// <summary>Peso propio: ρ·g·V/4 en cada nodo de cada tetraedro (ρ en kg/m³, g en m/s² en el marco de la pieza).</summary>
    public void AddSelfWeight(double density, double gx, double gy, double gz)
    {
        double share = density * 1e-9 * Mesh.H * Mesh.H * Mesh.H / 6 / 4;
        foreach (var tet in TetMesh.Kuhn)
            for (int v = 0; v < Mesh.Voxels.Length; v++)
            {
                double s = share * Mesh.Fractions[v];
                foreach (int c in tet) AddForce(Mesh.VoxelNodes[8 * v + c], s * gx, s * gy, s * gz);
            }
    }

    /// <summary>
    /// ¿Queda la pieza sujeta? Mira si algún movimiento rígido (3 traslaciones y 3 giros) no lo frena ningún apoyo: la matriz de 6 × 6 de lo
    /// que los apoyos frenan de cada uno tiene que ser definida positiva. Devuelve null o qué falta.
    /// </summary>
    public string? Unrestrained()
    {
        if (_fixed.Count == 0) return "no tiene ningún apoyo";
        double cx = 0, cy = 0, cz = 0;
        int n = Mesh.NodeCount;
        for (int i = 0; i < n; i++)
        {
            cx += Mesh.Nodes[3 * i];
            cy += Mesh.Nodes[3 * i + 1];
            cz += Mesh.Nodes[3 * i + 2];
        }

        (cx, cy, cz) = (cx / n, cy / n, cz / n);
        // Los giros, divididos por el tamaño de la pieza: así sus pivotes son adimensionales como los de las traslaciones y el umbral
        // relativo vale igual para una pieza de 1 mm que para una de 30 m.
        double size = 0;
        for (int i = 0; i < n; i++)
            size = Math.Max(size, Math.Abs(Mesh.Nodes[3 * i] - cx) + Math.Abs(Mesh.Nodes[3 * i + 1] - cy) + Math.Abs(Mesh.Nodes[3 * i + 2] - cz));
        if (size == 0) size = 1;
        var g = new double[6, 6];
        Span<double> modes = stackalloc double[18];
        foreach (var (node, dirs) in _fixed)
        {
            double x = (Mesh.Nodes[3 * node] - cx) / size, y = (Mesh.Nodes[3 * node + 1] - cy) / size, z = (Mesh.Nodes[3 * node + 2] - cz) / size;
            // Desplazamiento del nodo en cada modo: traslaciones y ω × r.
            ReadOnlySpan<double> m = [1, 0, 0, 0, 1, 0, 0, 0, 1, 0, -z, y, z, 0, -x, -y, x, 0];
            foreach (var (dx, dy, dz) in dirs)
            {
                for (int a = 0; a < 6; a++) modes[a] = m[3 * a] * dx + m[3 * a + 1] * dy + m[3 * a + 2] * dz;
                for (int a = 0; a < 6; a++)
                    for (int b = 0; b < 6; b++) g[a, b] += modes[a] * modes[b];
            }
        }

        // Cholesky con la escala de la diagonal: un pivote casi nulo es un movimiento libre.
        double scale = 0;
        for (int a = 0; a < 6; a++) scale = Math.Max(scale, g[a, a]);
        string[] names = ["moverse en x", "moverse en y", "moverse en z", "girar alrededor de x", "girar alrededor de y", "girar alrededor de z"];
        for (int a = 0; a < 6; a++)
        {
            double d = g[a, a];
            for (int k = 0; k < a; k++) d -= g[a, k] * g[a, k];
            if (d <= 1e-9 * scale) return "puede " + names[a] + " sin que nada la frene";
            d = Math.Sqrt(d);
            g[a, a] = d;
            for (int b = a + 1; b < 6; b++)
            {
                double s = g[b, a];
                for (int k = 0; k < a; k++) s -= g[b, k] * g[a, k];
                g[b, a] = s / d;
            }
        }

        return null;
    }

    /// <summary>Ensambla y resuelve. Si la pieza no está sujeta, lanza con lo que le falta.</summary>
    public FemSolution Solve(Progress.IOperationReporter? progress = null, CancellationToken cancel = default)
    {
        if (Unrestrained() is { } why) throw new InvalidOperationException("La pieza no está sujeta: " + why + ".");
        var clock = Stopwatch.StartNew();
        progress?.Phase("fem.ensamblar");
        var k = Assemble();
        var assemble = clock.Elapsed;
        clock.Restart();
        int dofs = k.Size;
        var projector = Projectors();
        // Lado derecho: f − K·g (g el desplazamiento impuesto), proyectado.
        var rhs = (double[])_forces.Clone();
        if (_prescribed.Any(v => v != 0))
        {
            var kg = new double[dofs];
            k.Multiply(_prescribed, kg);
            for (int i = 0; i < dofs; i++) rhs[i] -= kg[i];
        }

        Project(projector, rhs);
        Action<double[], double[]> precond;
        if (UseMultigrid && Multigrid.Build(Mesh, E, Nu, k, projector) is { } mg) precond = mg.Apply;
        else
        {
            var jacobi = Preconditioner(k, projector);
            precond = (r, z) =>
            {
                Apply(jacobi, r, z);
                Project(projector, z);
            };
        }
        var x = new double[dofs];
        progress?.Phase("fem.resolver");
        var (iterations, residual, converged) = ConjugateGradient(k, rhs, x, projector, precond, cancel, progress);
        for (int i = 0; i < dofs; i++) x[i] += _prescribed[i];
        var (tetStress, nodeStress) = Stresses(x);
        return new FemSolution(Mesh, x, tetStress, nodeStress, iterations, residual, converged, assemble, clock.Elapsed, k.Bytes, k.FullNonZeros);
    }

    /// <summary>D isótropo (Voigt: xx, yy, zz, xy, yz, zx, con γ = 2ε en las de cortante).</summary>
    private double[,] Elasticity() => Elasticity(E, Nu);

    private static double[,] Elasticity(double e, double nu)
    {
        double l = e * nu / ((1 + nu) * (1 - 2 * nu)), mu = e / (2 * (1 + nu));
        var d = new double[6, 6];
        for (int a = 0; a < 3; a++)
        {
            for (int b = 0; b < 3; b++) d[a, b] = l;
            d[a, a] = l + 2 * mu;
            d[a + 3, a + 3] = mu;
        }

        return d;
    }

    /// <summary>B (6 × 12) de cada tetraedro de Kuhn con paso h: gradientes de las funciones de forma, constantes en el elemento.</summary>
    internal static double[][,] TetB(double h)
    {
        var all = new double[6][,];
        for (int t = 0; t < 6; t++)
        {
            var tet = TetMesh.Kuhn[t];
            var p = tet.Select(TetMesh.Corner).Select(c => (c.X * h, c.Y * h, c.Z * h)).ToArray();
            // J con columnas p1−p0, p2−p0, p3−p0; las filas de J⁻¹ son los gradientes de N1..N3 y N0 = −(N1+N2+N3).
            var j = new double[3, 3];
            for (int c = 0; c < 3; c++)
            {
                j[0, c] = p[c + 1].Item1 - p[0].Item1;
                j[1, c] = p[c + 1].Item2 - p[0].Item2;
                j[2, c] = p[c + 1].Item3 - p[0].Item3;
            }

            var inv = Invert3(j);
            var grad = new double[4, 3];
            for (int a = 0; a < 3; a++)
                for (int c = 0; c < 3; c++)
                {
                    grad[a + 1, c] = inv[a, c];
                    grad[0, c] -= inv[a, c];
                }

            var b = new double[6, 12];
            for (int a = 0; a < 4; a++)
            {
                double gx = grad[a, 0], gy = grad[a, 1], gz = grad[a, 2];
                b[0, 3 * a] = gx;
                b[1, 3 * a + 1] = gy;
                b[2, 3 * a + 2] = gz;
                b[3, 3 * a] = gy;
                b[3, 3 * a + 1] = gx;
                b[4, 3 * a + 1] = gz;
                b[4, 3 * a + 2] = gy;
                b[5, 3 * a] = gz;
                b[5, 3 * a + 2] = gx;
            }

            all[t] = b;
        }

        return all;
    }

    internal static double[,] Invert3(double[,] m)
    {
        double a = m[0, 0], b = m[0, 1], c = m[0, 2], d = m[1, 0], e = m[1, 1], f = m[1, 2], g = m[2, 0], h = m[2, 1], i = m[2, 2];
        double det = a * (e * i - f * h) - b * (d * i - f * g) + c * (d * h - e * g);
        return new double[3, 3]
        {
            { (e * i - f * h) / det, (c * h - b * i) / det, (b * f - c * e) / det },
            { (f * g - d * i) / det, (a * i - c * g) / det, (c * d - a * f) / det },
            { (d * h - e * g) / det, (b * g - a * h) / det, (a * e - b * d) / det },
        };
    }

    /// <summary>Rigidez de un vóxel (24 × 24, por esquinas): la suma de V·Bᵀ·D·B de sus 6 tetraedros.</summary>
    internal double[,] VoxelStiffness() => VoxelStiffness(Mesh.H, E, Nu);

    private static double[,] VoxelStiffness(double h, double e, double nu)
    {
        double volume = h * h * h / 6;
        var d = Elasticity(e, nu);
        var bs = TetB(h);
        var kv = new double[24, 24];
        for (int t = 0; t < 6; t++)
        {
            var b = bs[t];
            var db = new double[6, 12];
            for (int r = 0; r < 6; r++)
                for (int c = 0; c < 12; c++)
                {
                    double s = 0;
                    for (int q = 0; q < 6; q++) s += d[r, q] * b[q, c];
                    db[r, c] = s;
                }

            var tet = TetMesh.Kuhn[t];
            for (int r = 0; r < 12; r++)
                for (int c = 0; c < 12; c++)
                {
                    double s = 0;
                    for (int q = 0; q < 6; q++) s += b[q, r] * db[q, c];
                    kv[3 * tet[r / 3] + r % 3, 3 * tet[c / 3] + c % 3] += volume * s;
                }
        }

        return kv;
    }

    /// <summary>
    /// El patrón y los valores. Dos esquinas de un vóxel comparten arista de un tetraedro de Kuhn si una domina a la otra (sus bits
    /// están contenidos): solo esos pares tienen bloque, y con la numeración de la retícula el de bits contenidos tiene el número menor.
    /// </summary>
    internal SymmetricBlockMatrix Assemble() => Assemble(Mesh, E, Nu);

    internal static SymmetricBlockMatrix Assemble(TetMesh mesh, double e, double nu)
    {
        int n = mesh.NodeCount;
        var cols = new int[8 * n];
        var count = new int[n];
        Array.Fill(cols, -1);
        var vn = mesh.VoxelNodes;
        for (int v = 0; v < mesh.Voxels.Length; v++)
            for (int a = 0; a < 8; a++)
                for (int b = 0; b < 8; b++)
                {
                    if ((a & b) != a) continue;
                    int row = vn[8 * v + a], col = vn[8 * v + b];
                    var slot = cols.AsSpan(8 * row, count[row]);
                    if (slot.IndexOf(col) >= 0) continue;
                    cols[8 * row + count[row]++] = col;
                }

        var rowStart = new int[n + 1];
        for (int r = 0; r < n; r++) rowStart[r + 1] = rowStart[r] + count[r];
        var columns = new int[rowStart[n]];
        for (int r = 0; r < n; r++)
        {
            var slot = cols.AsSpan(8 * r, count[r]);
            slot.Sort();
            slot.CopyTo(columns.AsSpan(rowStart[r]));
        }

        var k = new SymmetricBlockMatrix(rowStart, columns);
        var kv = VoxelStiffness(mesh.H, e, nu);
        Span<double> block = stackalloc double[9];
        for (int v = 0; v < mesh.Voxels.Length; v++)
            for (int a = 0; a < 8; a++)
                for (int b = 0; b < 8; b++)
                {
                    if ((a & b) != a) continue;
                    double f = mesh.Fractions[v];
                    for (int r = 0; r < 3; r++)
                        for (int c = 0; c < 3; c++) block[3 * r + c] = f * kv[3 * a + r, 3 * b + c];
                    int row = vn[8 * v + a], col = vn[8 * v + b];
                    int at = k.Find(row, col);
                    var target = k.Values.AsSpan(9 * at, 9);
                    for (int q = 0; q < 9; q++) target[q] += block[q];
                }

        return k;
    }

    /// <summary>El proyector I − Σ d·dᵀ de cada nodo con apoyo (9 valores).</summary>
    internal Dictionary<int, double[]> Projectors()
    {
        var p = new Dictionary<int, double[]>(_fixed.Count);
        foreach (var (node, dirs) in _fixed)
        {
            var m = new double[] { 1, 0, 0, 0, 1, 0, 0, 0, 1 };
            foreach (var (x, y, z) in dirs)
            {
                double[] d = [x, y, z];
                for (int a = 0; a < 3; a++)
                    for (int b = 0; b < 3; b++) m[3 * a + b] -= d[a] * d[b];
            }

            p[node] = m;
        }

        return p;
    }

    internal static void Project(Dictionary<int, double[]> projector, double[] v)
    {
        foreach (var (node, m) in projector)
        {
            double x = v[3 * node], y = v[3 * node + 1], z = v[3 * node + 2];
            v[3 * node] = m[0] * x + m[1] * y + m[2] * z;
            v[3 * node + 1] = m[3] * x + m[4] * y + m[5] * z;
            v[3 * node + 2] = m[6] * x + m[7] * y + m[8] * z;
        }
    }

    /// <summary>La inversa del bloque diagonal de cada nodo; en un nodo con apoyo, la del bloque proyectado P·K·P más (I − P), que sigue siendo invertible.</summary>
    internal static double[] Preconditioner(SymmetricBlockMatrix k, Dictionary<int, double[]> projector)
    {
        var inv = new double[9 * k.BlockRows];
        for (int r = 0; r < k.BlockRows; r++)
        {
            var d = new double[3, 3];
            var diag = k.Diagonal(r);
            for (int a = 0; a < 3; a++)
                for (int b = 0; b < 3; b++) d[a, b] = diag[3 * a + b];
            if (projector.TryGetValue(r, out var p))
            {
                var pm = new double[3, 3];
                for (int a = 0; a < 3; a++)
                    for (int b = 0; b < 3; b++) pm[a, b] = p[3 * a + b];
                var pkp = new double[3, 3];
                double scale = (d[0, 0] + d[1, 1] + d[2, 2]) / 3;
                for (int a = 0; a < 3; a++)
                    for (int b = 0; b < 3; b++)
                    {
                        double s = 0;
                        for (int c = 0; c < 3; c++)
                            for (int e = 0; e < 3; e++) s += pm[a, c] * d[c, e] * pm[e, b];
                        pkp[a, b] = s + ((a == b ? 1 : 0) - pm[a, b]) * scale;
                    }

                d = pkp;
            }

            var i3 = Invert3(d);
            for (int a = 0; a < 3; a++)
                for (int b = 0; b < 3; b++) inv[9 * r + 3 * a + b] = i3[a, b];
        }

        return inv;
    }

    private static (int Iterations, double Residual, bool Converged) ConjugateGradient(SymmetricBlockMatrix k, double[] f, double[] x, Dictionary<int, double[]> projector, Action<double[], double[]> precond, CancellationToken cancel, Progress.IOperationReporter? progress = null)
    {
        int n = f.Length;
        double fnorm = Math.Sqrt(Dot(f, f));
        if (fnorm == 0) return (0, 0, true);
        var r = (double[])f.Clone();
        var z = new double[n];
        var p = new double[n];
        var q = new double[n];
        precond(r, z);
        Array.Copy(z, p, n);
        double rz = Dot(r, z);
        int max = Math.Max(MaxIterations, 0);
        for (int it = 1; it <= max; it++)
        {
            if ((it & 15) == 0) cancel.ThrowIfCancellationRequested();
            k.Multiply(p, q);
            Project(projector, q);
            double pq = Dot(p, q);
            // También corta con NaN (un E o una carga infinitos) en lugar de dar 5000 vueltas.
            if (!(pq > 0)) return (it, Math.Sqrt(Dot(r, r)) / fnorm, false);
            double alpha = rz / pq;
            for (int i = 0; i < n; i++)
            {
                x[i] += alpha * p[i];
                r[i] -= alpha * q[i];
            }

            double res = Math.Sqrt(Dot(r, r)) / fnorm;
            // El avance del gradiente conjugado: cuántas cifras del residuo ya bajó de las que le faltan hasta la tolerancia.
            if (progress is not null && res > 0) progress.Advance(Math.Clamp(-Math.Log10(res) / -Math.Log10(Tolerance), 0, 1));
            if (res < Tolerance) return (it, res, true);
            precond(r, z);
            double next = Dot(r, z), beta = next / rz;
            // Un precondicionador que dejó de ser definido positivo rompe el gradiente conjugado: mejor parar y avisar que seguir.
            if (!(next > 0)) return (it, res, false);
            rz = next;
            for (int i = 0; i < n; i++) p[i] = z[i] + beta * p[i];
        }

        return (max, Math.Sqrt(Dot(r, r)) / fnorm, false);
    }

    internal static void Apply(double[] inv, double[] r, double[] z)
    {
        Parallel.For(0, Math.Max(1, Environment.ProcessorCount), c =>
        {
            int nodes = r.Length / 3, chunks = Math.Max(1, Environment.ProcessorCount);
            int from = (int)((long)nodes * c / chunks), to = (int)((long)nodes * (c + 1) / chunks);
            for (int node = from; node < to; node++)
            {
                int o = 9 * node;
                double a = r[3 * node], b = r[3 * node + 1], d = r[3 * node + 2];
                z[3 * node] = inv[o] * a + inv[o + 1] * b + inv[o + 2] * d;
                z[3 * node + 1] = inv[o + 3] * a + inv[o + 4] * b + inv[o + 5] * d;
                z[3 * node + 2] = inv[o + 6] * a + inv[o + 7] * b + inv[o + 8] * d;
            }
        });
    }

    private static double Dot(double[] a, double[] b)
    {
        double s = 0;
        for (int i = 0; i < a.Length; i++) s += a[i] * b[i];
        return s;
    }

    /// <summary>σ = D·B·u en cada tetraedro, y su media en cada nodo.</summary>
    private (double[] Tets, double[] Nodes) Stresses(double[] u)
    {
        var d = Elasticity();
        var bs = TetB(Mesh.H);
        // D·B de cada tetraedro, una vez.
        var dbs = new double[6][,];
        for (int t = 0; t < 6; t++)
        {
            var db = new double[6, 12];
            for (int r = 0; r < 6; r++)
                for (int c = 0; c < 12; c++)
                {
                    double s = 0;
                    for (int q = 0; q < 6; q++) s += d[r, q] * bs[t][q, c];
                    db[r, c] = s;
                }
            dbs[t] = db;
        }

        int voxels = Mesh.Voxels.Length;
        var tets = new double[36 * voxels];
        Parallel.For(0, voxels, v =>
        {
            Span<double> ue = stackalloc double[12];
            for (int t = 0; t < 6; t++)
            {
                var tet = TetMesh.Kuhn[t];
                for (int a = 0; a < 4; a++)
                {
                    int node = Mesh.VoxelNodes[8 * v + tet[a]];
                    ue[3 * a] = u[3 * node];
                    ue[3 * a + 1] = u[3 * node + 1];
                    ue[3 * a + 2] = u[3 * node + 2];
                }

                for (int r = 0; r < 6; r++)
                {
                    double s = 0;
                    for (int c = 0; c < 12; c++) s += dbs[t][r, c] * ue[c];
                    tets[36 * v + 6 * t + r] = s;
                }
            }
        });

        var nodes = new double[6 * Mesh.NodeCount];
        var hits = new int[Mesh.NodeCount];
        for (int v = 0; v < voxels; v++)
            for (int t = 0; t < 6; t++)
                foreach (int c in TetMesh.Kuhn[t])
                {
                    int node = Mesh.VoxelNodes[8 * v + c];
                    hits[node]++;
                    for (int r = 0; r < 6; r++) nodes[6 * node + r] += tets[36 * v + 6 * t + r];
                }
        for (int node = 0; node < hits.Length; node++)
            for (int r = 0; r < 6 && hits[node] > 0; r++) nodes[6 * node + r] /= hits[node];
        return (tets, nodes);
    }
}
