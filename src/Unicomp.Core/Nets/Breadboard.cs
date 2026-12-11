// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text.Json.Serialization;
using Unicomp.Core.Geometry;

namespace Unicomp.Core.Nets;

public enum BreadboardKind { Points830, Points400 }

/// <summary>Hueco: fila a-e (lado +z), f-j (lado -z) o riel (top+, top-, bot-, bot+), columna desde 1 y placa (0 la primera; el JSON solo la escribe si no es la primera). Se escribe «c10» en la primera placa y «2:j30» en las demás.</summary>
public readonly record struct Hole(string Row, int Column, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] int Board = 0)
{
    public override string ToString() => Board == 0 ? $"{Row}{Column}" : $"{Board + 1}:{Row}{Column}";

    /// <summary>«c10», «top+5» o, con placa, «2:j30» (sin prefijo es la primera); false si no tiene esa forma.</summary>
    public static bool TryParse(string? text, out Hole hole)
    {
        hole = default;
        var rest = text.AsSpan();
        int board = 1;
        int colon = rest.IndexOf(':');
        if (colon >= 0 && (!int.TryParse(rest[..colon], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out board) || board < 1)) return false;
        rest = rest[(colon + 1)..];
        int digit = rest.IndexOfAnyInRange('0', '9');
        if (digit <= 0 || !int.TryParse(rest[digit..], out int column)) return false;
        hole = new Hole(rest[..digit].ToString(), column, board - 1);
        return true;
    }

    /// <summary>Para la barra de estado: «Fila c · columna 12» o «Riel + superior · 5»; en otra placa, «Placa 2 · …».</summary>
    public string Describe() => (Board == 0 ? "" : $"Placa {Board + 1} · ") + (Row.Length == 1
        ? $"Fila {Row} · columna {Column}"
        : $"Riel {(Row[^1] == '+' ? "+" : "−")} {(Row.StartsWith("top", StringComparison.Ordinal) ? "superior" : "inferior")} · {Column}");
}

/// <summary>Protoboard en la mesa: tipo, dónde queda su centro (x, z; la superficie siempre en y = 0), giro en pasos de 90° y si trae los rieles partidos (D-005).</summary>
public sealed record BoardPlacement(BreadboardKind Kind, Vector3 Position = default, float RotationDegrees = 0, bool SplitRails = false);

/// <summary>Una protoboard: columnas de 5 huecos a cada lado del canal y cuatro rieles; cada hueco cae en una red. Sola vale como la única placa de un montaje; varias van en un <see cref="BoardSet"/>.</summary>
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
    /// <summary>Qué placa es en el montaje (Hole.Board) y dónde empiezan sus redes: cada placa numera las suyas a continuación de la anterior.</summary>
    public int Index { get; init; }
    public int NetBase { get; init; }
    /// <summary>Centro en la mesa y giro (pasos de 90°).</summary>
    public Vector3 Origin { get; init; }
    public float RotationDegrees { get; init; }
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

    /// <summary>Media anchura y medio fondo del cuerpo, sin girar.</summary>
    public static (float X, float Z) HalfSize(BreadboardKind kind) => kind == BreadboardKind.Points830 ? (0.0825f, 0.0275f) : (0.0415f, 0.0275f);

    /// <summary>Caja del cuerpo en la mesa, de la base a la superficie.</summary>
    public Aabb Bounds
    {
        get
        {
            var (x, z) = HalfSize(Kind);
            return new Aabb(new Vector3(-x, -SurfaceHeight, -z), new Vector3(x, 0, z)).Placed(Origin.ToNumerics(), RotationDegrees);
        }
    }

    /// <summary>El hueco de esa fila y columna en esta placa.</summary>
    public Hole At(string row, int column) => new(row, column, Index);

    public bool IsValid(Hole h) =>
        h.Board == Index && (TerminalRows.Contains(h.Row) ? h.Column >= 1 && h.Column <= Columns
        : RailRows.Contains(h.Row) && h.Column >= 1 && h.Column <= RailHoles);

    /// <summary>Red del hueco: 1..Columns lado a-e, Columns+1..2*Columns lado f-j, después los rieles.</summary>
    public int NetOf(Hole h)
    {
        if (!IsValid(h)) throw new ArgumentOutOfRangeException(nameof(h), $"Hueco {h} fuera de la protoboard.");
        var r = Array.IndexOf(TerminalRows, h.Row);
        if (r >= 0) return NetBase + (r < 5 ? 0 : Columns) + h.Column;
        var half = SplitRails && h.Column > RailHoles / 2 ? RailRows.Length : 0;
        return NetBase + Columns * 2 + Array.IndexOf(RailRows, h.Row) + half + 1;
    }

    public IEnumerable<Hole> Holes()
    {
        foreach (var row in TerminalRows)
            for (var c = 1; c <= Columns; c++) yield return At(row, c);
        foreach (var row in RailRows)
            for (var c = 1; c <= RailHoles; c++) yield return At(row, c);
    }

    /// <summary>Posición del hueco en la superficie (y = 0) de la mesa, con la misma geometría que la biblioteca 3D.</summary>
    public Vector3 Position(Hole h) => ToWorld(LocalPosition(h));

    /// <summary>Posición del hueco respecto al centro de la placa, sin girar.</summary>
    public Vector3 LocalPosition(Hole h)
    {
        if (!IsValid(h)) throw new ArgumentOutOfRangeException(nameof(h), $"Hueco {h} fuera de la protoboard.");
        var r = Array.IndexOf(TerminalRows, h.Row);
        if (r >= 0) return new Vector3(TerminalX(h.Column), 0, TerminalZ(r));
        return new Vector3(RailX(h.Column), 0, RailZ(Array.IndexOf(RailRows, h.Row)));
    }

    /// <summary>De la placa (centro en el origen, sin girar) a la mesa.</summary>
    public Vector3 ToWorld(Vector3 local) => Origin + Turn(local, Quarter(RotationDegrees));

    private Vector3 ToLocal(Vector3 world) => Turn(world - Origin, (4 - Quarter(RotationDegrees)) % 4);

    /// <summary>Cuartos de vuelta de un giro en grados (0..3).</summary>
    public static int Quarter(float degrees) => (((int)MathF.Round(degrees / 90) % 4) + 4) % 4;

    /// <summary>Gira sobre y en cuartos de vuelta, exacto (como <see cref="Vector3.RotateY"/> a 90°, sin el error del coseno).</summary>
    public static Vector3 Turn(Vector3 v, int quarters) => quarters switch
    {
        1 => new(v.Z, v.Y, -v.X),
        2 => new(-v.X, v.Y, -v.Z),
        3 => new(-v.Z, v.Y, v.X),
        _ => v,
    };

    /// <summary>Columna de la zona de tiras que cae junto a un hueco de riel (top+22 está junto a la columna 28 en la de 830): los manuales cuentan los rieles así.</summary>
    public int ColumnBeside(Hole railHole) => Math.Clamp((int)MathF.Round(RailX(railHole.Column) / Pitch + (Columns + 1) / 2f), 1, Columns);

    private float TerminalX(int column) => (column - (Columns + 1) / 2f) * Pitch;
    private static float TerminalZ(int row) => row < 5 ? RowDepth[row] : -RowDepth[9 - row];
    // Los rieles van en grupos de 5 con un hueco de separación: la columna ocupa el puesto c-1 más un hueco por cada grupo anterior.
    private float RailX(int column) => (RailSlot(column) - (RailHoles + RailHoles / 5 - 2) / 2f) * Pitch;
    private static float RailZ(int rail) => rail switch { 0 => -0.02159f, 1 => -0.01905f, 2 => 0.01905f, _ => 0.02159f };
    private static int RailSlot(int column) => column - 1 + (column - 1) / 5;
    private static bool IsRailGap(int slot) => slot % 6 == 5;
    private static int RailColumn(int slot) => slot - slot / 6 + 1;

    /// <summary>Hueco más cercano a un punto de la superficie (solo cuentan x y z) y a qué distancia queda. Las 14 filas tienen z fija y las columnas van a paso, así que basta la columna que cae por redondeo y sus dos vecinas (por si el punto queda a medio paso) en cada fila, con la misma fórmula y el mismo orden que recorrer los 830 huecos. Entre dos huecos a la misma distancia (a menos de <see cref="TieDistance"/>) gana el primero de ese orden, el de columna menor: se decide en coordenadas de la placa, así que no depende de dónde esté en la mesa.</summary>
    public (Hole Hole, float Distance) NearestHole(Vector3 point)
    {
        point = ToLocal(point);
        var best = At("a", 1);
        var bestDistance = float.MaxValue;
        int column = Math.Clamp((int)MathF.Round(point.X / Pitch + (Columns + 1) / 2f), 1, Columns);
        int lastSlot = RailSlot(RailHoles);
        int slot = Math.Clamp((int)MathF.Round(point.X / Pitch + (RailHoles + RailHoles / 5 - 2) / 2f), 0, lastSlot);
        for (var r = 0; r < TerminalRows.Length; r++)
            for (var c = Math.Max(1, column - 1); c <= Math.Min(Columns, column + 1); c++)
                Consider(At(TerminalRows[r], c), TerminalX(c), TerminalZ(r));
        for (var i = 0; i < RailRows.Length; i++)
            for (var s = Math.Max(0, slot - 1); s <= Math.Min(lastSlot, slot + 1); s++)
                if (!IsRailGap(s)) Consider(At(RailRows[i], RailColumn(s)), RailX(RailColumn(s)), RailZ(i));
        return (best, bestDistance);

        void Consider(Hole h, float x, float z)
        {
            var d = MathF.Sqrt((x - point.X) * (x - point.X) + (z - point.Z) * (z - point.Z));
            if (d < bestDistance - TieDistance) (best, bestDistance) = (h, d);
        }
    }

    /// <summary>Por debajo de esto dos huecos están igual de lejos: es más que el error de coma flotante de llevar un punto de la mesa a la placa.</summary>
    public const float TieDistance = 0.00001f;

    /// <summary>Hueco de riel más cercano a una columna de las tiras.</summary>
    public Hole NearestRailHole(string railRow, int column)
    {
        var x = LocalPosition(At("a", column)).X;
        var best = At(railRow, 1);
        for (var c = 1; c <= RailHoles; c++)
        {
            var h = At(railRow, c);
            if (MathF.Abs(LocalPosition(h).X - x) < MathF.Abs(LocalPosition(best).X - x)) best = h;
        }
        return best;
    }
}
