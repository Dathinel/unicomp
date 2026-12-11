// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;

namespace Unicomp.Core.Cosim;

/// <summary>
/// Lo que dice la barra de simulación (§2.4.5): el cociente de tiempo virtual entre tiempo de pared en la última ventana, su
/// texto («×0,15» o «Tiempo real»), si va en el color de atención (por debajo de ×0,5) y el consejo que nombra a quien limita.
/// </summary>
public sealed record CosimSpeed(double Ratio, string Text, bool Attention, string? Advice)
{
    public static CosimSpeed Unknown { get; } = new(double.NaN, "—", false, null);

    /// <summary>El micro que limita porque su firmware no duerme (para la barra de «primera vez» del §2.4.5); null si no es eso.</summary>
    public string? SleeplessMicro { get; init; }
}

/// <summary>
/// Un micro en la tarjeta del inspector (§2.4.5): su velocidad propia (tiempo virtual entre la pared de su fase M), la CPU del
/// invitado ocupada (1 − ocio/virtual) en la ventana, las instrucciones por segundo de pared y si está en marcha, caído o parado
/// por el depurador.
/// </summary>
public sealed record McuStatus(string Reference, string Board, bool Live, string? Fault, bool Halted, double Speed, double Busy, double InstructionsPerSecond);

/// <summary>
/// Ventana deslizante de 1 s de pared con el tiempo virtual avanzado, el de pared de la fase W (con las llamadas que atendió) y
/// el de la fase M de cada micro (de soltarlo a «hecha», sin las llamadas) y su tiempo ocioso virtual. El mayor limita; «no
/// duerme» si el ocio es menos del 10 % del tiempo virtual de la ventana. Sin asignaciones por corrida: un anillo de muestras fijo.
/// </summary>
public sealed class CosimSpeedMeter
{
    private const int Capacity = 4096;
    private static readonly CultureInfo Es = Unicomp.Core.Mechanics.SpanishNumbers.Culture;
    private readonly long _span;
    private readonly long[] _wall = new long[Capacity], _wallW = new long[Capacity];
    private readonly ulong[] _virtual = new ulong[Capacity];
    private long[] _microWall = [];
    private ulong[] _microIdle = [];
    private string[] _references = [];
    private string[] _boards = [];
    private int _head, _count;
    private long _total;

    public CosimSpeedMeter(TimeSpan? window = null) => _span = (window ?? TimeSpan.FromSeconds(1)).Ticks;

    /// <summary>Los micros que se miden, con el nombre de su placa para el consejo; vacía la ventana.</summary>
    public void SetMicros(IReadOnlyList<(string Reference, string Board)> micros)
    {
        ArgumentNullException.ThrowIfNull(micros);
        _references = [.. micros.Select(m => m.Reference)];
        _boards = [.. micros.Select(m => m.Board)];
        _microWall = new long[Capacity * micros.Count];
        _microIdle = new ulong[Capacity * micros.Count];
        Clear();
    }

    public void Clear() => (_head, _count, _total) = (0, 0, 0);

    /// <summary>Una corrida: pared total y de la fase W, ns virtuales y, por micro (en el orden de <see cref="SetMicros"/>), su fase M y su ocio.</summary>
    public void Add(TimeSpan wall, ulong virtualNs, TimeSpan wallW, ReadOnlySpan<TimeSpan> microWall, ReadOnlySpan<ulong> microIdleNs)
    {
        int n = _references.Length;
        if (microWall.Length != n || microIdleNs.Length != n) throw new ArgumentException("Una cifra por micro.", nameof(microWall));
        int slot = (_head + _count) % Capacity;
        if (_count == Capacity) { Drop(); slot = (_head + _count) % Capacity; }
        (_wall[slot], _virtual[slot], _wallW[slot]) = (wall.Ticks, virtualNs, wallW.Ticks);
        for (int i = 0; i < n; i++) (_microWall[slot * n + i], _microIdle[slot * n + i]) = (microWall[i].Ticks, microIdleNs[i]);
        _count++;
        _total += wall.Ticks;
        while (_count > 1 && _total - _wall[_head] >= _span) Drop();
    }

    private void Drop()
    {
        _total -= _wall[_head];
        _head = (_head + 1) % Capacity;
        _count--;
    }

    public CosimSpeed Read()
    {
        int n = _references.Length;
        long wall = 0, wallW = 0;
        ulong virt = 0;
        Span<long> mw = stackalloc long[n];
        Span<ulong> mi = stackalloc ulong[n];
        for (int k = 0; k < _count; k++)
        {
            int s = (_head + k) % Capacity;
            wall += _wall[s];
            virt += _virtual[s];
            wallW += _wallW[s];
            for (int i = 0; i < n; i++) (mw[i], mi[i]) = (mw[i] + _microWall[s * n + i], mi[i] + _microIdle[s * n + i]);
        }
        if (wall <= 0 || virt == 0) return CosimSpeed.Unknown;
        double ratio = virt / 1e9 / TimeSpan.FromTicks(wall).TotalSeconds;
        string shown = "×" + Format(ratio);
        if (ratio >= 0.95 && ratio < 1.05) return new CosimSpeed(ratio, "Tiempo real", false, null);
        if (ratio >= 0.5) return new CosimSpeed(ratio, shown, false, null);
        string? limiter = null, sleepless = null;
        long worst = wallW;
        for (int i = 0; i < n; i++)
        {
            if (mw[i] <= worst) continue;
            worst = mw[i];
            sleepless = mi[i] < virt / 10 ? _references[i] : null;
            limiter = sleepless is not null
                ? $"Limita {_references[i]} ({_boards[i]}): su firmware no duerme. La emulación da {shown}"
                : $"Limita {_references[i]} ({_boards[i]}): la emulación da {shown}";
        }
        return new CosimSpeed(ratio, shown, true, limiter ?? $"Limita el circuito: {shown}") { SleeplessMicro = sleepless };
    }

    /// <summary>Por micro (en el orden de <see cref="SetMicros"/>): velocidad propia y fracción de CPU del invitado ocupada en la ventana.</summary>
    public (double Speed, double Busy)[] Micros()
    {
        int n = _references.Length;
        var result = new (double, double)[n];
        ulong virt = 0;
        for (int k = 0; k < _count; k++) virt += _virtual[(_head + k) % Capacity];
        for (int i = 0; i < n; i++)
        {
            long wall = 0;
            ulong idle = 0;
            for (int k = 0; k < _count; k++)
            {
                int s = (_head + k) % Capacity;
                (wall, idle) = (wall + _microWall[s * n + i], idle + _microIdle[s * n + i]);
            }
            result[i] = (wall > 0 ? virt / 1e9 / TimeSpan.FromTicks(wall).TotalSeconds : double.NaN, virt > 0 ? Math.Clamp(1 - (double)idle / virt, 0, 1) : double.NaN);
        }
        return result;
    }

    /// <summary>Dos cifras significativas con coma: 0,15 · 0,6 · 1,5 · 6.</summary>
    public static string Format(double ratio)
    {
        if (!(ratio > 0) || !double.IsFinite(ratio)) return "0";
        double digits = Math.Pow(10, 1 - Math.Floor(Math.Log10(ratio)));
        return (Math.Round(ratio * digits) / digits).ToString("0.##########", Es);
    }
}
