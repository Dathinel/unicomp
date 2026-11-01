using Unicomp.Core.Geometry;

namespace Unicomp.Core.Nets;

public enum BreadboardKind { Points830, Points400 }

/// <summary>Hueco: fila a-e (lado -z), f-j (lado +z) o riel (top+, top-, bot-, bot+) y columna desde 1.</summary>
public readonly record struct Hole(string Row, int Column)
{
    public override string ToString() => $"{Row}{Column}";

    /// <summary>Para la barra de estado: «Fila c · columna 12» o «Riel + superior · 5».</summary>
    public string Describe() => Row.Length == 1
        ? $"Fila {Row} · columna {Column}"
        : $"Riel {(Row[^1] == '+' ? "+" : "−")} {(Row.StartsWith("top", StringComparison.Ordinal) ? "superior" : "inferior")} · {Column}";
}

/// <summary>Protoboard: columnas de 5 huecos a cada lado del canal y cuatro rieles; cada hueco cae en una red.</summary>
public sealed class Breadboard
{
    public const float Pitch = 0.00254f;
    /// <summary>Alto de la superficie sobre el origen del GLB de la biblioteca (origen en el centro de la base).</summary>
    public const float SurfaceHeight = 0.0085f;
    // Filas a-e en +z (a la más lejana del canal) y f-j en -z, como el catálogo de la biblioteca (y de Blender = -z de glTF).
    private static readonly float[] RowDepth = [0.01397f, 0.01143f, 0.00889f, 0.00635f, 0.00381f];
    public static readonly string[] TerminalRows = ["a", "b", "c", "d", "e", "f", "g", "h", "i", "j"];
    public static readonly string[] RailRows = ["top+", "top-", "bot-", "bot+"];

    public BreadboardKind Kind { get; }
    public int Columns { get; }
    public int RailHoles { get; }
    /// <summary>Rieles partidos por la mitad (algunas 830 vienen así). Provisional (D-005): por defecto continuos, sin guardar en el montaje ni elegir en la app.</summary>
    public bool SplitRails { get; init; }
    public int NetCount => Columns * 2 + RailRows.Length * (SplitRails ? 2 : 1);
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
        var half = SplitRails && h.Column > RailHoles / 2 ? RailRows.Length : 0;
        return Columns * 2 + Array.IndexOf(RailRows, h.Row) + half + 1;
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
            var z = r < 5 ? RowDepth[r] : -RowDepth[9 - r];
            return new Vector3((h.Column - (Columns + 1) / 2f) * Pitch, 0, z);
        }
        var railZ = Array.IndexOf(RailRows, h.Row) switch { 0 => -0.02159f, 1 => -0.01905f, 2 => 0.01905f, _ => 0.02159f };
        // Los rieles van en grupos de 5 con un hueco de separación.
        var x = (h.Column - 1 + (h.Column - 1) / 5 - (RailHoles + RailHoles / 5 - 2) / 2f) * Pitch;
        return new Vector3(x, 0, railZ);
    }

    /// <summary>Hueco más cercano a un punto de la superficie (solo cuentan x y z) y a qué distancia queda.</summary>
    public (Hole Hole, float Distance) NearestHole(Vector3 point)
    {
        var best = new Hole("a", 1);
        var bestDistance = float.MaxValue;
        foreach (var h in Holes())
        {
            var p = Position(h);
            var d = MathF.Sqrt((p.X - point.X) * (p.X - point.X) + (p.Z - point.Z) * (p.Z - point.Z));
            if (d < bestDistance) (best, bestDistance) = (h, d);
        }
        return (best, bestDistance);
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
