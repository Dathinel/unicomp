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

/// <summary>Búfer circular de n canales para el osciloscopio.</summary>
public sealed class ScopeBuffer
{
    private readonly double[] _data;
    private int _start;

    public int Channels { get; }
    public int Capacity { get; }
    public int Count { get; private set; }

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
        int slot = (_start + Count) % Capacity;
        if (Count == Capacity) _start = (_start + 1) % Capacity; else Count++;
        sample.CopyTo(_data.AsSpan(slot * Channels, Channels));
    }

    /// <summary>Muestra <paramref name="index"/> (0 = la más vieja) del canal.</summary>
    public double this[int channel, int index]
    {
        get
        {
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, Count);
            return _data[((_start + index) % Capacity) * Channels + channel];
        }
    }

    public void Clear() { _start = 0; Count = 0; }
}
