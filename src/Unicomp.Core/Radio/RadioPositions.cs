// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Numerics;
using Unicomp.Core.Mechanics;
using Unicomp.Core.Physics;

namespace Unicomp.Core.Radio;

/// <summary>
/// Dónde está la antena de cada pieza (§2.5). Las piezas colocadas en el 3D dan su sitio en metros; las que la pestaña Mecánica sujeta a un cuerpo
/// (<see cref="MechPart.Device"/>) van donde esté ese cuerpo: con la física en marcha, donde lo dejó el último paso; si no, su pose.
/// </summary>
public static class RadioPositions
{
    /// <summary>La posición (m) de cada pieza eléctrica que la mecánica sujeta; las demás no aparecen.</summary>
    /// <remarks>
    /// shortcut: la mecánica y la mesa del 3D comparten origen (el del mundo), y la antena es el origen de la pieza, no el punto de su modelo donde
    /// está la antena; si un montaje las separa, el error es el tamaño de la pieza.
    /// </remarks>
    public static Dictionary<string, Vector3> FromMechanics(MechanicsModel model, PhysicsScene? scene = null)
    {
        ArgumentNullException.ThrowIfNull(model);
        var positions = new Dictionary<string, Vector3>(StringComparer.Ordinal);
        foreach (var part in model.Parts)
        {
            if (part.Device is not { Length: > 0 } reference) continue;
            var frame = scene?.FrameOf(part.Id) ?? Rigid.FromPose(part.Pose);
            positions[reference] = new Vector3((float)(frame.T.X * 1e-3), (float)(frame.T.Y * 1e-3), (float)(frame.T.Z * 1e-3));
        }

        return positions;
    }
}
