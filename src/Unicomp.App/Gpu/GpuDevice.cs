// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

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

    public static GpuDevice Create(bool debug = false)
    {
        HRESULT hr = CreateDevice(D3D_DRIVER_TYPE.D3D_DRIVER_TYPE_HARDWARE, debug, out ID3D11Device* device, out ID3D11DeviceContext* context);
        if (hr.FAILED)
        {
            Check(CreateDevice(D3D_DRIVER_TYPE.D3D_DRIVER_TYPE_WARP, debug, out device, out context), "D3D11CreateDevice");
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

    /// <summary>Búfer de profundidad (24 bits más 8 de plantilla) del tamaño dado, en píxeles.</summary>
    public ID3D11DepthStencilView* CreateDepthStencil(int width, int height)
    {
        ID3D11Texture2D* texture = null;
        try
        {
            var desc = new D3D11_TEXTURE2D_DESC
            {
                Width = (uint)width,
                Height = (uint)height,
                MipLevels = 1,
                ArraySize = 1,
                Format = DXGI_FORMAT.DXGI_FORMAT_D24_UNORM_S8_UINT,
                SampleDesc = new DXGI_SAMPLE_DESC(1, 0),
                Usage = D3D11_USAGE.D3D11_USAGE_DEFAULT,
                BindFlags = (uint)D3D11_BIND_FLAG.D3D11_BIND_DEPTH_STENCIL,
            };
            Check(Device->CreateTexture2D(&desc, null, &texture), "CreateTexture2D(depth)");
            ID3D11DepthStencilView* depth;
            Check(Device->CreateDepthStencilView((ID3D11Resource*)texture, null, &depth), "CreateDepthStencilView");
            return depth;
        }
        finally
        {
            Release(ref texture);
        }
    }

    /// <summary>Copia una textura BGRA de 8 bits a memoria, fila a fila; el <c>Map</c> espera a que la GPU termine de pintarla.</summary>
    public byte[] ReadPixels(ID3D11Texture2D* texture, int width, int height)
    {
        ID3D11Texture2D* staging = null;
        try
        {
            D3D11_TEXTURE2D_DESC desc;
            texture->GetDesc(&desc);
            desc.Usage = D3D11_USAGE.D3D11_USAGE_STAGING;
            desc.BindFlags = 0;
            desc.MiscFlags = 0;
            desc.CPUAccessFlags = (uint)D3D11_CPU_ACCESS_FLAG.D3D11_CPU_ACCESS_READ;
            Check(Device->CreateTexture2D(&desc, null, &staging), "CreateTexture2D(staging)");
            Context->CopyResource((ID3D11Resource*)staging, (ID3D11Resource*)texture);
            D3D11_MAPPED_SUBRESOURCE mapped;
            Check(Context->Map((ID3D11Resource*)staging, 0, D3D11_MAP.D3D11_MAP_READ, 0, &mapped), "Map");
            try
            {
                var pixels = new byte[width * height * 4];
                for (int y = 0; y < height; y++)
                {
                    new ReadOnlySpan<byte>((byte*)mapped.pData + y * mapped.RowPitch, width * 4).CopyTo(pixels.AsSpan(y * width * 4));
                }

                return pixels;
            }
            finally
            {
                Context->Unmap((ID3D11Resource*)staging, 0);
            }
        }
        finally
        {
            Release(ref staging);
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

    private static HRESULT CreateDevice(D3D_DRIVER_TYPE type, bool debug, out ID3D11Device* device, out ID3D11DeviceContext* context)
    {
        D3D_FEATURE_LEVEL* levels = stackalloc D3D_FEATURE_LEVEL[] { D3D_FEATURE_LEVEL.D3D_FEATURE_LEVEL_11_1, D3D_FEATURE_LEVEL.D3D_FEATURE_LEVEL_11_0 };
        ID3D11Device* d = null;
        ID3D11DeviceContext* c = null;
        D3D_FEATURE_LEVEL level;
        uint flags = (uint)D3D11_CREATE_DEVICE_FLAG.D3D11_CREATE_DEVICE_BGRA_SUPPORT;
        if (debug) flags |= (uint)D3D11_CREATE_DEVICE_FLAG.D3D11_CREATE_DEVICE_DEBUG;
        HRESULT hr = D3D11CreateDevice(null, type, HMODULE.NULL, flags,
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
