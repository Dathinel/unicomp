using System.Globalization;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;
using static TerraFX.Interop.DirectX.D3D11;
using static TerraFX.Interop.DirectX.DirectX;
using static TerraFX.Interop.Windows.Windows;

namespace Unicomp.App.Gpu;

/// <summary>Dispositivo Direct3D 11 (hardware, o WARP si no hay) con su contexto inmediato.</summary>
internal sealed unsafe partial class GpuDevice : IDisposable
{
    private GpuDevice(ID3D11Device* device, ID3D11DeviceContext* context)
    {
        Device = device;
        Context = context;
        AdapterName = ReadAdapterName();
    }

    public ID3D11Device* Device { get; private set; }

    public ID3D11DeviceContext* Context { get; private set; }

    public string AdapterName { get; }

    public static GpuDevice Create()
    {
        HRESULT hr = CreateDevice(D3D_DRIVER_TYPE.D3D_DRIVER_TYPE_HARDWARE, out ID3D11Device* device, out ID3D11DeviceContext* context);
        if (hr.FAILED)
        {
            Check(CreateDevice(D3D_DRIVER_TYPE.D3D_DRIVER_TYPE_WARP, out device, out context), "D3D11CreateDevice");
        }

        return new GpuDevice(device, context);
    }

    public static void Check(HRESULT hr, string operation)
    {
        if (hr.FAILED)
        {
            throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture, $"{operation} falló con HRESULT 0x{hr.Value:X8}."));
        }
    }

    public static void Release<T>(ref T* pointer)
        where T : unmanaged, IUnknown.Interface
    {
        if (pointer != null)
        {
            pointer->Release();
            pointer = null;
        }
    }

    public void Dispose()
    {
        ID3D11DeviceContext* context = Context;
        ID3D11Device* device = Device;
        Release(ref context);
        Release(ref device);
        Context = null;
        Device = null;
    }

    private static HRESULT CreateDevice(D3D_DRIVER_TYPE type, out ID3D11Device* device, out ID3D11DeviceContext* context)
    {
        D3D_FEATURE_LEVEL* levels = stackalloc D3D_FEATURE_LEVEL[] { D3D_FEATURE_LEVEL.D3D_FEATURE_LEVEL_11_1, D3D_FEATURE_LEVEL.D3D_FEATURE_LEVEL_11_0 };
        ID3D11Device* d = null;
        ID3D11DeviceContext* c = null;
        D3D_FEATURE_LEVEL level;
        HRESULT hr = D3D11CreateDevice(null, type, HMODULE.NULL, (uint)D3D11_CREATE_DEVICE_FLAG.D3D11_CREATE_DEVICE_BGRA_SUPPORT,
            levels, 2, D3D11_SDK_VERSION, &d, &level, &c);
        device = d;
        context = c;
        return hr;
    }

    private string ReadAdapterName()
    {
        IDXGIDevice* dxgi = null;
        IDXGIAdapter* adapter = null;
        try
        {
            if (Device->QueryInterface(__uuidof<IDXGIDevice>(), (void**)&dxgi).FAILED || dxgi->GetAdapter(&adapter).FAILED)
            {
                return "desconocido";
            }

            DXGI_ADAPTER_DESC desc;
            return adapter->GetDesc(&desc).SUCCEEDED ? new string((char*)&desc.Description).TrimEnd('\0') : "desconocido";
        }
        finally
        {
            Release(ref adapter);
            Release(ref dxgi);
        }
    }
}
