using Unicomp.Core.Editor;
using Unicomp.Core.Nets;

namespace Unicomp.App.Views.Bench.Logic;

/// <summary>Selector del multímetro (diseno.md §3.7).</summary>
public enum MeterMode
{
    Volts,
    Amps,
    Ohms,
}

/// <summary>Textos y recorte de la lectura del multímetro según el selector, sin WinUI para poder probarlo.</summary>
public static class MultimeterReadout
{
    /// <summary>La lectura grande: solo la magnitud del selector; «—» sin puntas o sin esa magnitud, y en Ω simulando dice que hay que pausar.</summary>
    public static string Text(Measurement? reading, MeterMode mode, bool running)
    {
        if (reading is null) return "—";
        string text = Select(reading, mode).Text;
        return text.Length > 0 ? text : mode == MeterMode.Ohms && running ? "Ω: pausa la simulación" : "—";
    }

    /// <summary>Lo que se anota: la medida con solo la magnitud del selector («varias ramas» se conserva en A).</summary>
    public static Measurement Select(Measurement reading, MeterMode mode)
    {
        ArgumentNullException.ThrowIfNull(reading);
        return mode switch
        {
            MeterMode.Volts => new Measurement(reading.Volts, null, null),
            MeterMode.Amps => new Measurement(null, reading.Amps, null, reading.SeveralBranches),
            _ => new Measurement(null, null, reading.Ohms),
        };
    }

    /// <summary>Rótulo de una punta: «+ R1.1», «− Fila c · columna 12» o «+ —» sin poner.</summary>
    public static string Probe(string sign, Terminal? terminal) =>
        sign + " " + (terminal is { } t ? t.Pin?.ToString() ?? t.Hole!.Value.Describe() : "—");

    /// <summary>«Sin medidas anotadas», «1 medida anotada» o «3 medidas anotadas».</summary>
    public static string Count(int noted) => noted switch
    {
        0 => "Sin medidas anotadas",
        1 => "1 medida anotada",
        _ => $"{noted} medidas anotadas",
    };

    /// <summary>Pista tras anotar: «Anotada: 4,98 V (caída en R1) · 3 medidas anotadas».</summary>
    public static string Noted(Measurement selected, string note, int total)
    {
        ArgumentNullException.ThrowIfNull(selected);
        string label = string.IsNullOrWhiteSpace(note) ? "" : $" ({note.Trim()})";
        return $"Anotada: {selected.Text}{label} · {Count(total)}";
    }
}
