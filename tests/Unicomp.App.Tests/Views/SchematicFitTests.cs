// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.App.Views.Canvas.Logic;

namespace Unicomp.App.Tests.Views;

/// <summary>Fallo 3 del repaso con ratón: el esquema se centra y se encuadra al abrirlo, sin ampliar más que el zoom de fábrica.</summary>
public sealed class SchematicFitTests
{
    [Fact]
    public void A_small_circuit_is_centered_at_the_default_zoom()
    {
        var (zoom, panX, panY) = SchematicFit.Compute(0, 0, 12, 8, 800, 600);

        Assert.Equal(SchematicFit.DefaultZoom, zoom);
        Assert.Equal(400, 6 * zoom + panX);
        Assert.Equal(300, 4 * zoom + panY);
    }

    [Theory]
    [InlineData(1.1f)]
    [InlineData(1 / 1.1f)]
    public void Zooming_keeps_the_grid_point_under_the_anchor_still(float factor)
    {
        const float zoom = 24, panX = 60, panY = 40, x = 400, y = 300;
        var (next, nextPanX, nextPanY) = SchematicFit.ZoomAt(zoom, panX, panY, factor, x, y);

        Assert.Equal(zoom * factor, next, 3);
        Assert.Equal((x - panX) / zoom, (x - nextPanX) / next, 3);
        Assert.Equal((y - panY) / zoom, (y - nextPanY) / next, 3);
    }

    [Fact]
    public void Zoom_stays_within_its_limits_and_returns_to_the_default()
    {
        Assert.Equal(SchematicFit.MaxZoom, SchematicFit.ZoomAt(100, 0, 0, 10, 0, 0).Zoom);
        Assert.Equal(SchematicFit.MinZoom, SchematicFit.ZoomAt(8, 0, 0, 0.1f, 0, 0).Zoom);
        Assert.Equal(SchematicFit.DefaultZoom, SchematicFit.ZoomAt(37, 5, 5, SchematicFit.DefaultZoom / 37, 400, 300).Zoom, 3);
    }

    [Fact]
    public void A_wide_circuit_shrinks_until_it_fits_with_its_margin()
    {
        var (zoom, panX, _) = SchematicFit.Compute(0, 0, 100, 10, 800, 600);

        Assert.True(zoom < SchematicFit.DefaultZoom && zoom >= SchematicFit.MinZoom);
        Assert.True((100 + 2 * SchematicFit.Margin) * zoom <= 800 + 0.01f);
        Assert.True(panX >= SchematicFit.Margin * zoom - 0.01f);
    }

    [Fact]
    public void A_tiny_viewer_never_goes_under_the_minimum_zoom() =>
        Assert.Equal(SchematicFit.MinZoom, SchematicFit.Compute(0, 0, 100, 100, 50, 50).Zoom);

    [Theory]
    [InlineData(6f)]
    [InlineData(14f)]
    [InlineData(24f)]
    [InlineData(48f)]
    public void The_value_fits_under_its_reference_at_any_zoom(float zoom)
    {
        // El valor va media unidad bajo la referencia (SchematicDrawing): la letra de la referencia (12 px de fábrica) no puede ser más alta que esa media unidad.
        Assert.True(SchematicFit.TextSize(12, zoom) <= 0.5 * zoom);
        Assert.Equal(12, SchematicFit.TextSize(12, SchematicFit.DefaultZoom));
    }
}
