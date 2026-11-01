using TerraFX.Interop.Windows;
using static TerraFX.Interop.Windows.Windows;

namespace Unicomp.App.Shell;

/// <summary>
/// Copia el área cliente de la ventana tal como se ve en pantalla (GDI), en BGRA opaca de arriba abajo. Lo usa la
/// autoprueba para dejar la captura de la vista Dividido, que mezcla XAML y el SwapChainPanel.
/// </summary>
internal static unsafe class WindowCapture
{
    public static void BringToFront(nint hwnd)
    {
        var window = (HWND)hwnd;
        SetForegroundWindow(window);
    }

    public static byte[] Capture(nint hwnd, out int width, out int height)
    {
        var window = (HWND)hwnd;
        BringToFront(hwnd);
        RECT client;
        POINT origin = default;
        GetClientRect(window, &client);
        ClientToScreen(window, &origin);
        width = Math.Max(1, client.right - client.left);
        height = Math.Max(1, client.bottom - client.top);
        HDC screen = GetDC(HWND.NULL);
        HDC memory = CreateCompatibleDC(screen);
        HBITMAP bitmap = CreateCompatibleBitmap(screen, width, height);
        HGDIOBJ previous = SelectObject(memory, bitmap);
        BitBlt(memory, 0, 0, width, height, screen, origin.x, origin.y, SRCCOPY);
        SelectObject(memory, previous);
        BITMAPINFO info = default;
        info.bmiHeader.biSize = (uint)sizeof(BITMAPINFOHEADER);
        info.bmiHeader.biWidth = width;
        info.bmiHeader.biHeight = -height;
        info.bmiHeader.biPlanes = 1;
        info.bmiHeader.biBitCount = 32;
        info.bmiHeader.biCompression = BI.BI_RGB;
        var pixels = new byte[width * height * 4];
        int lines;
        fixed (byte* p = pixels)
        {
            lines = GetDIBits(memory, bitmap, 0, (uint)height, p, &info, DIB_RGB_COLORS);
        }

        DeleteObject(bitmap);
        DeleteDC(memory);
        _ = ReleaseDC(HWND.NULL, screen);
        if (lines != height)
        {
            throw new InvalidOperationException($"GetDIBits copió {lines} de {height} líneas.");
        }
        // GDI deja el alfa a 0: la captura es opaca.
        for (int i = 3; i < pixels.Length; i += 4)
        {
            pixels[i] = 255;
        }

        return pixels;
    }
}
