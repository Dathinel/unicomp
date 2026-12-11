// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Geometry;
using Unicomp.Core.Schematic;

namespace Unicomp.Core.Tests;

/// <summary>Rejilla de ocupación del enrutador del esquema: pasos libres, símbolos bloqueados, metas fuera y cruces.</summary>
public class OccupancyGridTests
{
    private static readonly List<Point2> Ends = [new(0, 0), new(6, 0)];

    private static bool SegmentCrossesOpenRect(Point2 a, Point2 b, Point2 min, Point2 max)
    {
        if (a.X == b.X)
        {
            if (a.X <= min.X || a.X >= max.X) return false;
            double lo = Math.Min(a.Y, b.Y), hi = Math.Max(a.Y, b.Y);
            return lo < max.Y && hi > min.Y;
        }

        if (a.Y == b.Y)
        {
            if (a.Y <= min.Y || a.Y >= max.Y) return false;
            double lo = Math.Min(a.X, b.X), hi = Math.Max(a.X, b.X);
            return lo < max.X && hi > min.X;
        }

        return false; // el enrutador solo traza ortogonal
    }

    [Fact]
    public void Un_paso_libre_devuelve_una_polilinea_ortogonal()
    {
        var grid = new OccupancyGrid([], Ends, 0.5f);
        var path = grid.Route(new Point2(0, 0), new Point2(6, 0));

        Assert.NotNull(path);
        for (int i = 1; i < path.Count; i++)
        {
            Assert.True(path[i - 1].X == path[i].X || path[i - 1].Y == path[i].Y, "segmento no ortogonal");
        }
    }

    [Fact]
    public void Un_simbolo_en_medio_se_rodea_no_se_atraviesa()
    {
        var box = (Bounds: (Min: new Point2(2, -1), Max: new Point2(4, 1)), Label: new Point2(4.5f, -1.5f));
        var grid = new OccupancyGrid([box], Ends, 0.5f);
        var path = grid.Route(new Point2(0, 0), new Point2(6, 0));

        Assert.NotNull(path);
        for (int i = 1; i < path.Count; i++)
        {
            Assert.False(SegmentCrossesOpenRect(path[i - 1], path[i], box.Bounds.Min, box.Bounds.Max),
                $"el tramo {path[i - 1]}→{path[i]} atraviesa el símbolo");
        }
    }

    [Fact]
    public void Una_meta_fuera_de_la_rejilla_devuelve_null_sin_excepcion()
    {
        var grid = new OccupancyGrid([], Ends, 0.5f);

        Assert.Null(grid.Route(new Point2(0, 0), new Point2(100, 0)));
        Assert.Null(grid.Route(new Point2(-50, 0), new Point2(6, 0)));
    }

    [Fact]
    public void Un_cable_marcado_no_bloquea_y_marcarlo_dos_veces_no_rompe_nada()
    {
        // Los cables cuestan pero no bloquean (se cruzan si rodear cuesta más): tras marcar dos veces el mismo
        // cable diagonal recto, el paso entre sus extremos sigue saliendo.
        var grid = new OccupancyGrid([], Ends, 0.5f);
        var wire = new List<Point2> { new(0, 2), new(3, 2), new(3, -2), new(6, -2) };
        grid.AddWire(wire);
        grid.AddWire(wire);

        Assert.NotNull(grid.Route(new Point2(0, 0), new Point2(6, 0)));
    }

    [Fact]
    public void Una_meta_amurallada_de_bloqueado_no_tiene_paso()
    {
        // El destino dentro de una caja bloqueada: sus vecinos son bloqueados y no son meta, así que nadie entra.
        var box = (Bounds: (Min: new Point2(-1, -1), Max: new Point2(1, 1)), Label: new Point2(0, -1.5f));
        var grid = new OccupancyGrid([box], [new Point2(5, 5)], 0f);
        Assert.Null(grid.Route(new Point2(5, 5), new Point2(0, 0)));
    }
}
