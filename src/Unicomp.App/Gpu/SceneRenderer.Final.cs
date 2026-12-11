// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using TerraFX.Interop.DirectX;
using Unicomp.Core.Animation;
using Unicomp.Core.Geometry;
using Vector3 = System.Numerics.Vector3;

namespace Unicomp.App.Gpu;

internal sealed unsafe partial class SceneRenderer
{
    private FinalResources? _final;
    private FinalRenderSettings? _finalSettings;

    [StructLayout(LayoutKind.Sequential)]
    private struct FinalFrame
    {
        public Matrix4x4 InverseViewProjection;
        public Vector4 Options, Resolve, Size;
    }

    private static readonly Lazy<(byte[] Vs, byte[] Ps, byte[] Quad, byte[] Accumulate, byte[] Resolve)> FinalBytecode = new(() =>
    {
        string source = Agx.Shader + "\n" + ShaderCompiler.Load("Lighting.hlsli") + "\n" + FinalAccumulation.Shader + "\n" + ShaderCompiler.Load("Final.hlsl");
        return (ShaderCompiler.Compile(source, "FinalVs", "vs_5_0", "Final.hlsl"),
            ShaderCompiler.Compile(source, "FinalPs", "ps_5_0", "Final.hlsl"),
            ShaderCompiler.Compile(source, "QuadVs", "vs_5_0", "Final.hlsl"),
            ShaderCompiler.Compile(source, "AccumulatePs", "ps_5_0", "Final.hlsl"),
            ShaderCompiler.Compile(source, "ResolvePs", "ps_5_0", "Final.hlsl"));
    });

    private void BindFinalMesh()
    {
        var f = _final!;
        var context = _gpu.Context;
        context->IASetInputLayout(_layout);
        context->VSSetShader(f.Vs, null, 0);
        context->PSSetShader(_shadowPass ? null : f.Ps, null, 0);
        context->OMSetBlendState(null, null, uint.MaxValue);
        context->OMSetDepthStencilState(null, 0);
        ID3D11Buffer* constants = _constants;
        context->VSSetConstantBuffers(0, 1, &constants);
        context->PSSetConstantBuffers(0, 1, &constants);
        constants = f.Constants;
        context->VSSetConstantBuffers(1, 1, &constants);
        context->PSSetConstantBuffers(1, 1, &constants);
    }

    private void RenderFinal(int width, int height, long first, long count, Func<long, OrbitCamera> camera,
        Action<long> draw, Action<long, byte[]> write, FinalRenderSettings settings,
        Action<long, int, byte[]>? preview, CancellationToken token)
    {
        settings.Validate();
        token.ThrowIfCancellationRequested();
        BindAgx();
        using var resources = new FinalResources(this, width, height);
        _final = resources;
        _finalSettings = settings;
        var context = _gpu.Context;
        var report = Stopwatch.StartNew();
        try
        {
            for (long frame = first; frame < checked(first + count); frame++)
            {
                token.ThrowIfCancellationRequested();
                OrbitCamera view = camera(frame);
                UpdateEnvironment();
                var lighting = EffectiveLighting!;
                Vector4 clear = default;
                context->ClearRenderTargetView(resources.Average[0].Target, (float*)&clear);
                context->ClearRenderTargetView(resources.Average[1].Target, (float*)&clear);
                int previous = 0;
                var data = new FinalFrame
                {
                    Options = new(settings.Exposure, settings.EnvironmentStrength, settings.EnvironmentRotation, settings.Shadows ? 1 : 0),
                    Resolve = new(1, settings.AmbientOcclusion ? 1 : 0, settings.Transparent ? 1 : 0, 0),
                    Size = new(width, height, 0, 0),
                };
                for (int sample = 0; sample < settings.Samples; sample++)
                {
                    token.ThrowIfCancellationRequested();
                    UnbindFinalTextures();
                    Vector2 jitter = FinalSampling.Offset(sample);
                    float radius = MathF.Max(.15f, view.Distance);
                    Vector3 center = view.Target;
                    _shadowReady = false;
                    if (settings.Shadows && lighting.Shadows && lighting.Lights.Count > 0)
                        RenderShadow(ShadowMatrix(lighting.Lights[0], view, jitter), () => draw(frame));
                    UnbindFinalTextures();
                    Begin(resources.Color.Target, resources.Depth.Depth, width, height, view, Vector4.Zero);
                    _viewProjection = view.View * FinalSampling.Jitter(view.Projection((float)width / height), jitter, width, height);
                    Matrix4x4.Invert(_viewProjection, out data.InverseViewProjection);
                    data.Resolve.W = 0;
                    data.Size.Z = sample;
                    data.Resolve.X = FinalAccumulation.Weight(sample + 1);
                    UpdateFinal(data);
                    draw(frame);
                    if (settings.ShadowPlane && _shadowReady)
                    {
                        data.Resolve.W = 1;
                        UpdateFinal(data);
                        Draw(resources.Plane, Matrix4x4.CreateScale(radius * 4, 1, radius * 4)
                            * Matrix4x4.CreateTranslation(center.X, settings.GroundY, center.Z), Vector4.One);
                        data.Resolve.W = 0;
                    }
                    End();
                    UpdateFinal(data);
                    int next = 1 - previous;
                    QuadFinal(resources.Average[next].Target, width, height, resources.Accumulate, resources.Average[previous].View, accumulate: true);
                    previous = next;
                    bool last = sample + 1 == settings.Samples;
                    if (last || (preview is not null && report.ElapsedMilliseconds >= 100))
                    {
                        token.ThrowIfCancellationRequested();
                        QuadFinal(resources.Output.Target, width, height, resources.Resolve, resources.Average[previous].View, accumulate: false);
                        byte[] pixels = _gpu.ReadPixels(resources.Output.Texture, width, height);
                        token.ThrowIfCancellationRequested();
                        if (last) write(frame, pixels);
                        else { preview!(frame, sample + 1, pixels); report.Restart(); }
                    }
                }
            }
        }
        finally
        {
            End(); UnbindFinalTextures(); _final = null; _finalSettings = null; _shadowPass = false; _shadowReady = false;
            ID3D11Buffer* none = null;
            context->VSSetConstantBuffers(1, 1, &none);
            context->PSSetConstantBuffers(1, 1, &none);
        }
    }

    private void UpdateFinal(FinalFrame frame) => _gpu.Context->UpdateSubresource((ID3D11Resource*)_final!.Constants, 0, null, &frame, 0, 0);

    private void UnbindFinalTextures()
    {
        ID3D11ShaderResourceView** none = stackalloc ID3D11ShaderResourceView*[11];
        for (int i = 0; i < 11; i++) none[i] = null;
        _gpu.Context->PSSetShaderResources(0, 11, none);
    }

    private void QuadFinal(ID3D11RenderTargetView* target, int width, int height, ID3D11PixelShader* shader, ID3D11ShaderResourceView* previous, bool accumulate)
    {
        var context = _gpu.Context;
        UnbindFinalTextures();
        context->OMSetRenderTargets(1, &target, null);
        var viewport = new D3D11_VIEWPORT { Width = width, Height = height, MaxDepth = 1 };
        context->RSSetViewports(1, &viewport);
        context->OMSetBlendState(null, null, uint.MaxValue);
        context->OMSetDepthStencilState(_noDepth, 0);
        context->IASetInputLayout(null);
        context->VSSetShader(_final!.Quad, null, 0);
        context->PSSetShader(shader, null, 0);
        ID3D11Buffer* buffer = _final.Constants;
        context->PSSetConstantBuffers(1, 1, &buffer);
        BindLighting();
        var frame = new Frame { Eye = new(_eye, 1) };
        FillLighting(ref frame);
        context->UpdateSubresource((ID3D11Resource*)_constants, 0, null, &frame, 0, 0);
        buffer = _constants;
        context->PSSetConstantBuffers(0, 1, &buffer);
        ID3D11ShaderResourceView** views = stackalloc ID3D11ShaderResourceView*[3]
        { accumulate ? _final.Color.View : null, accumulate ? _final.Depth.View : null, previous };
        context->PSSetShaderResources(7, 3, views);
        context->Draw(3, 0);
        End();
        UnbindFinalTextures();
    }

    private sealed partial class FinalTexture : IDisposable
    {
        public ID3D11Texture2D* Texture;
        public ID3D11RenderTargetView* Target;
        public ID3D11ShaderResourceView* View;
        public ID3D11DepthStencilView* Depth;

        public FinalTexture(GpuDevice gpu, int width, int height, DXGI_FORMAT format, bool depth = false)
        {
            try
            {
                var desc = new D3D11_TEXTURE2D_DESC { Width = (uint)width, Height = (uint)height, MipLevels = 1, ArraySize = 1,
                    Format = format, SampleDesc = new(1, 0), BindFlags = (uint)(D3D11_BIND_FLAG.D3D11_BIND_SHADER_RESOURCE |
                        (depth ? D3D11_BIND_FLAG.D3D11_BIND_DEPTH_STENCIL : D3D11_BIND_FLAG.D3D11_BIND_RENDER_TARGET)) };
                fixed (ID3D11Texture2D** texture = &Texture) GpuDevice.Check(gpu.Device->CreateTexture2D(&desc, null, texture), "Crear textura de Render final");
                var srv = new D3D11_SHADER_RESOURCE_VIEW_DESC { Format = depth ? DXGI_FORMAT.DXGI_FORMAT_R32_FLOAT : format,
                    ViewDimension = D3D_SRV_DIMENSION.D3D11_SRV_DIMENSION_TEXTURE2D, Texture2D = new() { MipLevels = 1 } };
                fixed (ID3D11ShaderResourceView** view = &View) GpuDevice.Check(gpu.Device->CreateShaderResourceView((ID3D11Resource*)Texture, &srv, view), "Crear lectura de Render final");
                if (depth)
                {
                    var dsv = new D3D11_DEPTH_STENCIL_VIEW_DESC { Format = DXGI_FORMAT.DXGI_FORMAT_D32_FLOAT, ViewDimension = D3D11_DSV_DIMENSION.D3D11_DSV_DIMENSION_TEXTURE2D };
                    fixed (ID3D11DepthStencilView** view = &Depth) GpuDevice.Check(gpu.Device->CreateDepthStencilView((ID3D11Resource*)Texture, &dsv, view), "Crear profundidad de Render final");
                }
                else fixed (ID3D11RenderTargetView** view = &Target) GpuDevice.Check(gpu.Device->CreateRenderTargetView((ID3D11Resource*)Texture, null, view), "Crear destino de Render final");
            }
            catch { Dispose(); throw; }
        }

        public void Dispose() { GpuDevice.Release(ref Depth); GpuDevice.Release(ref View); GpuDevice.Release(ref Target); GpuDevice.Release(ref Texture); }
    }

    private sealed partial class FinalResources : IDisposable
    {
        public ID3D11VertexShader* Vs;
        public ID3D11VertexShader* Quad;
        public ID3D11PixelShader* Ps;
        public ID3D11PixelShader* Accumulate;
        public ID3D11PixelShader* Resolve;
        public ID3D11Buffer* Constants;
        public FinalTexture Color = null!, Depth = null!, Output = null!;
        public FinalTexture[] Average = [];
        public GpuMesh Plane = null!;

        public FinalResources(SceneRenderer renderer, int width, int height)
        {
            var gpu = renderer._gpu;
            try
            {
                var code = FinalBytecode.Value;
                fixed (byte* v = code.Vs, q = code.Quad, p = code.Ps, a = code.Accumulate, r = code.Resolve)
                fixed (ID3D11VertexShader** vs = &Vs, quad = &Quad)
                fixed (ID3D11PixelShader** ps = &Ps, accumulate = &Accumulate, resolve = &Resolve)
                {
                    GpuDevice.Check(gpu.Device->CreateVertexShader(v, (nuint)code.Vs.Length, null, vs), "Crear vértices finales");
                    GpuDevice.Check(gpu.Device->CreateVertexShader(q, (nuint)code.Quad.Length, null, quad), "Crear triángulo final");
                    GpuDevice.Check(gpu.Device->CreatePixelShader(p, (nuint)code.Ps.Length, null, ps), "Crear luz final");
                    GpuDevice.Check(gpu.Device->CreatePixelShader(a, (nuint)code.Accumulate.Length, null, accumulate), "Crear acumulación final");
                    GpuDevice.Check(gpu.Device->CreatePixelShader(r, (nuint)code.Resolve.Length, null, resolve), "Crear AgX final");
                }
                Constants = renderer.CreateBuffer(D3D11_BIND_FLAG.D3D11_BIND_CONSTANT_BUFFER, (uint)sizeof(FinalFrame), null, dynamic: false);
                Color = new(gpu, width, height, DXGI_FORMAT.DXGI_FORMAT_R16G16B16A16_FLOAT);
                Depth = new(gpu, width, height, DXGI_FORMAT.DXGI_FORMAT_R32_TYPELESS, depth: true);
                Output = new(gpu, width, height, DXGI_FORMAT.DXGI_FORMAT_B8G8R8A8_UNORM);
                // Asignar cada elemento antes del siguiente permite limpiar una creación parcial.
                Average = new FinalTexture[2];
                Average[0] = new(gpu, width, height, DXGI_FORMAT.DXGI_FORMAT_R16G16B16A16_FLOAT);
                Average[1] = new(gpu, width, height, DXGI_FORMAT.DXGI_FORMAT_R16G16B16A16_FLOAT);
                Plane = renderer.Upload(new TriangleMesh([new(-1, 0, -1), new(-1, 0, 1), new(1, 0, 1), new(1, 0, -1)],
                    [Vector3.UnitY, Vector3.UnitY, Vector3.UnitY, Vector3.UnitY], [Vector4.One, Vector4.One, Vector4.One, Vector4.One], [0, 1, 2, 0, 2, 3]));
            }
            catch { Dispose(); throw; }
        }

        public void Dispose()
        {
            GpuDevice.Release(ref Vs); GpuDevice.Release(ref Quad); GpuDevice.Release(ref Ps); GpuDevice.Release(ref Accumulate); GpuDevice.Release(ref Resolve);
            GpuDevice.Release(ref Constants);
            Color?.Dispose(); Depth?.Dispose(); Output?.Dispose(); Plane?.Dispose();
            foreach (var average in Average) average?.Dispose();
        }
    }
}
