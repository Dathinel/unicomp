// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Numerics;
using TerraFX.Interop.DirectX;
using Unicomp.Core.Animation;

namespace Unicomp.App.Gpu;

internal sealed unsafe partial class SceneRenderer
{
    private ID3D11ShaderResourceView* _agxLut;

    private void BindAgx()
    {
        if (_agxLut == null)
        {
            var values = Agx.Lut;
            var pixels = new Vector4[values.Length];
            for (int i = 0; i < pixels.Length; i++) pixels[i] = new(values[i], 1);
            ID3D11Texture3D* texture = null;
            try
            {
                var desc = new D3D11_TEXTURE3D_DESC { Width = Agx.LutSize, Height = Agx.LutSize, Depth = Agx.LutSize, MipLevels = 1,
                    Format = DXGI_FORMAT.DXGI_FORMAT_R32G32B32A32_FLOAT, Usage = D3D11_USAGE.D3D11_USAGE_IMMUTABLE,
                    BindFlags = (uint)D3D11_BIND_FLAG.D3D11_BIND_SHADER_RESOURCE };
                fixed (Vector4* data = pixels)
                {
                    var initial = new D3D11_SUBRESOURCE_DATA { pSysMem = data, SysMemPitch = Agx.LutSize * 16, SysMemSlicePitch = Agx.LutSize * Agx.LutSize * 16 };
                    GpuDevice.Check(_gpu.Device->CreateTexture3D(&desc, &initial, &texture), "Crear LUT de AgX");
                }
                ID3D11ShaderResourceView* view;
                GpuDevice.Check(_gpu.Device->CreateShaderResourceView((ID3D11Resource*)texture, null, &view), "Leer LUT de AgX"); _agxLut = view;
            }
            finally { GpuDevice.Release(ref texture); }
        }
        ID3D11ShaderResourceView* lut = _agxLut;
        _gpu.Context->PSSetShaderResources(10, 1, &lut);
    }
}
