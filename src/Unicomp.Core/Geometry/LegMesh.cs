// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Catalog;
using Unicomp.Core.Layout3D;

namespace Unicomp.Core.Geometry;

/// <summary>Pata doblada (B9): la ruta del tubo que sustituye a la malla de la pata cuando su hueco no es el del modelo. Sale del cuerpo por donde salía la pata, baja hasta la altura de doblez, cruza hasta el hueco y entra hasta la profundidad de la punta; se pinta con <see cref="TubeMesh"/>.</summary>
public static class LegMesh
{
    public const float Radius = 0.0003f;
    /// <summary>Una radial dobla esto por debajo del asiento, para que el tramo horizontal no quede dentro del cuerpo.</summary>
    private const float BendBelowSeat = 0.001f;

    /// <summary>Nodo del GLB con la malla de la pata de ese pin (la biblioteca exporta <c>&lt;id&gt;_Pata_&lt;pin&gt;</c>).</summary>
    public static bool IsLegNode(string nodeName, string pin)
    {
        ArgumentNullException.ThrowIfNull(nodeName);
        return nodeName.EndsWith("_Pata_" + pin, StringComparison.Ordinal);
    }

    /// <summary>Ruta en el mundo de la pata <paramref name="pin"/> de la pieza clavada hasta <paramref name="hole"/> (posición del hueco en la superficie). <paramref name="legBox"/> es la caja de la malla original de la pata en el modelo: una axial (caja ancha) sale del cuerpo de lado a la altura de su tramo alto y dobla ahí; una radial (caja estrecha) cae recta y dobla bajo el asiento <paramref name="seatY"/>.</summary>
    public static WireRoute Route(Placement placement, PinDefinition pin, Aabb legBox, float seatY, Vector3 hole)
    {
        ArgumentNullException.ThrowIfNull(placement);
        ArgumentNullException.ThrowIfNull(pin);
        float top = legBox.Max.Y - Radius;
        bool axial = legBox.Max.X - legBox.Min.X > 4 * Radius;
        float exitX = axial ? (pin.Position.X >= 0 ? legBox.Min.X : legBox.Max.X) : pin.Position.X;
        float bend = axial ? top : MathF.Min(top, seatY) - BendBelowSeat;
        var target = (hole - placement.Position).RotateY(-placement.RotationDegrees);
        List<Vector3> local = [new(exitX, top, pin.Position.Z)];
        if (!axial) local.Add(new(exitX, bend, pin.Position.Z));
        local.Add(new(target.X, bend, target.Z));
        local.Add(new(target.X, pin.Position.Y, target.Z));
        return new WireRoute(WireShape.Straight, local.Select(p => p.RotateY(placement.RotationDegrees) + placement.Position).ToList());
    }
}
