// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using TerraFX.Interop.Windows;
using Unicomp.App.Services;
using Unicomp.App.Services.Settings;
using Windows.Graphics;
using static TerraFX.Interop.Windows.Windows;

namespace Unicomp.App.Shell;

/// <summary>Abre la ventana donde se cerró (tamaño y posición en DIP, maximizada) y lo anota al cerrar.</summary>
internal static class WindowPlacement
{
    public static unsafe void Restore(Window window, AppSettings s)
    {
        var monitors = new List<MonitorWorkArea>();
        // Por índice y no con foreach: bajo Native AOT el IReadOnlyList de WinRT no se deja convertir a IEnumerable (InvalidCastException).
        IReadOnlyList<DisplayArea> displays = DisplayArea.FindAll();
        for (int i = 0; i < displays.Count; i++)
        {
            DisplayArea display = displays[i];
            RectInt32 work = display.WorkArea;
            var rect = new RECT { left = work.X, top = work.Y, right = work.X + work.Width, bottom = work.Y + work.Height };
            HMONITOR monitor = MonitorFromRect(&rect, 0);
            uint dpiX = 96;
            uint dpiY = 96;
            _ = GetDpiForMonitor(monitor, MONITOR_DPI_TYPE.MDT_EFFECTIVE_DPI, &dpiX, &dpiY);
            monitors.Add(new MonitorWorkArea(new WindowRectangle(work.X, work.Y, work.Width, work.Height), dpiX / 96.0, display.IsPrimary));
        }

        var saved = new WindowRectangle(s.WindowX ?? 0, s.WindowY ?? 0,
            s.WindowWidth > 0 ? s.WindowWidth : AppSettings.DefaultWindowWidth,
            s.WindowHeight > 0 ? s.WindowHeight : AppSettings.DefaultWindowHeight);
        (MonitorWorkArea selected, bool hasIntersection) = WindowPlacementLayout.SelectMonitor(
            saved, s.WindowX.HasValue && s.WindowY.HasValue, monitors);
        WindowRectangle probe = hasIntersection
            ? new(saved.X * selected.Scale, saved.Y * selected.Scale, saved.Width * selected.Scale, saved.Height * selected.Scale)
            : selected.Bounds;
        var savedBounds = new RectInt32((int)probe.X, (int)probe.Y, (int)probe.Width, (int)probe.Height);
        // Resuelve el monitor del rectángulo guardado antes de acotar y aplicar su DPI definitivo.
        RectInt32 targetWork = DisplayArea.GetFromRect(savedBounds, DisplayAreaFallback.Primary).WorkArea;
        var targetRect = new RECT { left = targetWork.X, top = targetWork.Y, right = targetWork.X + targetWork.Width, bottom = targetWork.Y + targetWork.Height };
        uint targetDpiX = 96;
        uint targetDpiY = 96;
        _ = GetDpiForMonitor(MonitorFromRect(&targetRect, 0), MONITOR_DPI_TYPE.MDT_EFFECTIVE_DPI, &targetDpiX, &targetDpiY);
        MonitorWorkArea[] targetMonitors = [new(new(targetWork.X, targetWork.Y, targetWork.Width, targetWork.Height), targetDpiX / 96.0, true)];
        WindowRectangle placement = WindowPlacementLayout.Restore(saved, hasIntersection, targetMonitors);
        window.AppWindow.MoveAndResize(new RectInt32((int)placement.X, (int)placement.Y, (int)placement.Width, (int)placement.Height));
        if (WindowPlacementLayout.Maximizes(s.WindowMaximized, Program.Background) && window.AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.Maximize();
        }
    }

    /// <summary>
    /// Autoprueba y medición: la ventana se pinta fuera de pantalla, sin botón en la barra de tareas y sin poder
    /// activarse (deshabilitada para Win32: el foco de XAML no arrastra el del teclado de quien usa el equipo).
    /// </summary>
    public static void ShowInBackground(Window window)
    {
        var hwnd = (HWND)WinRT.Interop.WindowNative.GetWindowHandle(window);
        _ = SetWindowLongPtrW(hwnd, GWL.GWL_EXSTYLE, GetWindowLongPtrW(hwnd, GWL.GWL_EXSTYLE) | WS.WS_EX_NOACTIVATE | WS.WS_EX_TOOLWINDOW);
        _ = EnableWindow(hwnd, BOOL.FALSE);
        window.AppWindow.Move(new PointInt32(Program.OffScreen, Program.OffScreen));
        window.AppWindow.Show(false);
    }

    public static void Save(Window window, AppSettings s)
    {
        if (window.AppWindow.Presenter is not OverlappedPresenter presenter)
        {
            return;
        }

        s.WindowMaximized = presenter.State == OverlappedPresenterState.Maximized;
        if (presenter.State != OverlappedPresenterState.Restored)
        {
            return;
        }

        double dpi = Dpi(window);
        s.WindowX = window.AppWindow.Position.X / dpi;
        s.WindowY = window.AppWindow.Position.Y / dpi;
        s.WindowWidth = window.AppWindow.Size.Width / dpi;
        s.WindowHeight = window.AppWindow.Size.Height / dpi;
    }

    private static double Dpi(Window window) =>
        GetDpiForWindow((TerraFX.Interop.Windows.HWND)WinRT.Interop.WindowNative.GetWindowHandle(window)) / 96.0;
}
