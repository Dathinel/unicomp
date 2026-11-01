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
    /// <summary>Rieles partidos por la mitad (algunas 830 vienen así; D-005). Por defecto continuos; el montaje lo guarda en Layout3D.SplitRails.</summary>
    public bool SplitRails { get; init; }
    public int NetCount => Columns * 2 + RailRows.Length * (SplitRails ? 2 : 1);
    public int HoleCount => Columns * TerminalRows.Length + RailHoles * RailRows.Length;

    public Breadboard(BreadboardKind kind)
    {
        Kind = kind;
        (Columns, RailHoles) = kind == BreadboardKind.Points830 ? (63, 50) : (30, 25);
    }

    /// <summary>El tipo por el id del catálogo (<c>Protoboard_830</c>, <c>Protoboard_400</c>; la protoboard por defecto de los ajustes); null si no es una conocida.</summary>
    public static BreadboardKind? KindOf(string? definitionId) => definitionId?.ToUpperInvariant() switch
    {
        "PROTOBOARD_830" => BreadboardKind.Points830,
        "PROTOBOARD_400" => BreadboardKind.Points400,
        _ => null,
    };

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
        if (r >= 0) return new Vector3(TerminalX(h.Column), 0, TerminalZ(r));
        return new Vector3(RailX(h.Column), 0, RailZ(Array.IndexOf(RailRows, h.Row)));
    }

    private float TerminalX(int column) => (column - (Columns + 1) / 2f) * Pitch;
    private static float TerminalZ(int row) => row < 5 ? RowDepth[row] : -RowDepth[9 - row];
    // Los rieles van en grupos de 5 con un hueco de separación: la columna ocupa el puesto c-1 más un hueco por cada grupo anterior.
    private float RailX(int column) => (RailSlot(column) - (RailHoles + RailHoles / 5 - 2) / 2f) * Pitch;
    private static float RailZ(int rail) => rail switch { 0 => -0.02159f, 1 => -0.01905f, 2 => 0.01905f, _ => 0.02159f };
    private static int RailSlot(int column) => column - 1 + (column - 1) / 5;
    private static bool IsRailGap(int slot) => slot % 6 == 5;
    private static int RailColumn(int slot) => slot - slot / 6 + 1;

    /// <summary>Hueco más cercano a un punto de la superficie (solo cuentan x y z) y a qué distancia queda. Las 14 filas tienen z fija y las columnas van a paso, así que basta la columna que cae por redondeo y sus dos vecinas (por si el punto queda a medio paso) en cada fila, con la misma fórmula y el mismo orden que recorrer los 830 huecos.</summary>
    public (Hole Hole, float Distance) NearestHole(Vector3 point)
    {
        var best = new Hole("a", 1);
        var bestDistance = float.MaxValue;
        int column = Math.Clamp((int)MathF.Round(point.X / Pitch + (Columns + 1) / 2f), 1, Columns);
        int lastSlot = RailSlot(RailHoles);
        int slot = Math.Clamp((int)MathF.Round(point.X / Pitch + (RailHoles + RailHoles / 5 - 2) / 2f), 0, lastSlot);
        for (var r = 0; r < TerminalRows.Length; r++)
            for (var c = Math.Max(1, column - 1); c <= Math.Min(Columns, column + 1); c++)
                Consider(new Hole(TerminalRows[r], c), TerminalX(c), TerminalZ(r));
        for (var i = 0; i < RailRows.Length; i++)
            for (var s = Math.Max(0, slot - 1); s <= Math.Min(lastSlot, slot + 1); s++)
                if (!IsRailGap(s)) Consider(new Hole(RailRows[i], RailColumn(s)), RailX(RailColumn(s)), RailZ(i));
        return (best, bestDistance);

        void Consider(Hole h, float x, float z)
        {
            var d = MathF.Sqrt((x - point.X) * (x - point.X) + (z - point.Z) * (z - point.Z));
            if (d < bestDistance) (best, bestDistance) = (h, d);
        }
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
