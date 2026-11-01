using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;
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
    private readonly Dictionary<string, int> _cells = [];
    private ID3D11Texture2D* _texture;
    private ID3D11ShaderResourceView* _view;
    private ID2D1RenderTarget* _target;
    private ID2D1SolidColorBrush* _brush;
    private IDWriteTextFormat* _format;
    private IDWriteTextFormat* _boardFormat;
    private IDWriteTextFormat* _iconFormat;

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

    /// <summary>Rectángulo (u0, v0, u1, v1) del texto en la textura; lo rasteriza la primera vez. Llena la rejilla: reutiliza la última celda.</summary>
    public (float U0, float V0, float U1, float V1) Cell(string text, LabelStyle style = LabelStyle.Text)
    {
        string key = (char)('0' + (int)style) + text;
        if (!_cells.TryGetValue(key, out int index))
        {
            index = Math.Min(_cells.Count, Columns * Rows - 1);
            if (index == Columns * Rows - 1)
            {
                foreach (var old in _cells.Where(c => c.Value == index).Select(c => c.Key).ToList()) _cells.Remove(old);
            }

            _cells[key] = index;
            Rasterize(text, index, style switch { LabelStyle.Board => _boardFormat, LabelStyle.Icon => _iconFormat, _ => _format });
        }

        int col = index % Columns, row = index / Columns;
        return ((float)col / Columns, (float)row / Rows, (float)(col + 1) / Columns, (float)(row + 1) / Rows);
    }

    public void Dispose()
    {
        GpuDevice.Release(ref _iconFormat);
        GpuDevice.Release(ref _boardFormat);
        GpuDevice.Release(ref _format);
        GpuDevice.Release(ref _brush);
        GpuDevice.Release(ref _target);
        GpuDevice.Release(ref _view);
        GpuDevice.Release(ref _texture);
    }

    private void Rasterize(string text, int index, IDWriteTextFormat* format)
    {
        var rect = new D2D_RECT_F { left = index % Columns * CellWidth + 2, top = index / Columns * CellHeight, right = (index % Columns + 1) * CellWidth - 2, bottom = (index / Columns + 1) * CellHeight };
        _target->BeginDraw();
        fixed (char* t = text)
        {
            _target->DrawText(t, (uint)text.Length, format, &rect, (ID2D1Brush*)_brush, D2D1_DRAW_TEXT_OPTIONS.D2D1_DRAW_TEXT_OPTIONS_CLIP, DWRITE_MEASURING_MODE.DWRITE_MEASURING_MODE_NATURAL);
        }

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
