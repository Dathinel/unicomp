// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

namespace Unicomp.Core.Fabrication;

/// <summary>Una ranura de encaje encontrada en un dibujo de corte: su centro, su ancho dibujado y el juego sobre el espesor de la pestaña.</summary>
public sealed record SlotFound(Pt Center, double Width, double Length, double Play)
{
    public bool Fits => Play >= SlotRule.Min - 1e-9 && Play <= SlotRule.Max + 1e-9;
}

/// <summary>
/// La regla Slot (diseno-mecanica.md §5.1) sobre un dibujo de corte ya sin kerf (lo dibujado, como lo lee <see cref="SheetImport"/>):
/// cada agujero rectangular cuyo lado corto ronda el espesor es una ranura, y su ancho menos el espesor real de la pestaña tiene que
/// quedar en [0, 0,2] mm. Sirve para un SVG o DXF que viene de fuera o del exportador.
/// </summary>
public static class SlotRule
{
    public const double Min = 0, Max = 0.2;

    public static List<SlotFound> Check(Drawing2D drawing, double thickness)
    {
        ArgumentNullException.ThrowIfNull(drawing);
        var loops = drawing.Polylines.Where(p => p.Layer == Layer.Cut && p.Closed).ToList();
        var flat = loops.Select(p => Geometry2D.Flatten(p)).ToList();
        var found = new List<SlotFound>();
        for (int i = 0; i < loops.Count; i++)
        {
            var v = loops[i].Vertices;
            if (v.Count != 4 || v.Any(x => Math.Abs(x.Bulge) > 1e-9)) continue;
            // Un agujero: dentro de otro contorno.
            if (!flat.Where((_, k) => k != i).Any(o => Geometry2D.Contains(o, flat[i][0]))) continue;
            Pt a = v[1].P - v[0].P, b = v[2].P - v[1].P;
            // Rectángulo: los cuatro ángulos rectos (un trapecio con uno solo no es una ranura).
            if (Enumerable.Range(0, 4).Any(k => Math.Abs(Pt.Dot((v[(k + 1) % 4].P - v[k].P).Unit, (v[(k + 2) % 4].P - v[(k + 1) % 4].P).Unit)) > 1e-3)) continue;
            double w = Math.Min(a.Length, b.Length), l = Math.Max(a.Length, b.Length);
            if (w < 0.5 * thickness || w > 1.5 * thickness || l < 1.5 * w) continue;
            var c = new Pt(v.Average(x => x.X), v.Average(x => x.Y));
            found.Add(new SlotFound(c, w, l, w - thickness));
        }
        return found;
    }
}
