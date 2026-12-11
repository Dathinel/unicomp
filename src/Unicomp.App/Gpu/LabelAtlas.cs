// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;
using Unicomp.App.Views.Canvas.Logic;
using static TerraFX.Interop.DirectX.DirectX;
using static TerraFX.Interop.Windows.Windows;

namespace Unicomp.App.Gpu;

/// <summary>Con qué fuente se rasteriza un rótulo: la de los pines (Segoe UI 15 px), la de la protoboard (20 px) o la de iconos (Segoe Fluent Icons 20 px).</summary>
internal enum LabelStyle
{
    Text,
    Board,
    Icon,
}

/// <summary>Rótulos cortos rasterizados con DirectWrite (por Direct2D) en una rejilla de celdas de una textura: billboards de pines y avisos y rótulos de la protoboard.</summary>
internal sealed unsafe partial class LabelAtlas : IDisposable
{
    public const int CellWidth = 96;
    public const int CellHeight = 24;
    private const int Columns = 10;
    private const int Rows = 16;
    private readonly GpuDevice _gpu;
    private readonly LabelAtlasCache _cells = new(Columns * Rows);
    private readonly float[] _widths = new float[Columns * Rows];
    private ID3D11Texture2D* _texture;
    private ID3D11ShaderResourceView* _view;
    private ID2D1RenderTarget* _target;
    private ID2D1SolidColorBrush* _brush;
    private IDWriteTextFormat* _format;
    private IDWriteTextFormat* _boardFormat;
    private IDWriteTextFormat* _iconFormat;
    private IDWriteFactory* _writeFactory;

    public LabelAtlas(GpuDevice gpu)
    {
        _gpu = gpu;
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

    public ID3D11ShaderResourceView* View => _view;

    public static int Width => CellWidth * Columns;

    public static int Height => CellHeight * Rows;

    public void BeginFrame() => _cells.BeginFrame();

    public float Measure(string text, LabelStyle style = LabelStyle.Text) =>
        _cells.TryFind(Key(text, style), out int index) ? _widths[index] : MeasureText(text, Format(style));

    /// <summary>Recorte del texto en la textura; null si todas las celdas ya se usan en este cuadro.</summary>
    public (float U0, float V0, float U1, float V1, float WidthPixels)? Cell(string text, LabelStyle style = LabelStyle.Text)
    {
        string key = Key(text, style);
        if (!_cells.TryCell(key, out int index, out bool rasterize)) return null;
        if (rasterize)
        {
            _widths[index] = MeasureText(text, Format(style));
            Rasterize(text, index, Format(style));
        }

        int col = index % Columns, row = index / Columns;
        float inset = (CellWidth - _widths[index]) / 2;
        return ((col * CellWidth + inset) / Width, (float)row / Rows, ((col + 1) * CellWidth - inset) / Width, (float)(row + 1) / Rows, _widths[index]);
    }

    private static string Key(string text, LabelStyle style) => (char)('0' + (int)style) + text;

    private IDWriteTextFormat* Format(LabelStyle style) => style switch { LabelStyle.Board => _boardFormat, LabelStyle.Icon => _iconFormat, _ => _format };

    private float MeasureText(string text, IDWriteTextFormat* format)
    {
        IDWriteTextLayout* layout = null;
        try
        {
            fixed (char* t = text)
                GpuDevice.Check(_writeFactory->CreateTextLayout(t, (uint)text.Length, format, CellWidth - 4, CellHeight, &layout), "CreateTextLayout");
            DWRITE_TEXT_METRICS metrics;
            GpuDevice.Check(layout->GetMetrics(&metrics), "GetMetrics");
            return Math.Clamp(metrics.widthIncludingTrailingWhitespace + 4, 4, CellWidth);
        }
        finally
        {
            GpuDevice.Release(ref layout);
        }
    }

    public void Dispose()
    {
        GpuDevice.Release(ref _iconFormat);
        GpuDevice.Release(ref _boardFormat);
        GpuDevice.Release(ref _format);
        GpuDevice.Release(ref _writeFactory);
        GpuDevice.Release(ref _brush);
        GpuDevice.Release(ref _target);
        GpuDevice.Release(ref _view);
        GpuDevice.Release(ref _texture);
    }

    private void Rasterize(string text, int index, IDWriteTextFormat* format)
    {
        var cell = new D2D_RECT_F { left = index % Columns * CellWidth, top = index / Columns * CellHeight, right = (index % Columns + 1) * CellWidth, bottom = (index / Columns + 1) * CellHeight };
        var rect = new D2D_RECT_F { left = index % Columns * CellWidth + 2, top = index / Columns * CellHeight, right = (index % Columns + 1) * CellWidth - 2, bottom = (index / Columns + 1) * CellHeight };
        _target->BeginDraw();
        _target->PushAxisAlignedClip(&cell, D2D1_ANTIALIAS_MODE.D2D1_ANTIALIAS_MODE_ALIASED);
        var transparent = new DXGI_RGBA();
        _target->Clear(&transparent);
        fixed (char* t = text)
        {
            _target->DrawText(t, (uint)text.Length, format, &rect, (ID2D1Brush*)_brush, D2D1_DRAW_TEXT_OPTIONS.D2D1_DRAW_TEXT_OPTIONS_CLIP, DWRITE_MEASURING_MODE.DWRITE_MEASURING_MODE_NATURAL);
        }
        _target->PopAxisAlignedClip();
        GpuDevice.Check(_target->EndDraw(null, null), "EndDraw");
    }

    private void Create()
    {
        var desc = new D3D11_TEXTURE2D_DESC
        {
            Width = (uint)Width,
            Height = (uint)Height,
            MipLevels = 1,
            ArraySize = 1,
            Format = DXGI_FORMAT.DXGI_FORMAT_B8G8R8A8_UNORM,
            SampleDesc = new DXGI_SAMPLE_DESC { Count = 1 },
            Usage = D3D11_USAGE.D3D11_USAGE_DEFAULT,
            BindFlags = (uint)(D3D11_BIND_FLAG.D3D11_BIND_RENDER_TARGET | D3D11_BIND_FLAG.D3D11_BIND_SHADER_RESOURCE),
        };
        ID3D11Texture2D* texture;
        GpuDevice.Check(_gpu.Device->CreateTexture2D(&desc, null, &texture), "CreateTexture2D(atlas)");
        _texture = texture;
        ID3D11ShaderResourceView* view;
        GpuDevice.Check(_gpu.Device->CreateShaderResourceView((ID3D11Resource*)_texture, null, &view), "CreateShaderResourceView(atlas)");
        _view = view;

        ID2D1Factory* d2d = null;
        IDXGISurface* surface = null;
        IDWriteFactory* dwrite = null;
        try
        {
            GpuDevice.Check(D2D1CreateFactory(D2D1_FACTORY_TYPE.D2D1_FACTORY_TYPE_SINGLE_THREADED, __uuidof<ID2D1Factory>(), (void**)&d2d), "D2D1CreateFactory");
            GpuDevice.Check(_texture->QueryInterface(__uuidof<IDXGISurface>(), (void**)&surface), "QueryInterface(IDXGISurface)");
            var props = new D2D1_RENDER_TARGET_PROPERTIES
            {
                pixelFormat = new D2D1_PIXEL_FORMAT { format = DXGI_FORMAT.DXGI_FORMAT_B8G8R8A8_UNORM, alphaMode = D2D1_ALPHA_MODE.D2D1_ALPHA_MODE_PREMULTIPLIED },
                dpiX = 96,
                dpiY = 96,
            };
            ID2D1RenderTarget* target;
            GpuDevice.Check(d2d->CreateDxgiSurfaceRenderTarget(surface, &props, &target), "CreateDxgiSurfaceRenderTarget");
            _target = target;
            var white = new DXGI_RGBA { r = 1, g = 1, b = 1, a = 1 };
            ID2D1SolidColorBrush* brush;
            GpuDevice.Check(_target->CreateSolidColorBrush(&white, &brush), "CreateSolidColorBrush");
            _brush = brush;

            GpuDevice.Check(DWriteCreateFactory(DWRITE_FACTORY_TYPE.DWRITE_FACTORY_TYPE_SHARED, __uuidof<IDWriteFactory>(), (IUnknown**)&dwrite), "DWriteCreateFactory");
            _format = CreateFormat(dwrite, "Segoe UI", 15f);
            _boardFormat = CreateFormat(dwrite, "Segoe UI", 20f);
            // La fuente de iconos del sistema (la misma de Theme/Icons.xaml); no se redistribuye.
            _iconFormat = CreateFormat(dwrite, "Segoe Fluent Icons", 20f);
            _writeFactory = dwrite;
            dwrite = null;

            var transparent = new DXGI_RGBA();
            _target->BeginDraw();
            _target->Clear(&transparent);
            GpuDevice.Check(_target->EndDraw(null, null), "EndDraw(clear)");
        }
        finally
        {
            GpuDevice.Release(ref dwrite);
            GpuDevice.Release(ref surface);
            GpuDevice.Release(ref d2d);
        }
    }

    private static IDWriteTextFormat* CreateFormat(IDWriteFactory* dwrite, string family, float size)
    {
        IDWriteTextFormat* format;
        fixed (char* f = family, locale = "es-ES")
        {
            GpuDevice.Check(dwrite->CreateTextFormat(f, null, DWRITE_FONT_WEIGHT.DWRITE_FONT_WEIGHT_SEMI_BOLD, DWRITE_FONT_STYLE.DWRITE_FONT_STYLE_NORMAL,
                DWRITE_FONT_STRETCH.DWRITE_FONT_STRETCH_NORMAL, size, locale, &format), "CreateTextFormat");
        }

        GpuDevice.Check(format->SetTextAlignment(DWRITE_TEXT_ALIGNMENT.DWRITE_TEXT_ALIGNMENT_CENTER), "SetTextAlignment");
        GpuDevice.Check(format->SetParagraphAlignment(DWRITE_PARAGRAPH_ALIGNMENT.DWRITE_PARAGRAPH_ALIGNMENT_CENTER), "SetParagraphAlignment");
        GpuDevice.Check(format->SetWordWrapping(DWRITE_WORD_WRAPPING.DWRITE_WORD_WRAPPING_NO_WRAP), "SetWordWrapping");
        return format;
    }
}
