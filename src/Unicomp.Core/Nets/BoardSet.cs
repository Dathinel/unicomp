// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Diagnostics.CodeAnalysis;
using Unicomp.Core.Geometry;

namespace Unicomp.Core.Nets;

/// <summary>Las protoboards de un montaje, cada una en su sitio de la mesa. Un hueco lleva su placa (<see cref="Hole.Board"/>) y cada placa tiene sus propias redes: solo un cable une dos placas, aunque estén pegadas.</summary>
public sealed class BoardSet
{
    /// <summary>A esta distancia de borde a borde, una placa que se acerca a otra se pega a ella (el imán).</summary>
    public const float SnapDistance = 0.012f;

    public IReadOnlyList<Breadboard> Boards { get; }

    public BoardSet(IEnumerable<BoardPlacement> placements)
    {
        ArgumentNullException.ThrowIfNull(placements);
        var boards = new List<Breadboard>();
        int net = 0;
        foreach (var p in placements)
        {
            var board = new Breadboard(p.Kind) { SplitRails = p.SplitRails, Index = boards.Count, NetBase = net, Origin = p.Position, RotationDegrees = p.RotationDegrees };
            net += board.NetCount;
            boards.Add(board);
        }
        Boards = boards;
    }

    private BoardSet(Breadboard single) => Boards = [single];

    /// <summary>Una placa sola es el montaje de una sola placa.</summary>
    [return: NotNullIfNotNull(nameof(board))]
    public static implicit operator BoardSet?(Breadboard? board) => board is null ? null : new BoardSet(board);

    [return: NotNullIfNotNull(nameof(board))]
    public static BoardSet? FromBreadboard(Breadboard? board) => board;

    public bool IsValid(Hole h) => h.Board >= 0 && h.Board < Boards.Count && Boards[h.Board].IsValid(h);

    /// <summary>Red del hueco, única entre todas las placas.</summary>
    public int NetOf(Hole h) => Of(h).NetOf(h);

    /// <summary>Junto a qué columna cae un hueco de riel; null si no es de riel o no es de estas placas.</summary>
    public int? ColumnBeside(Hole h) => h.Row.Length > 1 && IsValid(h) ? Boards[h.Board].ColumnBeside(h) : null;

    public Vector3 Position(Hole h) => Of(h).Position(h);

    /// <summary>Giro en la mesa de una pieza que en su placa va girada <paramref name="onBoard"/> grados (el «rotation» de un paso de guía se escribe respecto a la placa: «fila c, columnas 10 a 14» lo sigue siendo con la placa girada).</summary>
    public float TableRotation(Hole h, float onBoard) => (((onBoard + (h.Board >= 0 && h.Board < Boards.Count ? Boards[h.Board].RotationDegrees : 0)) % 360) + 360) % 360;

    public IEnumerable<Hole> Holes() => Boards.SelectMany(b => b.Holes());

    /// <summary>Hueco más cercano de cualquier placa a un punto de la superficie y a qué distancia queda.</summary>
    public (Hole Hole, float Distance) NearestHole(Vector3 point)
    {
        var best = Boards[0].NearestHole(point);
        for (var i = 1; i < Boards.Count; i++)
            if (Boards[i].NearestHole(point) is var other && other.Distance < best.Distance) best = other;
        return best;
    }

    /// <summary>Hueco de riel de esa placa más cercano a una columna de sus tiras.</summary>
    public Hole NearestRailHole(string railRow, int column, int board = 0) => Boards[board].NearestRailHole(railRow, column);

    /// <summary>Placa cuyo cuerpo (ensanchado <paramref name="margin"/>) cubre ese punto de la mesa; null si ninguna.</summary>
    public int? BoardAt(Vector3 point, float margin = 0)
    {
        foreach (var b in Boards)
        {
            var box = b.Bounds;
            if (point.X >= box.Min.X - margin && point.X <= box.Max.X + margin && point.Z >= box.Min.Z - margin && point.Z <= box.Max.Z + margin) return b.Index;
        }
        return null;
    }

    private Breadboard Of(Hole h) =>
        h.Board >= 0 && h.Board < Boards.Count ? Boards[h.Board] : throw new ArgumentOutOfRangeException(nameof(h), $"Hueco {h} fuera de la protoboard.");

    /// <summary>Rectángulo que ocupa la placa en la mesa.</summary>
    public static (float MinX, float MaxX, float MinZ, float MaxZ) Rect(BoardPlacement placement)
    {
        ArgumentNullException.ThrowIfNull(placement);
        var (x, z) = Breadboard.HalfSize(placement.Kind);
        if (Breadboard.Quarter(placement.RotationDegrees) % 2 == 1) (x, z) = (z, x);
        return (placement.Position.X - x, placement.Position.X + x, placement.Position.Z - z, placement.Position.Z + z);
    }

    /// <summary>Lo que la placa ocupa en la mesa, para cruzarlo con las piezas sueltas.</summary>
    public static FloorRect Floor(BoardPlacement placement)
    {
        var r = Rect(placement);
        return new FloorRect((r.MinX + r.MaxX) / 2, (r.MinZ + r.MaxZ) / 2, (r.MaxX - r.MinX) / 2, (r.MaxZ - r.MinZ) / 2);
    }

    /// <summary>Ancho del rótulo «Placa N» y lo que se separa del borde de su placa.</summary>
    public const float TagWidth = 0.022f;
    private const float TagGap = 0.012f;

    /// <summary>Dónde va el rótulo «Placa N» de esa placa: junto a su borde izquierdo o, si ahí hay otra placa, junto al primer borde libre (derecho, fondo, frente); con los cuatro tapados, sobre su canal central.</summary>
    public Vector3 TagSpot(int index)
    {
        var b = Boards[index];
        var (x, z) = Breadboard.HalfSize(b.Kind);
        foreach (var local in new[] { new Vector3(-x - TagGap, 0, 0), new Vector3(x + TagGap, 0, 0), new Vector3(0, 0, -z - TagGap), new Vector3(0, 0, z + TagGap) })
        {
            var at = b.ToWorld(local);
            if (BoardAt(at, TagWidth / 2) is null) return at;
        }
        return b.Origin;
    }

    /// <summary>Las dos placas se pisan (tocarse por el borde no cuenta: así quedan pegadas).</summary>
    public static bool Overlap(BoardPlacement a, BoardPlacement b)
    {
        const float touch = 0.0002f;
        var (ra, rb) = (Rect(a), Rect(b));
        return ra.MinX < rb.MaxX - touch && rb.MinX < ra.MaxX - touch && ra.MinZ < rb.MaxZ - touch && rb.MinZ < ra.MaxZ - touch;
    }

    /// <summary>Dónde queda una placa que se suelta en <paramref name="wanted"/>: si su borde queda a menos de <see cref="SnapDistance"/> del de otra, se pega a ella lado con lado y se alinea (centros iguales, bordes enrasados o, si no, a paso de hueco) como las protoboards reales al encajar. <paramref name="moving"/> es su índice en <paramref name="boards"/> (-1 si es nueva).</summary>
    public static BoardPlacement Snap(IReadOnlyList<BoardPlacement> boards, int moving, BoardPlacement wanted)
    {
        ArgumentNullException.ThrowIfNull(boards);
        ArgumentNullException.ThrowIfNull(wanted);
        var r = Rect(wanted);
        float best = SnapDistance;
        (float Dx, float Dz)? shift = null;
        for (var i = 0; i < boards.Count; i++)
        {
            if (i == moving) continue;
            var o = Rect(boards[i]);
            bool facingZ = MathF.Min(r.MaxX, o.MaxX) > MathF.Max(r.MinX, o.MinX), facingX = MathF.Min(r.MaxZ, o.MaxZ) > MathF.Max(r.MinZ, o.MinZ);
            var other = boards[i].Position;
            foreach (var (gap, alongZ) in new[] { (o.MaxZ - r.MinZ, true), (o.MinZ - r.MaxZ, true), (o.MaxX - r.MinX, false), (o.MinX - r.MaxX, false) })
            {
                if (MathF.Abs(gap) >= best || !(alongZ ? facingZ : facingX)) continue;
                best = MathF.Abs(gap);
                shift = alongZ
                    ? (Align(wanted.Position.X, other.X, r.MinX, o.MinX, r.MaxX, o.MaxX), gap)
                    : (gap, Align(wanted.Position.Z, other.Z, r.MinZ, o.MinZ, r.MaxZ, o.MaxZ));
            }
        }
        return shift is { } s ? wanted with { Position = new Vector3(wanted.Position.X + s.Dx, 0, wanted.Position.Z + s.Dz) } : wanted with { Position = new Vector3(wanted.Position.X, 0, wanted.Position.Z) };

        // Lo que hay que correr la placa a lo largo del borde compartido.
        static float Align(float center, float otherCenter, float min, float otherMin, float max, float otherMax)
        {
            if (MathF.Abs(center - otherCenter) <= SnapDistance) return otherCenter - center;
            if (MathF.Abs(min - otherMin) <= SnapDistance) return otherMin - min;
            if (MathF.Abs(max - otherMax) <= SnapDistance) return otherMax - max;
            return MathF.Round((center - otherCenter) / Breadboard.Pitch) * Breadboard.Pitch - (center - otherCenter);
        }
    }

    /// <summary>Sitio para una placa más: pegada por el lado largo a la última, hacia +z (hacia quien mira), y más allá si ahí ya hay otra o algo suelto en la mesa (<paramref name="taken"/>). La primera va al centro de la mesa.</summary>
    public static BoardPlacement Beside(IReadOnlyList<BoardPlacement> boards, BreadboardKind kind, bool splitRails = false, IReadOnlyList<FloorRect>? taken = null)
    {
        ArgumentNullException.ThrowIfNull(boards);
        if (boards.Count == 0) return new BoardPlacement(kind, SplitRails: splitRails);
        var last = boards[^1];
        int quarter = Breadboard.Quarter(last.RotationDegrees);
        float step = Breadboard.HalfSize(last.Kind).Z + Breadboard.HalfSize(kind).Z;
        var placed = new BoardPlacement(kind, last.Position + Breadboard.Turn(new Vector3(0, 0, step), quarter), quarter * 90, splitRails);
        while (boards.Any(b => Overlap(b, placed)) || (taken?.Any(Floor(placed).Overlaps) ?? false))
            placed = placed with { Position = placed.Position + Breadboard.Turn(new Vector3(0, 0, 2 * Breadboard.HalfSize(kind).Z), quarter) };
        return placed;
    }
}
