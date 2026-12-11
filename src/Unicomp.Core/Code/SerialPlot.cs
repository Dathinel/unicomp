// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using System.Text;

namespace Unicomp.Core.Code;

/// <summary>Una serie del trazador: su nombre y sus puntos (x en segundos virtuales o en la columna de tiempo; y el valor).</summary>
public sealed class PlotSeries(string name)
{
    private readonly List<(double X, double Y)> _points = [];

    public string Name { get; internal set; } = name;

    public bool Visible { get; set; } = true;

    public IReadOnlyList<(double X, double Y)> Points => _points;

    internal void Add(double x, double y, int keep)
    {
        _points.Add((x, y));
        if (_points.Count > keep + keep / 4) _points.RemoveRange(0, _points.Count - keep);
    }

    internal void Clear() => _points.Clear();
}

/// <summary>
/// El trazador serie (diseno-micros-fisica.md §3.5, ronda F2.7): lee líneas con el formato del trazador del Arduino IDE 2
/// (<c>valor</c> o <c>nombre:valor</c>, separados por comas, espacios o tabuladores) y, además, CSV con encabezado como el de la
/// estación (una línea de nombres seguida de filas de números, la primera columna de tiempo si se llama <c>t</c>, <c>t_ms</c>,
/// <c>ms</c>, <c>time</c> o <c>tiempo</c>). Las líneas que empiezan por <c>#</c> son comentarios y no se trazan. Enseña hasta
/// <see cref="MaxVisible"/> series a la vez; guarda <see cref="MaxSeries"/> y los últimos <see cref="Keep"/> puntos de cada una.
/// </summary>
public sealed class SerialPlot
{
    public const int MaxSeries = 32;

    /// <summary>Las que se pintan a la vez, como el trazador del Arduino IDE 2.</summary>
    public const int MaxVisible = 8;

    private readonly List<PlotSeries> _series = [];
    private string[]? _header;
    private List<string>? _pendingHeader;
    private bool _headerHasTime;
    private double _timeScale = 1;
    private long _row;

    public SerialPlot(int keep = 5000) => Keep = keep;

    /// <summary>Puntos que se guardan por serie (lo que se ve y se exporta).</summary>
    public int Keep { get; }

    public IReadOnlyList<PlotSeries> Series => _series;

    /// <summary>Si la x sale de la primera columna del CSV (en segundos) y no del instante virtual de la línea.</summary>
    public bool TimeFromData => _headerHasTime;

    /// <summary>Sube con cada punto nuevo (el panel solo se repinta entonces).</summary>
    public long Version { get; private set; }

    /// <summary>En pausa no se añaden puntos (las líneas se pierden, como en el Arduino IDE).</summary>
    public bool Paused { get; set; }

    public void Clear()
    {
        _series.Clear();
        _header = null;
        _pendingHeader = null;
        _headerHasTime = false;
        _row = 0;
        Version++;
    }

    /// <summary>Una línea del serie (sin el salto) que llegó en <paramref name="seconds"/> virtuales.</summary>
    public void AddLine(string line, double seconds)
    {
        ArgumentNullException.ThrowIfNull(line);
        string text = line.Trim();
        if (text.Length == 0 || text[0] == '#' || Paused) return;
        var fields = Split(text);
        if (fields.Count == 0) return;

        // Un encabezado CSV: todo nombres, sin «:» (con «:» sería nombre:valor del Arduino IDE). Solo vale si la línea siguiente es
        // una fila de números con tantas columnas: un mensaje de texto («Leyendo sensores») no borra las series.
        if (fields.Count >= 2 && fields.All(f => !IsNumber(f) && !f.Contains(':', StringComparison.Ordinal) && IsName(f)))
        {
            _pendingHeader = fields;
            return;
        }

        if (_pendingHeader is { } pending)
        {
            _pendingHeader = null;
            if (fields.Count == pending.Count && fields.All(IsNumber)) SetHeader(pending);
        }

        double x = seconds;
        int first = 0;
        bool header = _header is not null && fields.Count == _header.Length && fields.All(IsNumber);
        if (header && _headerHasTime)
        {
            x = Parse(fields[0]) * _timeScale;
            first = 1;
        }

        int unnamed = 0;
        for (int i = first; i < fields.Count; i++)
        {
            string f = fields[i];
            string name;
            string value;
            int colon = f.LastIndexOf(':');
            if (colon > 0)
            {
                name = f[..colon].Trim();
                value = f[(colon + 1)..].Trim();
            }
            else
            {
                name = header ? _header![i] : $"valor {++unnamed}";
                value = f;
            }

            if (!IsNumber(value)) continue;
            if (Get(name) is { } s) s.Add(x, Parse(value), Keep);
        }

        _row++;
        Version++;
    }

    private void SetHeader(List<string> names)
    {
        if (_header is not null && names.SequenceEqual(_header)) return;
        // Un encabezado nuevo es un formato nuevo: lo de antes (el registro de arranque del ESP32, «configsip: 0», «len:4980»…)
        // no son series de los datos y ocuparían las 8 visibles.
        _series.Clear();
        _header = [.. names];
        string t = names[0].ToLowerInvariant();
        _headerHasTime = names.Count > 1 && t is "t" or "t_ms" or "ms" or "millis" or "time" or "tiempo" or "t_s" or "s";
        _timeScale = t is "t_ms" or "ms" or "millis" ? 0.001 : 1;
        Version++;
    }

    private PlotSeries? Get(string name)
    {
        foreach (var s in _series) if (s.Name == name) return s;
        if (_series.Count >= MaxSeries) return null;
        var series = new PlotSeries(name) { Visible = _series.Count(x => x.Visible) < MaxVisible };
        _series.Add(series);
        return series;
    }

    /// <summary>Enseña u oculta una serie; no deja más de <see cref="MaxVisible"/> visibles (devuelve false si no cabe).</summary>
    public bool SetVisible(int index, bool visible)
    {
        if (index < 0 || index >= _series.Count) return false;
        if (visible && !_series[index].Visible && _series.Count(s => s.Visible) >= MaxVisible) return false;
        _series[index].Visible = visible;
        Version++;
        return true;
    }

    /// <summary>Los separadores del trazador del Arduino IDE 2: coma, espacio y tabulador (varios seguidos cuentan como uno, salvo comas).</summary>
    public static List<string> Split(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        var parts = new List<string>();
        var b = new StringBuilder();
        foreach (char c in line)
        {
            if (c is ',' or ' ' or '\t' or ';')
            {
                if (b.Length > 0) parts.Add(b.ToString());
                b.Clear();
                continue;
            }

            b.Append(c);
        }

        if (b.Length > 0) parts.Add(b.ToString());
        // «nombre: 3» con espacio tras los dos puntos: se junta.
        for (int i = 0; i + 1 < parts.Count; i++)
        {
            if (parts[i].EndsWith(':') && IsNumber(parts[i + 1]))
            {
                parts[i] += parts[i + 1];
                parts.RemoveAt(i + 1);
            }
        }

        return parts;
    }

    public static bool IsNumber(string s) =>
        double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && double.IsFinite(v) || s is "nan" or "NaN" or "inf" or "-inf";

    private static bool IsName(string s) => s.Length > 0 && (char.IsLetter(s[0]) || s[0] == '_') && s.All(c => char.IsLetterOrDigit(c) || c is '_' or '.' or '-' or '(' or ')' or '%' or '/');

    private static double Parse(string s) =>
        double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : s.StartsWith('-') ? double.NegativeInfinity : s.StartsWith('i') ? double.PositiveInfinity : double.NaN;

    /// <summary>El rango de y de las series visibles en la ventana de x dada (con un 5 % de margen); (0, 1) si no hay puntos.</summary>
    public (double Min, double Max) YRange(double fromX, double toX)
    {
        double min = double.PositiveInfinity, max = double.NegativeInfinity;
        foreach (var s in _series)
        {
            if (!s.Visible) continue;
            foreach (var (x, y) in s.Points)
            {
                if (x < fromX || x > toX || !double.IsFinite(y)) continue;
                min = Math.Min(min, y);
                max = Math.Max(max, y);
            }
        }

        if (!double.IsFinite(min)) return (0, 1);
        if (max - min < 1e-9)
        {
            double pad = Math.Max(Math.Abs(max) * 0.05, 0.5);
            return (min - pad, max + pad);
        }

        double margin = (max - min) * 0.05;
        return (min - margin, max + margin);
    }

    /// <summary>El último x con datos (el borde derecho del trazador mientras corre).</summary>
    public double LastX => _series.Count == 0 ? 0 : _series.Max(s => s.Points.Count > 0 ? s.Points[^1].X : double.NegativeInfinity);

    /// <summary>
    /// CSV con una fila por instante: <c>t_s</c> (segundos) y una columna por serie, con punto decimal y comas entre campos (lo
    /// que leen Excel en inglés, pandas y MATLAB). Una serie sin dato en ese instante queda vacía.
    /// </summary>
    public string ToCsv()
    {
        var b = new StringBuilder();
        b.Append("t_s");
        foreach (var s in _series) b.Append(',').Append(Quote(s.Name));
        b.Append('\n');
        var rows = new SortedDictionary<double, double?[]>();
        for (int i = 0; i < _series.Count; i++)
        {
            foreach (var (x, y) in _series[i].Points)
            {
                if (!rows.TryGetValue(x, out var row)) rows[x] = row = new double?[_series.Count];
                row[i] = y;
            }
        }

        foreach (var (x, row) in rows)
        {
            b.Append(x.ToString("0.######", CultureInfo.InvariantCulture));
            foreach (double? y in row) b.Append(',').Append(y is { } v ? v.ToString("R", CultureInfo.InvariantCulture) : "");
            b.Append('\n');
        }

        return b.ToString();
    }

    private static string Quote(string s) => s.Contains(',', StringComparison.Ordinal) || s.Contains('"', StringComparison.Ordinal) ? "\"" + s.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : s;
}
