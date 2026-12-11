// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

namespace Unicomp.App.Services;

internal readonly record struct WindowRectangle(double X, double Y, double Width, double Height);

internal readonly record struct MonitorWorkArea(WindowRectangle Bounds, double Scale, bool IsPrimary);

/// <summary>Convierte los DIP guardados con la escala de cada monitor antes de elegir y acotar en píxeles.</summary>
internal static class WindowPlacementLayout
{
    public static WindowRectangle Restore(WindowRectangle saved, bool hasPosition, IReadOnlyList<MonitorWorkArea> monitors)
    {
        (MonitorWorkArea selected, bool hasIntersection) = SelectMonitor(saved, hasPosition, monitors);
        WindowRectangle pixels = ToPixels(saved, selected.Scale);
        WindowRectangle area = selected.Bounds;
        double width = Math.Min(pixels.Width, area.Width);
        double height = Math.Min(pixels.Height, area.Height);
        return new WindowRectangle(
            hasIntersection ? Math.Clamp(pixels.X, area.X, area.X + area.Width - width) : area.X + (area.Width - width) / 2,
            hasIntersection ? Math.Clamp(pixels.Y, area.Y, area.Y + area.Height - height) : area.Y + (area.Height - height) / 2,
            width, height);
    }

    public static (MonitorWorkArea Monitor, bool HasIntersection) SelectMonitor(
        WindowRectangle saved, bool hasPosition, IReadOnlyList<MonitorWorkArea> monitors)
    {
        ArgumentOutOfRangeException.ThrowIfZero(monitors.Count);
        MonitorWorkArea selected = monitors.FirstOrDefault(m => m.IsPrimary, monitors[0]);
        double largestOverlap = 0;
        if (hasPosition)
        {
            foreach (MonitorWorkArea monitor in monitors)
            {
                WindowRectangle candidate = ToPixels(saved, monitor.Scale);
                WindowRectangle work = monitor.Bounds;
                double overlap = Math.Max(0, Math.Min(candidate.X + candidate.Width, work.X + work.Width) - Math.Max(candidate.X, work.X))
                    * Math.Max(0, Math.Min(candidate.Y + candidate.Height, work.Y + work.Height) - Math.Max(candidate.Y, work.Y))
                    / (monitor.Scale * monitor.Scale);
                if (overlap > largestOverlap)
                {
                    selected = monitor;
                    largestOverlap = overlap;
                }
            }
        }

        return (selected, largestOverlap > 0);
    }

    /// <summary>De fondo no se maximiza: Maximize muestra y activa la ventana antes de que salga de pantalla, y le quitaría el foco a quien usa el equipo.</summary>
    public static bool Maximizes(bool savedMaximized, bool background) => savedMaximized && !background;

    private static WindowRectangle ToPixels(WindowRectangle saved, double scale) =>
        new(saved.X * scale, saved.Y * scale, saved.Width * scale, saved.Height * scale);
}
