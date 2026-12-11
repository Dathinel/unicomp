// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Numerics;
using TerraFX.Interop.DirectX;
using Unicomp.Core.Geometry;
using Unicomp.Core.Animation;

namespace Unicomp.App.Gpu;

internal sealed unsafe partial class SceneRenderer
{
    /// <summary>Destino propio y anillo de tres staging. El dispositivo y todas las llamadas pertenecen al hilo de render.</summary>
    public void RenderOffline(int width, int height, long first, long count, Func<long, OrbitCamera> camera,
        Action<long> draw, Action<long, byte[]> write, CancellationToken cancellationToken,
        FinalRenderSettings? final = null, Action<long, int, byte[]>? preview = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        ArgumentNullException.ThrowIfNull(camera);
        ArgumentNullException.ThrowIfNull(draw);
        ArgumentNullException.ThrowIfNull(write);
        if (count == 0) return;
        if (final is not null)
        {
            RenderFinal(width, height, first, count, camera, draw, write, final, preview, cancellationToken);
            return;
        }
        int bytes = checked(width * height * 4);
        ID3D11Texture2D* texture = null;
        ID3D11RenderTargetView* target = null;
        ID3D11DepthStencilView* depth = null;
        var ring = new nint[3];
        try
        {
            var desc = new D3D11_TEXTURE2D_DESC
            {
                Width = (uint)width, Height = (uint)height, MipLevels = 1, ArraySize = 1,
                Format = DXGI_FORMAT.DXGI_FORMAT_B8G8R8A8_UNORM, SampleDesc = new DXGI_SAMPLE_DESC(1, 0),
                Usage = D3D11_USAGE.D3D11_USAGE_DEFAULT, BindFlags = (uint)D3D11_BIND_FLAG.D3D11_BIND_RENDER_TARGET,
            };
            GpuDevice.Check(_gpu.Device->CreateTexture2D(&desc, null, &texture), "Crear destino de animación");
            GpuDevice.Check(_gpu.Device->CreateRenderTargetView((ID3D11Resource*)texture, null, &target), "Crear vista de animación");
            depth = _gpu.CreateDepthStencil(width, height);
            desc.Usage = D3D11_USAGE.D3D11_USAGE_STAGING;
            desc.BindFlags = 0;
            desc.CPUAccessFlags = (uint)D3D11_CPU_ACCESS_FLAG.D3D11_CPU_ACCESS_READ;
            for (int i = 0; i < ring.Length; i++)
            {
                ID3D11Texture2D* staging;
                GpuDevice.Check(_gpu.Device->CreateTexture2D(&desc, null, &staging), "Crear staging de animación");
                ring[i] = (nint)staging;
            }
            for (long n = 0; n < checked(count + 2); n++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (n < count)
                {
                    long frame = checked(first + n);
                    Begin(target, depth, width, height, camera(frame), Vector4.Zero);
                    draw(frame);
                    End();
                    _gpu.Context->CopyResource((ID3D11Resource*)ring[n % 3], (ID3D11Resource*)texture);
                }
                if (n < 2) continue;
                var source = (ID3D11Resource*)ring[(n - 2) % 3];
                D3D11_MAPPED_SUBRESOURCE mapped;
                GpuDevice.Check(_gpu.Context->Map(source, 0, D3D11_MAP.D3D11_MAP_READ, 0, &mapped), "Leer cuadro de animación");
                var pixels = new byte[bytes];
                try
                {
                    for (int y = 0; y < height; y++)
                        new ReadOnlySpan<byte>((byte*)mapped.pData + y * mapped.RowPitch, width * 4).CopyTo(pixels.AsSpan(y * width * 4));
                }
                finally { _gpu.Context->Unmap(source, 0); }
                cancellationToken.ThrowIfCancellationRequested();
                write(checked(first + n - 2), pixels);
            }
        }
        finally
        {
            End();
            foreach (nint pointer in ring) if (pointer != 0) ((ID3D11Texture2D*)pointer)->Release();
            GpuDevice.Release(ref depth);
            GpuDevice.Release(ref target);
            GpuDevice.Release(ref texture);
        }
    }
}
