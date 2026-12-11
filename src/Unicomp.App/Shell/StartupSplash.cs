// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;
using Unicomp.App.Services.Settings;
using Windows.Graphics;

namespace Unicomp.App.Shell;

/// <summary>
/// Armazón de la ventana en Win32 y GDI, antes de cargar WinUI (D5): a los ~30 ms de abrir el programa ya hay una
/// ventana oscura con los paneles en su sitio (catálogo, lienzo, panel derecho y banco con los anchos guardados) y el
/// icono en el centro del lienzo. WinUI tarda unos 0,4 s en caliente y bastante más en frío en tener su primer cuadro;
/// su ventana se pone en el mismo lugar, oculta para DWM (cloak) hasta ese cuadro, y entonces se muestra y el armazón
/// se cierra. Sin parpadeo blanco. Adaptado de Rodaje.App/Shell/StartupSplash.cs.
/// </summary>
internal static unsafe partial class StartupSplash
{
    private const string ClassName = "Unicomp.Armazon";
    private const string IconFileName = "unicomp.ico";
    private const uint BackgroundColor = 0x211F1F; // COLORREF (BGR) de CanvasColor de Palette.xaml
    private const uint PanelColor = 0x2B2A29;
    private const uint AccentColor = 0x6BAA3D; // #3DAA6B
    private const int LogoSize = 72;
    private const int DwmUseImmersiveDarkMode = 20;
    private const int DwmCloak = 13;
    private const int DwmCaptionColor = 35;
    private const int DwmTextColor = 36;

    private static nint _hwnd;
    private static nint _panelBrush;
    private static nint _logo;
    private static int _logoSize;
    private static double _catalog;
    private static double _rightPanel;
    private static double _bench;

    public static bool IsShown => _hwnd != 0;

    /// <summary>Crea y pinta el armazón. Si algo falla, no hay armazón y la app sigue como siempre.</summary>
    public static void Show(AppSettings settings)
    {
        try
        {
            _catalog = settings.CatalogWidth;
            _rightPanel = settings.RightPanelWidth;
            _bench = settings.BenchCollapsed ? 0 : settings.BenchShare;
            nint instance = GetModuleHandleW(null);
            _panelBrush = CreateSolidBrush(PanelColor);
            _logoSize = (int)(LogoSize * GetDpiForSystem() / 96.0);
            string iconPath = Path.Combine(AppContext.BaseDirectory, IconFileName);
            _logo = LoadIconFile(iconPath, _logoSize);
            fixed (char* name = ClassName)
            {
                var wc = new WNDCLASSEXW
                {
                    cbSize = (uint)sizeof(WNDCLASSEXW),
                    lpfnWndProc = &WindowProc,
                    hInstance = instance,
                    hIcon = LoadIconFile(iconPath, GetSystemMetrics(11)), // SM_CXICON
                    hIconSm = LoadIconFile(iconPath, GetSystemMetrics(49)), // SM_CXSMICON
                    hCursor = LoadCursorW(0, 32650), // IDC_APPSTARTING
                    hbrBackground = CreateSolidBrush(BackgroundColor),
                    lpszClassName = name,
                };
                if (RegisterClassExW(&wc) == 0)
                {
                    return;
                }
            }

            double scale = GetDpiForSystem() / 96.0;
            int width = (int)((settings.WindowWidth > 0 ? settings.WindowWidth : AppSettings.DefaultWindowWidth) * scale);
            int height = (int)((settings.WindowHeight > 0 ? settings.WindowHeight : AppSettings.DefaultWindowHeight) * scale);
            const uint OverlappedWindow = 0x00CF0000;
            const int UseDefault = unchecked((int)0x80000000);
            // Donde quedó la ventana la vez pasada: si el armazón sale en otro sitio, el revelado «salta» (revisión de bloque D5).
            bool background = Program.Background;
            int x = background ? Program.OffScreen : settings.WindowX is { } wx ? (int)(wx * scale) : UseDefault;
            int y = background ? Program.OffScreen : settings.WindowY is { } wy ? (int)(wy * scale) : UseDefault;
            // De fondo: WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW, ni foco ni botón en la barra de tareas.
            _hwnd = CreateWindowExW(background ? 0x08000080u : 0, ClassName, "Unicomp", OverlappedWindow, x, y, width, height, 0, 0, instance, 0);
            if (_hwnd == 0)
            {
                return;
            }

            // CW_USEDEFAULT no mira el área de trabajo: encajar en el monitor más cercano.
            var monitor = new MONITORINFO { cbSize = (uint)sizeof(MONITORINFO) };
            if (!background && GetWindowRect(_hwnd, out RECT placed) != 0 && GetMonitorInfoW(MonitorFromWindow(_hwnd, 2), &monitor) != 0) // MONITOR_DEFAULTTONEAREST
            {
                RECT w = monitor.rcWork;
                int fitW = Math.Min(placed.Right - placed.Left, w.Right - w.Left);
                int fitH = Math.Min(placed.Bottom - placed.Top, w.Bottom - w.Top);
                int fitX = Math.Clamp(placed.Left, w.Left, w.Right - fitW);
                int fitY = Math.Clamp(placed.Top, w.Top, w.Bottom - fitH);
                _ = MoveWindow(_hwnd, fitX, fitY, fitW, fitH, 0);
            }

            int on = 1;
            _ = DwmSetWindowAttribute(_hwnd, DwmUseImmersiveDarkMode, &on, sizeof(int));
            uint caption = BackgroundColor;
            uint text = AccentColor;
            _ = DwmSetWindowAttribute(_hwnd, DwmCaptionColor, &caption, sizeof(uint));
            _ = DwmSetWindowAttribute(_hwnd, DwmTextColor, &text, sizeof(uint));
            // SW_SHOWDEFAULT respeta el modo con que se abrió el programa (un acceso directo puede pedirlo maximizado).
            _ = ShowWindow(_hwnd, background ? 4 : settings.WindowMaximized ? 3 : 10); // 4 = SW_SHOWNOACTIVATE
            _ = UpdateWindow(_hwnd);
            Program.Metrics.Milestone("armazon_visible");
        }
#pragma warning disable CA1031 // El armazón es un adorno: si falla, se arranca sin él.
        catch (Exception)
#pragma warning restore CA1031
        {
            Close();
        }
    }

    /// <summary>Pone la ventana de WinUI donde está el armazón y la oculta para DWM hasta su primer cuadro.</summary>
    public static void PlaceOver(AppWindow window, nint hwnd)
    {
        if (_hwnd == 0)
        {
            return;
        }

        if (IsZoomed(_hwnd) == 0 && GetWindowRect(_hwnd, out RECT r) != 0)
        {
            window.MoveAndResize(new RectInt32(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top));
        }

        int on = 1;
        _ = DwmSetWindowAttribute(hwnd, DwmCloak, &on, sizeof(int));
    }

    /// <summary>Muestra la ventana de WinUI (ya pintada) y cierra el armazón.</summary>
    public static void Reveal(nint hwnd)
    {
        int off = 0;
        _ = DwmSetWindowAttribute(hwnd, DwmCloak, &off, sizeof(int));
        if (_hwnd != 0)
        {
            Close();
            Program.Metrics.Milestone("armazon_cerrado");
        }
    }

    public static void Close()
    {
        if (_hwnd != 0)
        {
            _ = DestroyWindow(_hwnd);
            if (_logo != 0)
            {
                _ = DestroyIcon(_logo);
                _logo = 0;
            }

            _hwnd = 0;
        }
    }

    [UnmanagedCallersOnly]
    private static nint WindowProc(nint hwnd, uint message, nint wParam, nint lParam)
    {
        const uint Paint = 0x000F;
        const uint CloseMessage = 0x0010;
        if (message == Paint)
        {
            PaintPanels(hwnd);
            return 0;
        }

        // Cerrar el armazón no cierra el programa a medio cargar: la ventana de verdad llega enseguida.
        return message == CloseMessage ? 0 : DefWindowProcW(hwnd, message, wParam, lParam);
    }

    private static void PaintPanels(nint hwnd)
    {
        PAINTSTRUCT ps;
        nint dc = BeginPaint(hwnd, &ps);
        if (GetClientRect(hwnd, out RECT client) != 0)
        {
            double s = GetDpiForWindow(hwnd) / 96.0;
            int gap = (int)(4 * s);
            int top = (int)(40 * s); // la barra de título propia de Unicomp
            int w = client.Right;
            int h = client.Bottom;
            int catalog = (int)(_catalog * s);
            int right = (int)(_rightPanel * s);
            int benchTop = _bench > 0 ? Math.Max(top + (int)(200 * s), h - (int)(h * _bench)) : h;
            Fill(dc, 0, top, catalog, benchTop - gap);
            Fill(dc, catalog + gap, top, w - right - gap, benchTop - gap);
            Fill(dc, w - right, top, w, benchTop);
            if (benchTop < h)
            {
                Fill(dc, 0, benchTop, w, h);
            }

            int canvasLeft = catalog + gap;
            int canvasRight = w - right - gap;
            if (_logo != 0 && canvasRight - canvasLeft > _logoSize && benchTop - gap - top > _logoSize)
            {
                _ = DrawIconEx(dc, (canvasLeft + canvasRight - _logoSize) / 2, (top + benchTop - gap - _logoSize) / 2, _logo, _logoSize, _logoSize, 0, 0, 3); // DI_NORMAL
            }
        }

        _ = EndPaint(hwnd, &ps);
    }

    private static void Fill(nint dc, int left, int top, int right, int bottom)
    {
        if (right <= left || bottom <= top)
        {
            return;
        }

        var r = new RECT { Left = left, Top = top, Right = right, Bottom = bottom };
        _ = FillRect(dc, &r, _panelBrush);
    }

    private static nint LoadIconFile(string path, int size)
    {
        const uint ImageIcon = 1;
        const uint LoadFromFile = 0x10;
        return LoadImageW(0, path, ImageIcon, size, size, LoadFromFile);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public uint cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WNDCLASSEXW
    {
        public uint cbSize;
        public uint style;
        public delegate* unmanaged<nint, uint, nint, nint, nint> lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public nint hInstance;
        public nint hIcon;
        public nint hCursor;
        public nint hbrBackground;
        public char* lpszMenuName;
        public char* lpszClassName;
        public nint hIconSm;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PAINTSTRUCT
    {
        public nint hdc;
        public int fErase;
        public RECT rcPaint;
        public int fRestore;
        public int fIncUpdate;
        public fixed byte rgbReserved[32];
    }

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint GetModuleHandleW(string? name);

    [LibraryImport("user32.dll")]
    private static partial ushort RegisterClassExW(WNDCLASSEXW* wc);

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint CreateWindowExW(uint exStyle, string className, string title, uint style, int x, int y, int width, int height,
        nint parent, nint menu, nint instance, nint param);

    [LibraryImport("user32.dll")]
    private static partial nint DefWindowProcW(nint hwnd, uint message, nint wParam, nint lParam);

    [LibraryImport("user32.dll")]
    private static partial int ShowWindow(nint hwnd, int command);

    [LibraryImport("user32.dll")]
    private static partial int UpdateWindow(nint hwnd);

    [LibraryImport("user32.dll")]
    private static partial int DestroyWindow(nint hwnd);

    [LibraryImport("user32.dll")]
    private static partial int IsZoomed(nint hwnd);

    [LibraryImport("user32.dll")]
    private static partial int GetWindowRect(nint hwnd, out RECT rect);

    [LibraryImport("user32.dll")]
    private static partial int GetClientRect(nint hwnd, out RECT rect);

    [LibraryImport("user32.dll")]
    private static partial nint MonitorFromWindow(nint hwnd, uint flags);

    [LibraryImport("user32.dll")]
    private static partial int GetMonitorInfoW(nint monitor, MONITORINFO* info);

    [LibraryImport("user32.dll")]
    private static partial int MoveWindow(nint hwnd, int x, int y, int width, int height, int repaint);

    [LibraryImport("user32.dll")]
    private static partial uint GetDpiForSystem();

    [LibraryImport("user32.dll")]
    private static partial uint GetDpiForWindow(nint hwnd);

    [LibraryImport("user32.dll")]
    private static partial nint LoadCursorW(nint instance, nint name);

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint LoadImageW(nint instance, string name, uint type, int width, int height, uint flags);

    [LibraryImport("user32.dll")]
    private static partial int GetSystemMetrics(int index);

    [LibraryImport("user32.dll")]
    private static partial nint BeginPaint(nint hwnd, PAINTSTRUCT* paint);

    [LibraryImport("user32.dll")]
    private static partial int EndPaint(nint hwnd, PAINTSTRUCT* paint);

    [LibraryImport("user32.dll")]
    private static partial int FillRect(nint dc, RECT* rect, nint brush);

    [LibraryImport("user32.dll")]
    private static partial int DrawIconEx(nint dc, int x, int y, nint icon, int width, int height, uint step, nint flickerBrush, uint flags);

    [LibraryImport("user32.dll")]
    private static partial int DestroyIcon(nint icon);

    [LibraryImport("gdi32.dll")]
    private static partial nint CreateSolidBrush(uint color);

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmSetWindowAttribute(nint hwnd, int attribute, void* value, int size);
}
