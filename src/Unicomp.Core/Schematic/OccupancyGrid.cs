using Unicomp.Core.Geometry;

namespace Unicomp.Core.Schematic;

/// <summary>
/// Rejilla de ocupación del esquema a medio paso (los pines laterales de la fuente van a ±0,5): por dentro de un símbolo no pasa ningún cable, su margen de etiqueta
/// y los puntos por donde ya va otro cable cuestan. <see cref="Route"/> traza una polilínea ortogonal de coste mínimo
/// (Dijkstra sobre punto y dirección, con precio por codo), así sale en L cuando puede, en Z cuando no, y cruza solo si rodear cuesta más.
/// </summary>
internal sealed class OccupancyGrid
{
    private const byte Blocked = 1, Margin = 2, Label = 4, Wire = 8;
    private const int Scale = 2;
    private const int BendCost = 2 * Scale, MarginCost = 2, LabelCost = 6, CrossingCost = 4;
    private static readonly int[] Dx = [1, 0, -1, 0];
    private static readonly int[] Dy = [0, 1, 0, -1];
    private readonly int _minX, _minY, _width, _height;
    private readonly byte[] _cells;

    /// <summary>Cubre los símbolos (caja, ancla de la etiqueta) con su margen y los puntos dados, con dos unidades de holgura para poder rodear por fuera.</summary>
    public OccupancyGrid(IReadOnlyList<((Point2 Min, Point2 Max) Bounds, Point2 Label)> symbols, IEnumerable<Point2> points, float margin)
    {
        float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
        void Include(Point2 p) => (minX, minY, maxX, maxY) = (MathF.Min(minX, p.X), MathF.Min(minY, p.Y), MathF.Max(maxX, p.X), MathF.Max(maxY, p.Y));
        foreach (var ((min, max), _) in symbols)
        {
            Include(new Point2(min.X - margin, min.Y - margin));
            Include(new Point2(max.X + margin, max.Y + margin));
        }
        foreach (var p in points) Include(p);
        if (minX > maxX) (minX, minY, maxX, maxY) = (0, 0, 0, 0);
        _minX = (int)MathF.Floor(minX * Scale) - 2 * Scale;
        _minY = (int)MathF.Floor(minY * Scale) - 2 * Scale;
        _width = (int)MathF.Ceiling(maxX * Scale) + 2 * Scale - _minX + 1;
        _height = (int)MathF.Ceiling(maxY * Scale) + 2 * Scale - _minY + 1;
        _cells = new byte[_width * _height];
        foreach (var ((min, max), label) in symbols)
        {
            Mark(min.X - margin, min.Y - margin, max.X + margin, max.Y + margin, Margin);
            // La referencia y el valor cuelgan del ancla: una unidad a cada lado y algo más por debajo.
            Mark(label.X - 1, label.Y - 0.5f, label.X + 1, label.Y + 0.7f, Label);
            Mark(min.X, min.Y, max.X, max.Y, Blocked);
        }
    }

    public void AddWire(IReadOnlyList<Point2> points)
    {
        for (var i = 1; i < points.Count; i++)
        {
            var (a, b) = (points[i - 1], points[i]);
            var n = Math.Max(1, (int)MathF.Round(MathF.Max(MathF.Abs(b.X - a.X), MathF.Abs(b.Y - a.Y)) * Scale));
            for (var k = 0; k <= n; k++)
            {
                var (x, y) = Cell(new Point2(a.X + (b.X - a.X) * k / n, a.Y + (b.Y - a.Y) * k / n));
                if (Inside(x, y)) _cells[Index(x, y)] |= Wire;
            }
        }
    }

    /// <summary>Camino ortogonal de from a to (solo los extremos y los codos), o null si no hay paso.</summary>
    public IReadOnlyList<Point2>? Route(Point2 from, Point2 to)
    {
        var (sx, sy) = Cell(from);
        var (gx, gy) = Cell(to);
        if (!Inside(sx, sy) || !Inside(gx, gy)) return null;
        var states = _cells.Length * 4;
        var best = new int[states];
        var previous = new int[states];
        Array.Fill(best, int.MaxValue);
        var queue = new PriorityQueue<int, int>();
        for (var d = 0; d < 4; d++)
        {
            best[Index(sx, sy) * 4 + d] = 0;
            queue.Enqueue(Index(sx, sy) * 4 + d, 0);
        }
        while (queue.TryDequeue(out var state, out var cost))
        {
            if (cost > best[state]) continue;
            var (cell, d) = (state / 4, state % 4);
            var (x, y) = (cell % _width + _minX, cell / _width + _minY);
            if (x == gx && y == gy) return Path(previous, state, from, to);
            for (var nd = 0; nd < 4; nd++)
            {
                var (nx, ny) = (x + Dx[nd], y + Dy[nd]);
                if (!Inside(nx, ny)) continue;
                var flags = _cells[Index(nx, ny)];
                var goal = nx == gx && ny == gy;
                if ((flags & Blocked) != 0 && !goal) continue;
                var next = cost + 1 + (nd == d ? 0 : BendCost) + ((flags & Margin) != 0 ? MarginCost : 0) + ((flags & Label) != 0 ? LabelCost : 0) + ((flags & Wire) != 0 ? CrossingCost : 0);
                var nextState = Index(nx, ny) * 4 + nd;
                if (next >= best[nextState]) continue;
                best[nextState] = next;
                previous[nextState] = state + 1;
                queue.Enqueue(nextState, next);
            }
        }
        return null;
    }

    // previous guarda estado + 1 (0 = arranque); se recorre hacia atrás y se dejan solo los codos.
    private List<Point2> Path(int[] previous, int state, Point2 from, Point2 to)
    {
        var cells = new List<Point2>();
        for (var s = state; s >= 0; s = previous[s] - 1)
            cells.Add(new Point2((float)(s / 4 % _width + _minX) / Scale, (float)(s / 4 / _width + _minY) / Scale));
        cells.Reverse();
        var path = new List<Point2> { from };
        for (var i = 1; i < cells.Count - 1; i++)
        {
            var (a, b, c) = (cells[i - 1], cells[i], cells[i + 1]);
            if ((a.X == b.X) != (b.X == c.X)) path.Add(b);
        }
        path.Add(to);
        return path;
    }

    private void Mark(float x1, float y1, float x2, float y2, byte flag)
    {
        const float eps = 1e-3f;
        for (var y = (int)MathF.Ceiling(y1 * Scale - eps); y <= (int)MathF.Floor(y2 * Scale + eps); y++)
            for (var x = (int)MathF.Ceiling(x1 * Scale - eps); x <= (int)MathF.Floor(x2 * Scale + eps); x++)
                if (Inside(x, y)) _cells[Index(x, y)] |= flag;
    }

    private static (int X, int Y) Cell(Point2 p) => ((int)MathF.Round(p.X * Scale), (int)MathF.Round(p.Y * Scale));

    private bool Inside(int x, int y) => x >= _minX && y >= _minY && x < _minX + _width && y < _minY + _height;

    private int Index(int x, int y) => x - _minX + (y - _minY) * _width;
}
