using Unicomp.Core.Geometry;

namespace Unicomp.Core.Nets;

public enum BreadboardKind { Points830, Points400 }

/// <summary>Hueco: fila a-e (lado -z), f-j (lado +z) o riel (top+, top-, bot-, bot+) y columna desde 1.</summary>
public readonly record struct Hole(string Row, int Column)
{
    public override string ToString() => $"{Row}{Column}";
}

/// <summary>Protoboard: columnas de 5 huecos a cada lado del canal y cuatro rieles; cada hueco cae en una red.</summary>
public sealed class Breadboard
{
    public const float Pitch = 0.00254f;
    // Distancia al canal de las filas a-e / f-j, medida en la biblioteca 3D.
    private static readonly float[] RowDepth = [0.003f, 0.0055f, 0.0081f, 0.0106f, 0.0132f];
    public static readonly string[] TerminalRows = ["a", "b", "c", "d", "e", "f", "g", "h", "i", "j"];
    public static readonly string[] RailRows = ["top+", "top-", "bot-", "bot+"];

    public BreadboardKind Kind { get; }
    public int Columns { get; }
    public int RailHoles { get; }
    public int NetCount => Columns * 2 + RailRows.Length;
    public int HoleCount => Columns * TerminalRows.Length + RailHoles * RailRows.Length;

    public Breadboard(BreadboardKind kind)
    {
        Kind = kind;
        (Columns, RailHoles) = kind == BreadboardKind.Points830 ? (63, 50) : (30, 25);
    }

    public bool IsValid(Hole h) =>
        TerminalRows.Contains(h.Row) ? h.Column >= 1 && h.Column <= Columns
        : RailRows.Contains(h.Row) && h.Column >= 1 && h.Column <= RailHoles;

    /// <summary>Red del hueco: 1..Columns lado a-e, Columns+1..2*Columns lado f-j, después los rieles.</summary>
    public int NetOf(Hole h)
    {
        if (!IsValid(h)) throw new ArgumentOutOfRangeException(nameof(h), $"Hueco {h} fuera de la protoboard.");
        var r = Array.IndexOf(TerminalRows, h.Row);
        if (r >= 0) return (r < 5 ? 0 : Columns) + h.Column;
        // shortcut: cada riel es una sola red; algunas 830 lo parten en el medio, se contempla cuando haya catálogo de protoboards
        return Columns * 2 + Array.IndexOf(RailRows, h.Row) + 1;
    }

    public IEnumerable<Hole> Holes()
    {
        foreach (var row in TerminalRows)
            for (var c = 1; c <= Columns; c++) yield return new Hole(row, c);
        foreach (var row in RailRows)
            for (var c = 1; c <= RailHoles; c++) yield return new Hole(row, c);
    }

    /// <summary>Posición del hueco en la superficie (y = 0), con la misma geometría que la biblioteca 3D.</summary>
    public Vector3 Position(Hole h)
    {
        if (!IsValid(h)) throw new ArgumentOutOfRangeException(nameof(h), $"Hueco {h} fuera de la protoboard.");
        var r = Array.IndexOf(TerminalRows, h.Row);
        if (r >= 0)
        {
            var z = RowDepth[r % 5] * (r < 5 ? -1 : 1);
            return new Vector3((h.Column - (Columns + 1) / 2f) * Pitch, 0, z);
        }
        var railZ = Array.IndexOf(RailRows, h.Row) switch { 0 => 0.0215f, 1 => 0.0195f, 2 => -0.0195f, _ => -0.0215f };
        // Los rieles van en grupos de 5 con un hueco de separación.
        var x = (h.Column - 1 + (h.Column - 1) / 5 - (RailHoles + RailHoles / 5 - 1) / 2f) * Pitch;
        return new Vector3(x, 0, railZ);
    }

    /// <summary>Hueco de riel más cercano a una columna de las tiras.</summary>
    public Hole NearestRailHole(string railRow, int column)
    {
        var x = Position(new Hole("a", column)).X;
        var best = new Hole(railRow, 1);
        for (var c = 1; c <= RailHoles; c++)
        {
            var h = new Hole(railRow, c);
            if (MathF.Abs(Position(h).X - x) < MathF.Abs(Position(best).X - x)) best = h;
        }
        return best;
    }
}
