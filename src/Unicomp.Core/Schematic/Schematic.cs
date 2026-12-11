// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Geometry;

namespace Unicomp.Core.Schematic;

/// <summary>Símbolo en el esquema: origen en rejilla, giro en cuartos de vuelta y volteado horizontal (antes del giro). LabelOffset: a dónde arrastró el alumno la referencia y el valor desde su ancla, en coordenadas del esquema (null, sin mover; opcional en montaje.json). Unit: canal de una pieza de varios símbolos (U1:A = 0, U1:B = 1). Compact: la caja de un módulo enseña solo los pines cableados. Shown: los pines que enseña la caja compacta, separados por espacios y en el orden de sus filas (lo fija AutoLayoutSchematic.Fill: un pin nuevo va al final y uno descableado se queda, así no se corren las filas).</summary>
public sealed record SymbolPlacement(string Reference, Point2 Position, int Rotation = 0, bool Mirrored = false, Point2? LabelOffset = null, int Unit = 0, bool Compact = false, string? Shown = null)
{
    /// <summary>Punto del símbolo (SymbolShapes, sin girar) a coordenadas del esquema.</summary>
    public Point2 ToWorld(Point2 local)
    {
        var d = Turn(local);
        return new Point2(Position.X + d.X, Position.Y + d.Y);
    }

    /// <summary>Dirección del símbolo, volteada y girada como él.</summary>
    public Point2 Turn(Point2 local)
    {
        var (x, y) = (Mirrored ? -local.X : local.X, local.Y);
        for (var q = (Rotation % 4 + 4) % 4; q > 0; q--) (x, y) = (-y, x);
        return new Point2(x, y);
    }
}

/// <summary>Polilínea ortogonal del cable lógico WireId. Gap > 0: el tramo Points[Gap - 1] → Points[Gap] no se dibuja; cada lado acaba en una etiqueta con el nombre de la red (señales largas).</summary>
public sealed record WireSegments(string WireId, IReadOnlyList<Point2> Points, int Gap = 0)
{
    /// <summary>Los tramos que se dibujan.</summary>
    public IEnumerable<Segment> Drawn()
    {
        for (var i = 1; i < Points.Count; i++)
            if (i != Gap) yield return new Segment(Points[i - 1], Points[i]);
    }
}

/// <summary>Vista esquemática del Circuit: posición de cada símbolo y segmentos de cada cable.</summary>
public sealed class Schematic
{
    public List<SymbolPlacement> Symbols { get; init; } = [];
    public List<WireSegments> Wires { get; init; } = [];
    /// <summary>El alumno ya colocó algo a mano (mover, girar, cablear aquí): desde entonces el esquema solo rellena lo que falte. Mientras es false se vuelve a ordenar entero cada vez que cambia el circuito (D-012). Un archivo que no lo dice (anterior a D-012, o de otra versión del formato) se respeta: por eso nace en true y solo el montaje nuevo lo pone a false.</summary>
    public bool Manual { get; set; } = true;

    public SymbolPlacement? SymbolOf(string reference, int unit = 0) => Symbols.FirstOrDefault(s => s.Reference == reference && s.Unit == unit);

    public void Place(SymbolPlacement symbol)
    {
        ArgumentNullException.ThrowIfNull(symbol);
        Symbols.RemoveAll(s => s.Reference == symbol.Reference && s.Unit == symbol.Unit);
        Symbols.Add(symbol);
    }

    public void Remove(string reference) => Symbols.RemoveAll(s => s.Reference == reference);
}
