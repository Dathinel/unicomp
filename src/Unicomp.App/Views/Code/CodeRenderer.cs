// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;
using Unicomp.App.Gpu;
using Unicomp.App.Views.Code.Logic;
using Unicomp.Core.Code;
using static TerraFX.Interop.DirectX.D2D1;
using static TerraFX.Interop.DirectX.DirectX;
using static TerraFX.Interop.Windows.Windows;

namespace Unicomp.App.Views.Code;

/// <summary>
/// El pintor del editor de código (diseno-micros-fisica.md §3.2): Direct2D sobre la cadena de intercambio de composición del
/// <c>SwapChainPanel</c> y DirectWrite para el texto, en DIP (el contexto lleva el DPI de la escala del panel). Cada línea es un
/// <c>IDWriteTextLayout</c> con los colores de sus tokens como efectos de dibujo; se guardan por texto y estado del léxico, así
/// que desplazar solo crea los de las líneas que entran. El cursor y el clic se colocan con las pruebas de impacto de DirectWrite
/// (valen con tabuladores, acentos y lo que traiga el IME).
/// </summary>
internal sealed unsafe partial class CodeRenderer : IDisposable
{
    private const int CacheLimit = 6000;
    private readonly GpuDevice _gpu;
    private CompositionSwapChain? _swapChain;
    private ID2D1Factory1* _factory;
    private ID2D1Device* _device;
    private ID2D1DeviceContext* _context;
    private ID2D1Bitmap1* _target;
    private IDWriteFactory* _write;
    private IDWriteTextFormat* _format;
    private IDWriteTextFormat* _uiFormat;
    private readonly Dictionary<uint, nint> _brushes = [];
    private readonly Dictionary<string, nint> _layouts = new(StringComparer.Ordinal);
    private float _scale = 1;

    public CodeRenderer()
    {
        _gpu = GpuDevice.Create();
        try
        {
            Create();
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <summary>La cadena para <c>SwapChainPanelNative.SetSwapChain</c>.</summary>
    public nint NativeSwapChain => _swapChain?.NativeSwapChain ?? 0;

    public string FontFamily { get; private set; } = "Consolas";

    public float FontSize { get; private set; }

    /// <summary>Alto de una fila (DIP), con aire entre líneas.</summary>
    public float LineHeight { get; private set; }

    /// <summary>Ancho medio de un carácter (DIP): la fuente es monoespaciada, así que vale para el margen y el minimapa.</summary>
    public float CharWidth { get; private set; }

    private float _textTop;

    public int Width => _swapChain?.Width ?? 0;

    public int Height => _swapChain?.Height ?? 0;

    private void Create()
    {
        ID2D1Factory1* factory;
        var options = new D2D1_FACTORY_OPTIONS();
        GpuDevice.Check(D2D1CreateFactory(D2D1_FACTORY_TYPE.D2D1_FACTORY_TYPE_SINGLE_THREADED, __uuidof<ID2D1Factory1>(), &options, (void**)&factory), "D2D1CreateFactory");
        _factory = factory;
        IDXGIDevice* dxgi = null;
        try
        {
            GpuDevice.Check(_gpu.Device->QueryInterface(__uuidof<IDXGIDevice>(), (void**)&dxgi), "QueryInterface(IDXGIDevice)");
            ID2D1Device* device;
            GpuDevice.Check(_factory->CreateDevice(dxgi, &device), "ID2D1Factory1.CreateDevice");
            _device = device;
            ID2D1DeviceContext* context;
            GpuDevice.Check(_device->CreateDeviceContext(D2D1_DEVICE_CONTEXT_OPTIONS.D2D1_DEVICE_CONTEXT_OPTIONS_NONE, &context), "CreateDeviceContext");
            _context = context;
        }
        finally
        {
            GpuDevice.Release(ref dxgi);
        }

        IDWriteFactory* write;
        GpuDevice.Check(DWriteCreateFactory(DWRITE_FACTORY_TYPE.DWRITE_FACTORY_TYPE_SHARED, __uuidof<IDWriteFactory>(), (IUnknown**)&write), "DWriteCreateFactory");
        _write = write;
        FontFamily = HasFamily("Cascadia Mono") ? "Cascadia Mono" : "Consolas";
        _uiFormat = CreateFormat("Segoe UI", 12f);
    }

    private bool HasFamily(string family)
    {
        IDWriteFontCollection* fonts = null;
        try
        {
            if (_write->GetSystemFontCollection(&fonts, BOOL.FALSE).FAILED) return false;
            uint index;
            BOOL exists;
            fixed (char* f = family)
                return fonts->FindFamilyName(f, &index, &exists).SUCCEEDED && exists;
        }
        finally
        {
            GpuDevice.Release(ref fonts);
        }
    }

    private IDWriteTextFormat* CreateFormat(string family, float size)
    {
        IDWriteTextFormat* format;
        fixed (char* f = family, locale = "es-ES")
            GpuDevice.Check(_write->CreateTextFormat(f, null, DWRITE_FONT_WEIGHT.DWRITE_FONT_WEIGHT_NORMAL, DWRITE_FONT_STYLE.DWRITE_FONT_STYLE_NORMAL,
                DWRITE_FONT_STRETCH.DWRITE_FONT_STRETCH_NORMAL, size, locale, &format), "CreateTextFormat");
        GpuDevice.Check(format->SetWordWrapping(DWRITE_WORD_WRAPPING.DWRITE_WORD_WRAPPING_NO_WRAP), "SetWordWrapping");
        return format;
    }

    /// <summary>Cambia la fuente (al empezar y con Ctrl+rueda); vacía la caché de líneas.</summary>
    public void SetFont(float size, int tabSize)
    {
        if (size == FontSize && _format != null) return;
        ClearLayouts();
        GpuDevice.Release(ref _format);
        _format = CreateFormat(FontFamily, size);
        FontSize = size;
        IDWriteTextLayout* probe = null;
        try
        {
            const string sample = "MMMMMMMMMM";
            fixed (char* s = sample)
                GpuDevice.Check(_write->CreateTextLayout(s, (uint)sample.Length, _format, 10000, 1000, &probe), "CreateTextLayout(medida)");
            DWRITE_TEXT_METRICS metrics;
            GpuDevice.Check(probe->GetMetrics(&metrics), "GetMetrics");
            CharWidth = metrics.widthIncludingTrailingWhitespace / sample.Length;
            LineHeight = MathF.Ceiling(metrics.height * 1.3f);
            _textTop = MathF.Floor((LineHeight - metrics.height) / 2);
        }
        finally
        {
            GpuDevice.Release(ref probe);
        }

        GpuDevice.Check(_format->SetIncrementalTabStop(CharWidth * tabSize), "SetIncrementalTabStop");
    }

    /// <summary>Al tamaño del panel en píxeles físicos y su escala (la del monitor y la de Preferencias).</summary>
    public void Resize(int width, int height, float scale)
    {
        width = Math.Max(1, width);
        height = Math.Max(1, height);
        if (_swapChain is null)
        {
            _swapChain = new CompositionSwapChain(_gpu, width, height, scale, scale);
        }
        else if (width != _swapChain.Width || height != _swapChain.Height || scale != _scale)
        {
            _context->SetTarget(null);
            GpuDevice.Release(ref _target);
            _swapChain.Resize(width, height, scale, scale);
        }
        else
        {
            return;
        }

        _scale = scale;
        CreateTarget();
    }

    private void CreateTarget()
    {
        IDXGISurface* surface = null;
        IDXGISwapChain1* chain = (IDXGISwapChain1*)_swapChain!.NativeSwapChain;
        try
        {
            GpuDevice.Check(chain->GetBuffer(0, __uuidof<IDXGISurface>(), (void**)&surface), "GetBuffer(IDXGISurface)");
            var props = new D2D1_BITMAP_PROPERTIES1
            {
                pixelFormat = new D2D1_PIXEL_FORMAT { format = DXGI_FORMAT.DXGI_FORMAT_B8G8R8A8_UNORM, alphaMode = D2D1_ALPHA_MODE.D2D1_ALPHA_MODE_IGNORE },
                dpiX = 96 * _scale,
                dpiY = 96 * _scale,
                bitmapOptions = D2D1_BITMAP_OPTIONS.D2D1_BITMAP_OPTIONS_TARGET | D2D1_BITMAP_OPTIONS.D2D1_BITMAP_OPTIONS_CANNOT_DRAW,
            };
            ID2D1Bitmap1* bitmap;
            GpuDevice.Check(_context->CreateBitmapFromDxgiSurface(surface, &props, &bitmap), "CreateBitmapFromDxgiSurface");
            _target = bitmap;
            _context->SetTarget((ID2D1Image*)_target);
            _context->SetDpi(96 * _scale, 96 * _scale);
            _context->SetTextAntialiasMode(D2D1_TEXT_ANTIALIAS_MODE.D2D1_TEXT_ANTIALIAS_MODE_GRAYSCALE);
        }
        finally
        {
            GpuDevice.Release(ref surface);
        }
    }

    public bool Ready => _target != null && _format != null;

    public void Begin(uint background)
    {
        _context->BeginDraw();
        var identity = Identity;
        _context->SetTransform(&identity);
        var c = Color(background);
        _context->Clear(&c);
    }

    private static readonly D2D_MATRIX_3X2_F Identity = new() { _11 = 1, _22 = 1 };

    /// <summary>Termina el cuadro y lo presenta; false si el dispositivo se perdió (el control rehace el pintor).</summary>
    public bool End(uint syncInterval = 1)
    {
        HRESULT hr = _context->EndDraw(null, null);
        if (hr.Value == unchecked((int)0x8899000C)) return false; // D2DERR_RECREATE_TARGET
        GpuDevice.Check(hr, "EndDraw");
        _swapChain!.Present(syncInterval);
        return true;
    }

    /// <summary>Lo último pintado, BGRA, para las capturas de la autoprueba.</summary>
    public byte[] ReadPixels() => _swapChain!.ReadPixels();

    private static DXGI_RGBA Color(uint argb) =>
        new() { a = ((argb >> 24) & 0xFF) / 255f, r = ((argb >> 16) & 0xFF) / 255f, g = ((argb >> 8) & 0xFF) / 255f, b = (argb & 0xFF) / 255f };

    private ID2D1Brush* Brush(uint argb)
    {
        if (_brushes.TryGetValue(argb, out nint b)) return (ID2D1Brush*)b;
        var c = Color(argb);
        ID2D1SolidColorBrush* brush;
        GpuDevice.Check(_context->CreateSolidColorBrush(&c, &brush), "CreateSolidColorBrush");
        _brushes[argb] = (nint)brush;
        return (ID2D1Brush*)brush;
    }

    public void FillRect(float x, float y, float w, float h, uint argb)
    {
        if (w <= 0 || h <= 0) return;
        var r = new D2D_RECT_F { left = x, top = y, right = x + w, bottom = y + h };
        _context->FillRectangle(&r, Brush(argb));
    }

    public void DrawRect(float x, float y, float w, float h, uint argb, float stroke = 1)
    {
        var r = new D2D_RECT_F { left = x + stroke / 2, top = y + stroke / 2, right = x + w - stroke / 2, bottom = y + h - stroke / 2 };
        _context->DrawRectangle(&r, Brush(argb), stroke, null);
    }

    public void Line(float x0, float y0, float x1, float y1, uint argb, float stroke = 1) =>
        _context->DrawLine(new D2D_POINT_2F(x0, y0), new D2D_POINT_2F(x1, y1), Brush(argb), stroke, null);

    public void Dot(float x, float y, float radius, uint argb)
    {
        var e = new D2D1_ELLIPSE { point = new D2D_POINT_2F(x, y), radiusX = radius, radiusY = radius };
        _context->FillEllipse(&e, Brush(argb));
    }

    /// <summary>Un triángulo de plegado: hacia abajo si está abierto, a la derecha si está plegado.</summary>
    public void Chevron(float x, float y, float size, bool open, uint argb)
    {
        float h = size / 2;
        if (open)
        {
            Line(x - h, y - h / 2, x, y + h / 2, argb, 1.4f);
            Line(x, y + h / 2, x + h, y - h / 2, argb, 1.4f);
        }
        else
        {
            Line(x - h / 2, y - h, x + h / 2, y, argb, 1.4f);
            Line(x + h / 2, y, x - h / 2, y + h, argb, 1.4f);
        }
    }

    /// <summary>Subrayado ondulado de un diagnóstico entre dos x, en la base de la fila.</summary>
    public void Squiggle(float x0, float x1, float y, uint argb)
    {
        const float step = 2.5f;
        float x = x0;
        bool up = true;
        while (x < x1)
        {
            float nx = Math.Min(x + step, x1);
            Line(x, up ? y : y - 2, nx, up ? y - 2 : y, argb, 1.1f);
            x = nx;
            up = !up;
        }
    }

    public void Clip(float x, float y, float w, float h)
    {
        var r = new D2D_RECT_F { left = x, top = y, right = x + w, bottom = y + h };
        _context->PushAxisAlignedClip(&r, D2D1_ANTIALIAS_MODE.D2D1_ANTIALIAS_MODE_ALIASED);
    }

    public void Unclip() => _context->PopAxisAlignedClip();

    /// <summary>Texto suelto de la interfaz (números de línea, «…» del plegado), alineado a la derecha de <paramref name="right"/> si se pide.</summary>
    public void Text(string text, float x, float y, uint argb, float? right = null, bool code = true)
    {
        IDWriteTextLayout* layout = null;
        try
        {
            fixed (char* t = text)
                GpuDevice.Check(_write->CreateTextLayout(t, (uint)text.Length, code ? _format : _uiFormat, 10000, LineHeight, &layout), "CreateTextLayout");
            if (right is { } r)
            {
                DWRITE_TEXT_METRICS m;
                layout->GetMetrics(&m);
                x = r - m.widthIncludingTrailingWhitespace;
            }

            _context->DrawTextLayout(new D2D_POINT_2F(x, y + _textTop), (IDWriteTextLayout*)layout, Brush(argb), D2D1_DRAW_TEXT_OPTIONS.D2D1_DRAW_TEXT_OPTIONS_NONE);
        }
        finally
        {
            GpuDevice.Release(ref layout);
        }
    }

    /// <summary>
    /// La disposición de una línea con sus colores: <paramref name="key"/> identifica texto, estado del léxico y tokens semánticos;
    /// la misma clave reutiliza la ya hecha.
    /// </summary>
    public nint Layout(string key, string text, List<CodeToken> tokens, CodeColors colors)
    {
        if (_layouts.TryGetValue(key, out nint cached)) return cached;
        if (_layouts.Count >= CacheLimit) ClearLayouts();
        IDWriteTextLayout* layout;
        fixed (char* t = text)
            GpuDevice.Check(_write->CreateTextLayout(t, (uint)text.Length, _format, 100_000, LineHeight, &layout), "CreateTextLayout(línea)");
        foreach (var token in tokens)
        {
            uint color = colors.Token(token.Kind);
            if (color == colors.Text) continue;
            layout->SetDrawingEffect((IUnknown*)Brush(color), new DWRITE_TEXT_RANGE { startPosition = (uint)token.Start, length = (uint)token.Length });
        }

        _layouts[key] = (nint)layout;
        return (nint)layout;
    }

    public void DrawLayout(nint layout, float x, float y, uint defaultColor) =>
        _context->DrawTextLayout(new D2D_POINT_2F(x, y + _textTop), (IDWriteTextLayout*)layout, Brush(defaultColor), D2D1_DRAW_TEXT_OPTIONS.D2D1_DRAW_TEXT_OPTIONS_NONE);

    /// <summary>La x (desde el borde del texto) del cursor delante de la columna <paramref name="column"/>.</summary>
    public static float CaretX(nint layout, int column)
    {
        float x, y;
        DWRITE_HIT_TEST_METRICS m;
        ((IDWriteTextLayout*)layout)->HitTestTextPosition((uint)Math.Max(0, column), BOOL.FALSE, &x, &y, &m);
        return x;
    }

    /// <summary>La columna más cercana a la x dada (desde el borde del texto).</summary>
    public static int ColumnAt(nint layout, float x)
    {
        BOOL trailing, inside;
        DWRITE_HIT_TEST_METRICS m;
        ((IDWriteTextLayout*)layout)->HitTestPoint(x, 1, &trailing, &inside, &m);
        return (int)m.textPosition + (trailing ? (int)m.length : 0);
    }

    /// <summary>Ancho de la línea entera (para el desplazamiento horizontal).</summary>
    public static float LineWidth(nint layout)
    {
        DWRITE_TEXT_METRICS m;
        ((IDWriteTextLayout*)layout)->GetMetrics(&m);
        return m.widthIncludingTrailingWhitespace;
    }

    public void ClearLayouts()
    {
        foreach (nint l in _layouts.Values) ((IUnknown*)l)->Release();
        _layouts.Clear();
    }

    /// <summary>Al cambiar de tema: los colores de las líneas ya hechas son otros.</summary>
    public void ClearColors()
    {
        ClearLayouts();
        foreach (nint b in _brushes.Values) ((IUnknown*)b)->Release();
        _brushes.Clear();
    }

    public void Dispose()
    {
        ClearColors();
        if (_context != null) _context->SetTarget(null);
        GpuDevice.Release(ref _target);
        GpuDevice.Release(ref _uiFormat);
        GpuDevice.Release(ref _format);
        GpuDevice.Release(ref _write);
        GpuDevice.Release(ref _context);
        GpuDevice.Release(ref _device);
        GpuDevice.Release(ref _factory);
        _swapChain?.Dispose();
        _swapChain = null;
        _gpu.Dispose();
    }
}
