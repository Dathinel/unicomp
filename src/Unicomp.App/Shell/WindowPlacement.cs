using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Unicomp.App.Services.Settings;
using Windows.Graphics;
using static TerraFX.Interop.Windows.Windows;

namespace Unicomp.App.Shell;

/// <summary>Abre la ventana donde se cerró (tamaño y posición en DIP, maximizada) y lo anota al cerrar.</summary>
internal static class WindowPlacement
{
    public static void Restore(Window window, AppSettings s)
    {
        double dpi = Dpi(window);
        RectInt32 work = DisplayArea.GetFromWindowId(window.AppWindow.Id, DisplayAreaFallback.Nearest).WorkArea;
        int width = Math.Min((int)((s.WindowWidth > 0 ? s.WindowWidth : AppSettings.DefaultWindowWidth) * dpi), work.Width);
        int height = Math.Min((int)((s.WindowHeight > 0 ? s.WindowHeight : AppSettings.DefaultWindowHeight) * dpi), work.Height);
        // Sin posición guardada (o en un monitor que ya no está) se centra en el área de trabajo.
        int x = s.WindowX is { } sx ? (int)(sx * dpi) : work.X + (work.Width - width) / 2;
        int y = s.WindowY is { } sy ? (int)(sy * dpi) : work.Y + (work.Height - height) / 2;
        x = Math.Clamp(x, work.X, Math.Max(work.X, work.X + work.Width - width));
        y = Math.Clamp(y, work.Y, Math.Max(work.Y, work.Y + work.Height - height));
        window.AppWindow.MoveAndResize(new RectInt32(x, y, width, height));
        if (s.WindowMaximized && window.AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.Maximize();
        }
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
