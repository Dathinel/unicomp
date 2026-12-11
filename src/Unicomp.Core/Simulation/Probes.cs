// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

namespace Unicomp.Core.Simulation;

/// <summary>Voltímetro entre dos nodos (no carga el circuito).</summary>
public readonly record struct Voltmeter(int Positive, int Negative)
{
    public double Read(Simulator sim) => sim.Voltage(Positive, Negative);
}

/// <summary>Óhmetro: mide con el circuito apagado (fuentes a cero, C abiertos, L en corto).</summary>
public readonly record struct Ohmmeter(int A, int B)
{
    public double Read(Simulator sim) => sim.MeasureResistance(A, B);
}

/// <summary>Búfer circular de n canales para el osciloscopio. Lo escribe el hilo de simulación y lo lee la interfaz: todo pasa por <see cref="_gate"/>.</summary>
public sealed class ScopeBuffer
{
    private readonly object _gate = new();
    private readonly double[] _data;
    private int _start;
    private int _count;

    public int Channels { get; }
    public int Capacity { get; }

    public int Count { get { lock (_gate) return _count; } }

    public ScopeBuffer(int channels, int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(channels, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        Channels = channels;
        Capacity = capacity;
        _data = new double[channels * capacity];
    }

    /// <summary>Añade una muestra con un valor por canal; descarta la más vieja si está lleno.</summary>
    public void Push(ReadOnlySpan<double> sample)
    {
        ArgumentOutOfRangeException.ThrowIfNotEqual(sample.Length, Channels, nameof(sample));
        lock (_gate)
        {
            int slot = (_start + _count) % Capacity;
            if (_count == Capacity) _start = (_start + 1) % Capacity; else _count++;
            sample.CopyTo(_data.AsSpan(slot * Channels, Channels));
        }
    }

    /// <summary>Muestra <paramref name="index"/> (0 = la más vieja) del canal.</summary>
    public double this[int channel, int index]
    {
        get
        {
            lock (_gate)
            {
                ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, _count);
                return _data[((_start + index) % Capacity) * Channels + channel];
            }
        }
    }

    /// <summary>Instantánea coherente de un canal en orden viejo→nuevo: lo que leen la vista y el CSV mientras el hilo sigue escribiendo.</summary>
    public double[] Snapshot(int channel) => Snapshot([channel])[0];

    /// <summary>Varios canales en una sola toma: con el búfer lleno, dos tomas seguidas ya no empiezan en la misma muestra y las columnas saldrían desplazadas.</summary>
    public double[][] Snapshot(IReadOnlyList<int> channels) => Snapshot(channels, 0);

    /// <summary>Sin las <paramref name="skipNewest"/> muestras más nuevas: con un micro parado por el depurador, el mundo ya calculó hasta
    /// una corrida más allá del instante de la parada y el osciloscopio enseña la traza hasta ese instante.</summary>
    public double[][] Snapshot(IReadOnlyList<int> channels, int skipNewest)
    {
        ArgumentNullException.ThrowIfNull(channels);
        ArgumentOutOfRangeException.ThrowIfNegative(skipNewest);
        lock (_gate)
        {
            int count = Math.Max(0, _count - skipNewest);
            var copy = new double[channels.Count][];
            for (int c = 0; c < copy.Length; c++)
            {
                copy[c] = new double[count];
                for (int i = 0; i < count; i++) copy[c][i] = _data[((_start + i) % Capacity) * Channels + channels[c]];
            }
            return copy;
        }
    }

    public void Clear() { lock (_gate) { _start = 0; _count = 0; } }
}
