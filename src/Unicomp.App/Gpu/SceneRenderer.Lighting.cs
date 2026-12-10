using System.Numerics;
using System.Runtime.CompilerServices;
using TerraFX.Interop.DirectX;
using Unicomp.Core.Geometry;
using Unicomp.Core.Meshes;
using Vec3 = System.Numerics.Vector3;

namespace Unicomp.App.Gpu;

internal sealed unsafe partial class SceneRenderer
{
    public SceneLighting? Lighting { get; set; }
    private ID3D11ShaderResourceView* _shadowMap;
    private ID3D11DepthStencilView* _shadowDepth;
    private ID3D11SamplerState* _shadowSampler;
    private ID3D11ShaderResourceView* _environment;
    private byte[]? _environmentBytes;
    private Matrix4x4 _shadowMatrix;
    private bool _shadowPass;
    private bool _shadowReady;

    [InlineArray(4)]
    private struct LightVectors { private Vector4 _first; }

    private void BindLighting()
    {
        if (_final is not null || _drawingIds || _shadowPass) return;
        ID3D11ShaderResourceView** views = stackalloc ID3D11ShaderResourceView*[2] { _shadowMap, _environment };
        _gpu.Context->PSSetShaderResources(4, 2, views);
        ID3D11SamplerState* sampler = _shadowSampler;
        _gpu.Context->PSSetSamplers(1, 1, &sampler);
    }

    private void FillLighting(ref Frame frame)
    {
        frame.ShadowMatrix = _shadowMatrix;
        frame.Environment = new(Lighting is null ? 0 : Lighting.Lights.Count + 1, _shadowReady ? 1 : 0, _environment != null ? 1 : 0, Lighting?.Ambient ?? .2f);
        if (Lighting is not { } lighting) return;
        for (int i = 0; i < Math.Min(4, lighting.Lights.Count); i++)
        {
            var light = lighting.Lights[i];
            frame.LightPositions[i] = new(light.Position[0], light.Position[1], light.Position[2], (float)light.Kind);
            var dir = Vec3.Normalize(new(light.Direction[0], light.Direction[1], light.Direction[2]));
            frame.LightDirections[i] = new(dir, MathF.Cos(light.ConeDegrees * MathF.PI / 360));
            frame.LightColors[i] = new(light.Color[0] * light.Energy, light.Color[1] * light.Energy, light.Color[2] * light.Energy, light.Size);
        }
    }

    /// <summary>Mapa de sombra de la luz principal. Las otras luces aportan relleno.</summary>
    public void PrepareShadows(OrbitCamera camera, Action draw)
    {
        if (_final is not null) return;
        _shadowReady = false;
        UpdateEnvironment();
        if (Lighting is not { Shadows: true, Lights.Count: > 0 } lighting) return;
        EnsureShadowMap();
        var light = lighting.Lights[0];
        var direction = Vec3.Normalize(new(light.Direction[0], light.Direction[1], light.Direction[2]));
        float extent = Math.Max(.05f, camera.Distance);
        Vec3 eye = light.Kind == LightKind.Sun ? camera.Target - direction * extent * 2 : new(light.Position[0], light.Position[1], light.Position[2]);
        Vec3 up = Math.Abs(Vec3.Dot(direction, Vec3.UnitY)) > .95f ? Vec3.UnitZ : Vec3.UnitY;
        var view = Matrix4x4.CreateLookAt(eye, eye + direction, up);
        var projection = light.Kind == LightKind.Sun ? Matrix4x4.CreateOrthographic(extent * 3, extent * 3, extent / 100, extent * 6)
            : Matrix4x4.CreatePerspectiveFieldOfView((light.Kind == LightKind.Spot ? light.ConeDegrees : 150) * MathF.PI / 180, 1, .001f, extent * 10);
        _shadowMatrix = view * projection;
        ID3D11ShaderResourceView* clear = null;
        _gpu.Context->PSSetShaderResources(4, 1, &clear);
        _shadowPass = true;
        try
        {
            _gpu.Context->OMSetRenderTargets(0, null, _shadowDepth);
            _gpu.Context->ClearDepthStencilView(_shadowDepth, (uint)D3D11_CLEAR_FLAG.D3D11_CLEAR_DEPTH, 1, 0);
            var viewport = new D3D11_VIEWPORT { Width = 1024, Height = 1024, MaxDepth = 1 };
            _gpu.Context->RSSetViewports(1, &viewport);
            _gpu.Context->RSSetState(_rasterizer);
            _gpu.Context->OMSetDepthStencilState(null, 0);
            _gpu.Context->IASetInputLayout(_layout);
            _gpu.Context->IASetPrimitiveTopology(D3D_PRIMITIVE_TOPOLOGY.D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
            _gpu.Context->VSSetShader(_vertexShader, null, 0);
            ID3D11Buffer* constants = _constants;
            _gpu.Context->VSSetConstantBuffers(0, 1, &constants);
            _viewProjection = _shadowMatrix;
            _gpu.Context->PSSetShader(null, null, 0);
            draw();
            _shadowReady = true;
        }
        finally { End(); _shadowPass = false; }
    }

    private void EnsureShadowMap()
    {
        if (_shadowMap != null) return;
        ID3D11Texture2D* texture = null;
        try
        {
            var desc = new D3D11_TEXTURE2D_DESC { Width = 1024, Height = 1024, MipLevels = 1, ArraySize = 1,
                Format = DXGI_FORMAT.DXGI_FORMAT_R32_TYPELESS, SampleDesc = new DXGI_SAMPLE_DESC(1, 0), Usage = D3D11_USAGE.D3D11_USAGE_DEFAULT,
                BindFlags = (uint)(D3D11_BIND_FLAG.D3D11_BIND_DEPTH_STENCIL | D3D11_BIND_FLAG.D3D11_BIND_SHADER_RESOURCE) };
            GpuDevice.Check(_gpu.Device->CreateTexture2D(&desc, null, &texture), "Mapa de sombras");
            var depth = new D3D11_DEPTH_STENCIL_VIEW_DESC { Format = DXGI_FORMAT.DXGI_FORMAT_D32_FLOAT, ViewDimension = D3D11_DSV_DIMENSION.D3D11_DSV_DIMENSION_TEXTURE2D };
            ID3D11DepthStencilView* dsv;
            GpuDevice.Check(_gpu.Device->CreateDepthStencilView((ID3D11Resource*)texture, &depth, &dsv), "Profundidad de sombras"); _shadowDepth = dsv;
            var resource = new D3D11_SHADER_RESOURCE_VIEW_DESC { Format = DXGI_FORMAT.DXGI_FORMAT_R32_FLOAT, ViewDimension = D3D_SRV_DIMENSION.D3D11_SRV_DIMENSION_TEXTURE2D };
            resource.Texture2D.MipLevels = 1;
            ID3D11ShaderResourceView* srv;
            GpuDevice.Check(_gpu.Device->CreateShaderResourceView((ID3D11Resource*)texture, &resource, &srv), "Lectura de sombras"); _shadowMap = srv;
            var sampler = new D3D11_SAMPLER_DESC { Filter = D3D11_FILTER.D3D11_FILTER_COMPARISON_MIN_MAG_LINEAR_MIP_POINT,
                AddressU = D3D11_TEXTURE_ADDRESS_MODE.D3D11_TEXTURE_ADDRESS_BORDER, AddressV = D3D11_TEXTURE_ADDRESS_MODE.D3D11_TEXTURE_ADDRESS_BORDER,
                AddressW = D3D11_TEXTURE_ADDRESS_MODE.D3D11_TEXTURE_ADDRESS_BORDER, ComparisonFunc = D3D11_COMPARISON_FUNC.D3D11_COMPARISON_LESS_EQUAL, MaxLOD = float.MaxValue };
            for (int i = 0; i < 4; i++) sampler.BorderColor[i] = 1;
            ID3D11SamplerState* state;
            GpuDevice.Check(_gpu.Device->CreateSamplerState(&sampler, &state), "Muestreo de sombras"); _shadowSampler = state;
        }
        catch { GpuDevice.Release(ref _shadowMap); GpuDevice.Release(ref _shadowDepth); GpuDevice.Release(ref _shadowSampler); throw; }
        finally { GpuDevice.Release(ref texture); }
    }

    private void UpdateEnvironment()
    {
        byte[]? bytes = Lighting?.Hdri;
        if (ReferenceEquals(bytes, _environmentBytes)) return;
        GpuDevice.Release(ref _environment); _environmentBytes = null;
        if (bytes is null) return;
        var image = RadianceImage.Read(bytes);
        ID3D11Texture2D* texture = null;
        try
        {
            var desc = new D3D11_TEXTURE2D_DESC { Width = (uint)image.Width, Height = (uint)image.Height, MipLevels = 1, ArraySize = 1,
                Format = DXGI_FORMAT.DXGI_FORMAT_R32G32B32A32_FLOAT, SampleDesc = new DXGI_SAMPLE_DESC(1, 0), Usage = D3D11_USAGE.D3D11_USAGE_IMMUTABLE,
                BindFlags = (uint)D3D11_BIND_FLAG.D3D11_BIND_SHADER_RESOURCE };
            fixed (float* data = image.Pixels)
            {
                var initial = new D3D11_SUBRESOURCE_DATA { pSysMem = data, SysMemPitch = (uint)image.Width * 16 };
                GpuDevice.Check(_gpu.Device->CreateTexture2D(&desc, &initial, &texture), "HDRI");
            }
            ID3D11ShaderResourceView* view;
            GpuDevice.Check(_gpu.Device->CreateShaderResourceView((ID3D11Resource*)texture, null, &view), "Vista HDRI"); _environment = view; _environmentBytes = bytes;
        }
        finally { GpuDevice.Release(ref texture); }
    }
}
