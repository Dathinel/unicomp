// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;
using static TerraFX.Interop.DirectX.DXGI;
using static TerraFX.Interop.Windows.Windows;

namespace Unicomp.App.Gpu;

/// <summary>
/// Cadena de intercambio de composición (flip model, dos búferes) para un <c>SwapChainPanel</c>, con su vista de
/// destino y su búfer de profundidad en píxeles físicos; la matriz inversa de la escala la devuelve a unidades del panel.
/// </summary>
internal sealed unsafe partial class CompositionSwapChain : IDisposable
{
    private readonly GpuDevice _gpu;
    private IDXGISwapChain1* _swapChain;
    private ID3D11RenderTargetView* _target;
    private ID3D11DepthStencilView* _depth;

    public CompositionSwapChain(GpuDevice gpu, int width, int height, float scaleX, float scaleY)
    {
        _gpu = gpu;
        try
        {
            Create(Math.Max(1, width), Math.Max(1, height));
            SetScale(scaleX, scaleY);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <summary><c>IDXGISwapChain1*</c> para <c>ISwapChainPanelNative::SetSwapChain</c>.</summary>
    public nint NativeSwapChain => (nint)_swapChain;

    public ID3D11RenderTargetView* Target => _target;

    public ID3D11DepthStencilView* Depth => _depth;

    public int Width { get; private set; }

    public int Height { get; private set; }

    public void Resize(int width, int height, float scaleX, float scaleY)
    {
        width = Math.Max(1, width);
        height = Math.Max(1, height);
        if (width != Width || height != Height)
        {
            _gpu.Context->OMSetRenderTargets(0, null, null);
            GpuDevice.Release(ref _target);
            GpuDevice.Release(ref _depth);
            GpuDevice.Check(_swapChain->ResizeBuffers(0, (uint)width, (uint)height, DXGI_FORMAT.DXGI_FORMAT_UNKNOWN, 0), "ResizeBuffers");
            Width = width;
            Height = height;
            CreateViews();
        }

        SetScale(scaleX, scaleY);
    }

    /// <param name="syncInterval">1 espera al vsync (lo normal); 0 presenta sin esperar, para medir cuadros por segundo.</param>
    public void Present(uint syncInterval = 1) => GpuDevice.Check(_swapChain->Present(syncInterval, 0), "Present");

    /// <summary>Copia el búfer trasero (lo pintado y aún no presentado) a memoria como BGRA de 8 bits, fila a fila.</summary>
    public byte[] ReadPixels()
    {
        ID3D11Texture2D* buffer = null;
        try
        {
            GpuDevice.Check(_swapChain->GetBuffer(0, __uuidof<ID3D11Texture2D>(), (void**)&buffer), "GetBuffer");
            return _gpu.ReadPixels(buffer, Width, Height);
        }
        finally
        {
            GpuDevice.Release(ref buffer);
        }
    }

    public void Dispose()
    {
        GpuDevice.Release(ref _depth);
        GpuDevice.Release(ref _target);
        GpuDevice.Release(ref _swapChain);
    }

    private void SetScale(float scaleX, float scaleY)
    {
        if (!(scaleX > 0) || !(scaleY > 0))
        {
            return;
        }

        IDXGISwapChain2* swapChain2 = null;
        GpuDevice.Check(_swapChain->QueryInterface(__uuidof<IDXGISwapChain2>(), (void**)&swapChain2), "QueryInterface(IDXGISwapChain2)");
        try
        {
            var matrix = new DXGI_MATRIX_3X2_F { _11 = 1f / scaleX, _22 = 1f / scaleY };
            GpuDevice.Check(swapChain2->SetMatrixTransform(&matrix), "SetMatrixTransform");
        }
        finally
        {
            GpuDevice.Release(ref swapChain2);
        }
    }

    private void Create(int width, int height)
    {
        IDXGIDevice* dxgiDevice = null;
        IDXGIAdapter* adapter = null;
        IDXGIFactory2* factory = null;
        try
        {
            GpuDevice.Check(_gpu.Device->QueryInterface(__uuidof<IDXGIDevice>(), (void**)&dxgiDevice), "QueryInterface(IDXGIDevice)");
            GpuDevice.Check(dxgiDevice->GetAdapter(&adapter), "GetAdapter");
            GpuDevice.Check(adapter->GetParent(__uuidof<IDXGIFactory2>(), (void**)&factory), "GetParent(IDXGIFactory2)");
            var desc = new DXGI_SWAP_CHAIN_DESC1
            {
                Width = (uint)width,
                Height = (uint)height,
                Format = DXGI_FORMAT.DXGI_FORMAT_B8G8R8A8_UNORM,
                SampleDesc = new DXGI_SAMPLE_DESC(1, 0),
                BufferUsage = DXGI_USAGE_RENDER_TARGET_OUTPUT,
                BufferCount = 2,
                // Las cadenas de composición solo admiten STRETCH.
                Scaling = DXGI_SCALING.DXGI_SCALING_STRETCH,
                SwapEffect = DXGI_SWAP_EFFECT.DXGI_SWAP_EFFECT_FLIP_DISCARD,
                AlphaMode = DXGI_ALPHA_MODE.DXGI_ALPHA_MODE_IGNORE,
            };
            IDXGISwapChain1* swapChain;
            GpuDevice.Check(factory->CreateSwapChainForComposition((IUnknown*)_gpu.Device, &desc, null, &swapChain), "CreateSwapChainForComposition");
            _swapChain = swapChain;
            Width = width;
            Height = height;
            CreateViews();
        }
        finally
        {
            GpuDevice.Release(ref factory);
            GpuDevice.Release(ref adapter);
            GpuDevice.Release(ref dxgiDevice);
        }
    }

    private void CreateViews()
    {
        ID3D11Texture2D* buffer = null;
        try
        {
            GpuDevice.Check(_swapChain->GetBuffer(0, __uuidof<ID3D11Texture2D>(), (void**)&buffer), "GetBuffer");
            ID3D11RenderTargetView* target;
            GpuDevice.Check(_gpu.Device->CreateRenderTargetView((ID3D11Resource*)buffer, null, &target), "CreateRenderTargetView");
            _target = target;
            _depth = _gpu.CreateDepthStencil(Width, Height);
        }
        finally
        {
            GpuDevice.Release(ref buffer);
        }
    }
}
