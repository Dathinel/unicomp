// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Geometry;

namespace Unicomp.Core.Schematic;

/// <summary>
/// Rejilla de ocupación del esquema a medio paso (los pines laterales de la fuente van a ±0,5): por dentro de un símbolo no pasa ningún cable, su margen de etiqueta
/// y los puntos por donde ya va otro cable cuestan. <see cref="Route"/> traza una polilínea ortogonal de coste mínimo
/// (Dijkstra sobre punto y dirección, con precio por codo), así sale en L cuando puede, en Z cuando no, y cruza solo si rodear cuesta más.
/// </summary>
internal sealed class OccupancyGrid
{
    private const byte Blocked = 1, Margin = 2, Label = 4, WireH = 8, WireV = 16;
    private const int Scale = 2;
    // Cruzar otro cable cuesta poco; ir por encima de él (parecerían el mismo) cuesta más que casi cualquier rodeo.
    private const int BendCost = 2 * Scale, MarginCost = 1, LabelCost = 6, CrossingCost = 4, OverlapCost = 60;
    private static readonly int[] Dx = [1, 0, -1, 0];
    private static readonly int[] Dy = [0, 1, 0, -1];
    private readonly int _minX, _minY, _width, _height;
    private readonly byte[] _cells;
    // Red del cable que pasa por cada punto: 0 ninguna o desconocida, -1 varias.
    private readonly int[] _nets;
    // Red a la que se reserva cada punto (el pasillo por el que sale un pin): a las demás les cuesta pasar.
    private readonly int[] _reserved;
    // Tablas de la búsqueda, del tamaño de la rejilla por cuatro direcciones: se reservan una vez y sirven para todos los cables (antes, dos por búsqueda: 16 MB por reordenado de la estación).
    private int[]? _best, _previous;
    private readonly PriorityQueue<int, int> _queue = new();

    /// <summary>Cubre los símbolos (caja, ancla de la etiqueta) con su margen y los puntos dados, con dos unidades de holgura para poder rodear por fuera.</summary>
    public OccupancyGrid(IReadOnlyList<((Point2 Min, Point2 Max) Bounds, Point2 Label)> symbols, IEnumerable<Point2> points, float margin)
        // La referencia y el valor cuelgan del ancla: una unidad a cada lado y algo más por debajo.
        : this([.. symbols.Select(s => s.Bounds)], [.. symbols.Select(s => (new Point2(s.Label.X - 1, s.Label.Y - 0.5f), new Point2(s.Label.X + 1, s.Label.Y + 0.7f)))], points, margin)
    {
    }

    /// <summary>Cajas por las que no pasa ningún cable (con su margen, que cuesta) y cajas de texto, que cuestan más.</summary>
    public OccupancyGrid(IReadOnlyList<(Point2 Min, Point2 Max)> blocked, IReadOnlyList<(Point2 Min, Point2 Max)> labels, IEnumerable<Point2> points, float margin)
    {
        float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
        void Include(Point2 p) => (minX, minY, maxX, maxY) = (MathF.Min(minX, p.X), MathF.Min(minY, p.Y), MathF.Max(maxX, p.X), MathF.Max(maxY, p.Y));
        foreach (var (min, max) in blocked.Concat(labels))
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
        _nets = new int[_width * _height];
        _reserved = new int[_width * _height];
        foreach (var (min, max) in blocked) Mark(min.X - margin, min.Y - margin, max.X + margin, max.Y + margin, Margin);
        foreach (var box in labels) AddLabel(box);
        foreach (var (min, max) in blocked) Mark(min.X, min.Y, max.X, max.Y, Blocked);
    }

    /// <summary>Extremo de un pin: solo pasan por él los cables de su red (0, ninguno salvo el que empieza o acaba ahí).</summary>
    public void BlockPin(Point2 point, int net)
    {
        var (x, y) = Cell(point);
        if (!Inside(x, y)) return;
        _cells[Index(x, y)] |= Blocked;
        _nets[Index(x, y)] = net;
    }

    /// <summary>Pasillo de salida de un pin de esa red: los cables de otras redes evitan correr por él.</summary>
    public void Reserve(Point2 from, Point2 to, int net)
    {
        foreach (var p in Cells([from, to]))
        {
            var (x, y) = Cell(p);
            if (Inside(x, y)) _reserved[Index(x, y)] = net;
        }
    }

    /// <summary>Caja de texto que los cables evitan si pueden.</summary>
    public void AddLabel((Point2 Min, Point2 Max) box) => Mark(box.Min.X, box.Min.Y, box.Max.X, box.Max.Y, Label);

    /// <summary>Puntos de la retícula de medio paso por los que pasa la polilínea, en orden.</summary>
    public static List<Point2> Cells(IReadOnlyList<Point2> points)
    {
        var cells = new List<Point2> { points[0] };
        for (var i = 1; i < points.Count; i++)
        {
            var (a, b) = (points[i - 1], points[i]);
            var n = Math.Max(1, (int)MathF.Round(MathF.Max(MathF.Abs(b.X - a.X), MathF.Abs(b.Y - a.Y)) * Scale));
            for (var k = 1; k <= n; k++) cells.Add(new Point2(a.X + (b.X - a.X) * k / n, a.Y + (b.Y - a.Y) * k / n));
        }
        return cells;
    }

    /// <summary>Por el punto ya pasa un cable de esa red.</summary>
    public bool Owns(Point2 point, int net)
    {
        var (x, y) = Cell(point);
        return net != 0 && Inside(x, y) && _nets[Index(x, y)] == net;
    }

    /// <summary>El tramo de una etiqueta (sin su arranque) y la caja de su texto no tocan cuerpo, texto ni cable de otra red: la etiqueta no parece de otro cable.</summary>
    public bool Clear(IReadOnlyList<Point2> stub, (Point2 Min, Point2 Max) flag, int net)
    {
        // Lo de su propia red (sus cables, el extremo de sus pines) no estorba.
        bool Free(int x, int y) => !Inside(x, y) || (net != 0 && _nets[Index(x, y)] == net) || (_cells[Index(x, y)] & (Blocked | Label | WireH | WireV)) == 0;
        if (!Cells(stub).Skip(1).Select(Cell).All(c => Free(c.X, c.Y))) return false;
        const float eps = 1e-3f;
        for (var y = (int)MathF.Ceiling(flag.Min.Y * Scale - eps); y <= (int)MathF.Floor(flag.Max.Y * Scale + eps); y++)
            for (var x = (int)MathF.Ceiling(flag.Min.X * Scale - eps); x <= (int)MathF.Floor(flag.Max.X * Scale + eps); x++)
                if (!Free(x, y)) return false;
        return true;
    }

    /// <summary>Por el punto pasa ya un cable de esa red (un nudo), no solo el extremo de un pin.</summary>
    public bool OnWire(Point2 point, int net) => Owns(point, net) && (_cells[Index(Cell(point).X, Cell(point).Y)] & (WireH | WireV)) != 0;

    /// <summary>Largo del camino que no va sobre cables ya tendidos de su red.</summary>
    public float NewLength(IReadOnlyList<Point2> points, int net) => Cells(points).Skip(1).Count(p => !Owns(p, net)) / (float)Scale;

    /// <summary>Apunta el cable; con su red (distinta de 0), los demás cables de esa red pueden compartir su trazado sin coste.</summary>
    public void AddWire(IReadOnlyList<Point2> points, int net = 0)
    {
        for (var i = 1; i < points.Count; i++)
        {
            var (a, b) = (points[i - 1], points[i]);
            var flag = a.Y == b.Y ? WireH : WireV;
            var n = Math.Max(1, (int)MathF.Round(MathF.Max(MathF.Abs(b.X - a.X), MathF.Abs(b.Y - a.Y)) * Scale));
            for (var k = 0; k <= n; k++)
            {
                var (x, y) = Cell(new Point2(a.X + (b.X - a.X) * k / n, a.Y + (b.Y - a.Y) * k / n));
                if (!Inside(x, y)) continue;
                var index = Index(x, y);
                _nets[index] = (_cells[index] & (WireH | WireV)) == 0 || _nets[index] == net ? net : -1;
                _cells[index] |= flag;
            }
        }
    }

    /// <summary>Camino ortogonal de from a to (solo los extremos y los codos), o null si no hay paso. Con <paramref name="net"/>, ir por donde ya va un cable de esa red no cuesta: sus cables acaban compartiendo tronco. Con <paramref name="fromOut"/> y <paramref name="toOut"/> (hacia dónde sale cada pin), el cable sale y llega de frente; si así no hay paso, como pueda.</summary>
    public IReadOnlyList<Point2>? Route(Point2 from, Point2 to, int net = 0, Point2 fromOut = default, Point2 toOut = default) =>
        (fromOut != default || toOut != default ? Search(from, to, net, fromOut, toOut) : null) ?? Search(from, to, net, default, default);

    private List<Point2>? Search(Point2 from, Point2 to, int net, Point2 fromOut, Point2 toOut)
    {
        var (sx, sy) = Cell(from);
        var (gx, gy) = Cell(to);
        if (!Inside(sx, sy) || !Inside(gx, gy)) return null;
        var states = _cells.Length * 4;
        var best = _best ??= new int[states];
        var previous = _previous ??= new int[states];
        Array.Fill(best, int.MaxValue);
        var queue = _queue;
        queue.Clear();
        for (var d = 0; d < 4; d++)
        {
            best[Index(sx, sy) * 4 + d] = 0;
            previous[Index(sx, sy) * 4 + d] = 0;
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
                if (x == sx && y == sy && fromOut != default && (Dx[nd] != (int)fromOut.X || Dy[nd] != (int)fromOut.Y)) continue;
                if (goal && toOut != default && (Dx[nd] != -(int)toOut.X || Dy[nd] != -(int)toOut.Y)) continue;
                // Sin codo en el primer medio paso ni en el último: el cable sale y llega de frente una unidad entera.
                if (nd != d && ((fromOut != default && x == sx + (int)fromOut.X && y == sy + (int)fromOut.Y) || (toOut != default && x == gx + (int)toOut.X && y == gy + (int)toOut.Y))) continue;
                var own = net != 0 && _nets[Index(nx, ny)] == net;
                if ((flags & Blocked) != 0 && !goal && !own) continue;
                var wire = own || (flags & (WireH | WireV)) == 0 ? 0 : net != 0 && (flags & (nd % 2 == 0 ? WireH : WireV)) != 0 ? OverlapCost : CrossingCost;
                // Por donde ya va un cable de la misma red solo cuenta el codo.
                var next = cost + (nd == d ? 0 : BendCost) + (own ? 0 : 1 + ((flags & Margin) != 0 ? MarginCost : 0) + ((flags & Label) != 0 ? LabelCost : 0) + wire + (_reserved[Index(nx, ny)] is var r && r != 0 && r != net ? LabelCost : 0));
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
