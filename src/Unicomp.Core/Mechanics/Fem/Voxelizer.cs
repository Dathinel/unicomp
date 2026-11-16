namespace Unicomp.Core.Mechanics.Fem;

/// <summary>
/// Voxeliza una malla cerrada (diseno-mecanica.md §5.2, ronda M4.1): un rayo en +z por el centro de cada columna de vóxeles, cortado con
/// todos los triángulos, y el número de vueltas (la suma de los signos de los cortes por debajo) dice si el centro de cada vóxel está
/// dentro. Sirve igual para la teselación de OCCT de una pieza modelada que para un STL importado o una lámina extruida. Los rayos van
/// apenas corridos del centro para no pasar por aristas ni vértices (un corte doble o perdido cambiaría la paridad).
/// </summary>
public static class Voxelizer
{
    /// <summary>Nodos por defecto (§5.2): 60 000, unos 180 000 grados de libertad.</summary>
    public const int DefaultMaxNodes = 60_000;

    // Una retícula más grande que esto no cabe con holgura en memoria (un int por celda y por esquina).
    private const long MaxCells = 24_000_000;

    /// <summary>
    /// La malla de tetraedros con paso <paramref name="step"/> (mm) o, sin él, el paso más fino que no pase de <paramref name="maxNodes"/>
    /// nodos (se tantea desde el volumen y se corrige con la cuenta real).
    /// </summary>
    public static TetMesh Build(PartMesh mesh, int maxNodes = DefaultMaxNodes, double? step = null, CancellationToken cancel = default)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        if (mesh.TriangleCount == 0) throw new ArgumentException("La malla no tiene triángulos.");
        double volume = Math.Abs(mesh.Volume);
        if (volume <= 0) throw new ArgumentException("La malla no encierra volumen (abierta o con las normales hacia dentro).");
        if (step is { } fixedStep)
        {
            if (!(fixedStep > 0)) throw new ArgumentOutOfRangeException(nameof(step), "El paso tiene que ser positivo.");
            return Voxelize(mesh, fixedStep, cancel);
        }

        if (maxNodes < 100) throw new ArgumentOutOfRangeException(nameof(maxNodes), "Hacen falta al menos 100 nodos.");
        var size = mesh.Size;
        double h = Math.Max(Math.Cbrt(volume / maxNodes), Math.Cbrt((double)size.X * size.Y * size.Z / MaxCells));
        TetMesh? best = null;
        for (int tries = 0; tries < 8; tries++)
        {
            var t = Voxelize(mesh, h, cancel);
            if (t.NodeCount <= maxNodes)
            {
                best = t;
                // Bastante cerca del tope: no vale la pena afinar más.
                if (t.NodeCount > 0.8 * maxNodes) break;
                h *= Math.Cbrt((double)t.NodeCount / maxNodes) * 1.01;
                if (t.NodeCount == 0) h /= 2;
                continue;
            }

            if (best is not null) break;
            h *= Math.Cbrt((double)t.NodeCount / maxNodes) * 1.02;
        }

        return best ?? throw new InvalidOperationException("No se encontró un paso que quepa en el número de nodos.");
    }

    private static TetMesh Voxelize(PartMesh mesh, double h, CancellationToken cancel)
    {
        var min = mesh.Min;
        var size = mesh.Size;
        int nx = Math.Max(1, (int)Math.Ceiling(size.X / h - 1e-6)), ny = Math.Max(1, (int)Math.Ceiling(size.Y / h - 1e-6)), nz = Math.Max(1, (int)Math.Ceiling(size.Z / h - 1e-6));
        if ((long)(nx + 1) * (ny + 1) * (nz + 1) > MaxCells * 2) throw new InvalidOperationException("La retícula de vóxeles no cabe en memoria: suba el paso.");
        double ox = min.X, oy = min.Y, oz = min.Z;
        // Corrimiento del rayo respecto al centro de la columna: irracional y diminuto, para no caer en aristas.
        double ex = h * 1.3e-6 * Math.PI, ey = h * 0.7e-6 * Math.E;
        var hits = new List<(double Z, int Sign)>?[nx * ny];
        var tris = mesh.Triangles;
        var p = mesh.Positions;
        for (int t = 0; t < tris.Length; t += 3)
        {
            if ((t & 0xFFF) == 0) cancel.ThrowIfCancellationRequested();
            double ax = p[3 * tris[t]], ay = p[3 * tris[t] + 1], az = p[3 * tris[t] + 2];
            double bx = p[3 * tris[t + 1]], by = p[3 * tris[t + 1] + 1], bz = p[3 * tris[t + 1] + 2];
            double cx = p[3 * tris[t + 2]], cy = p[3 * tris[t + 2] + 1], cz = p[3 * tris[t + 2] + 2];
            double area = (bx - ax) * (cy - ay) - (by - ay) * (cx - ax);
            if (Math.Abs(area) < 1e-18) continue;
            int sign = area > 0 ? 1 : -1;
            int i0 = Math.Max(0, (int)Math.Floor((Math.Min(ax, Math.Min(bx, cx)) - ox) / h - 0.5)), i1 = Math.Min(nx - 1, (int)Math.Ceiling((Math.Max(ax, Math.Max(bx, cx)) - ox) / h - 0.5));
            int j0 = Math.Max(0, (int)Math.Floor((Math.Min(ay, Math.Min(by, cy)) - oy) / h - 0.5)), j1 = Math.Min(ny - 1, (int)Math.Ceiling((Math.Max(ay, Math.Max(by, cy)) - oy) / h - 0.5));
            for (int j = j0; j <= j1; j++)
            {
                double y = oy + (j + 0.5) * h + ey;
                for (int i = i0; i <= i1; i++)
                {
                    double x = ox + (i + 0.5) * h + ex;
                    // Coordenadas baricéntricas en el plano xy (con el signo del triángulo).
                    double w0 = ((bx - x) * (cy - y) - (by - y) * (cx - x)) / area;
                    double w1 = ((cx - x) * (ay - y) - (cy - y) * (ax - x)) / area;
                    double w2 = 1 - w0 - w1;
                    if (w0 < 0 || w1 < 0 || w2 < 0) continue;
                    (hits[i + nx * j] ??= []).Add((w0 * az + w1 * bz + w2 * cz, sign));
                }
            }
        }

        var filled = new List<int>();
        for (int j = 0; j < ny; j++)
            for (int i = 0; i < nx; i++)
            {
                var list = hits[i + nx * j];
                if (list is null) continue;
                list.Sort((a, b) => a.Z.CompareTo(b.Z));
                int winding = 0, next = 0;
                for (int k = 0; k < nz; k++)
                {
                    double zc = oz + (k + 0.5) * h;
                    while (next < list.Count && list[next].Z < zc) winding += list[next++].Sign;
                    if (winding != 0) filled.Add(i + nx * (j + ny * k));
                }
            }

        filled.Sort();
        return Assemble(h, ox, oy, oz, nx, ny, nz, [.. filled]);
    }

    /// <summary>La malla de una lista de vóxeles llenos (índices de retícula ordenados): numera las esquinas en el orden de la retícula.</summary>
    internal static TetMesh Assemble(double h, double ox, double oy, double oz, int nx, int ny, int nz, int[] voxels)
    {
        int gx = nx + 1, gy = ny + 1;
        var gridNode = new int[gx * gy * (nz + 1)];
        Array.Fill(gridNode, -1);
        foreach (int g in voxels)
        {
            int i = g % nx, j = g / nx % ny, k = g / (nx * ny);
            for (int c = 0; c < 8; c++) gridNode[i + (c & 1) + gx * (j + (c >> 1 & 1) + gy * (k + (c >> 2 & 1)))] = 0;
        }

        int count = 0;
        for (int g = 0; g < gridNode.Length; g++)
            if (gridNode[g] == 0) gridNode[g] = ++count;
        var nodes = new double[3 * count];
        for (int g = 0; g < gridNode.Length; g++)
        {
            if (gridNode[g] <= 0) continue;
            int n = --gridNode[g];
            nodes[3 * n] = ox + g % gx * h;
            nodes[3 * n + 1] = oy + g / gx % gy * h;
            nodes[3 * n + 2] = oz + g / (gx * gy) * h;
        }

        var voxelNodes = new int[8 * voxels.Length];
        for (int v = 0; v < voxels.Length; v++)
        {
            int g = voxels[v], i = g % nx, j = g / nx % ny, k = g / (nx * ny);
            for (int c = 0; c < 8; c++) voxelNodes[8 * v + c] = gridNode[i + (c & 1) + gx * (j + (c >> 1 & 1) + gy * (k + (c >> 2 & 1)))];
        }

        return new TetMesh(h, ox, oy, oz, nx, ny, nz, voxels, voxelNodes, nodes);
    }

    /// <summary>Una caja de <paramref name="nx"/> × <paramref name="ny"/> × <paramref name="nz"/> vóxeles de lado <paramref name="h"/> desde el origen (pruebas de libro).</summary>
    public static TetMesh Box(int nx, int ny, int nz, double h, double ox = 0, double oy = 0, double oz = 0) =>
        Assemble(h, ox, oy, oz, nx, ny, nz, [.. Enumerable.Range(0, nx * ny * nz)]);

    /// <summary>Una caja de la que se quitan los vóxeles cuyo centro cumple <paramref name="empty"/> (placa con agujero).</summary>
    public static TetMesh Box(int nx, int ny, int nz, double h, Func<double, double, double, bool> empty)
    {
        ArgumentNullException.ThrowIfNull(empty);
        return Assemble(h, 0, 0, 0, nx, ny, nz, [.. Enumerable.Range(0, nx * ny * nz).Where(g => !empty((g % nx + 0.5) * h, (g / nx % ny + 0.5) * h, (g / (nx * ny) + 0.5) * h))]);
    }
}
