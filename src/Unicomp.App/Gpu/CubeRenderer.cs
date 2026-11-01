using System.Numerics;
using Vector3 = System.Numerics.Vector3;
using System.Runtime.InteropServices;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;
using Unicomp.Core.Geometry;

namespace Unicomp.App.Gpu;

/// <summary>Un cubo de arista 1 con una luz, el experimento 2 del plan; se pinta con la cámara orbital.</summary>
internal sealed unsafe partial class CubeRenderer : IDisposable
{
    private const int IndexCount = 36;
    private readonly GpuDevice _gpu;
    private ID3D11Buffer* _vertices;
    private ID3D11Buffer* _indices;
    private ID3D11Buffer* _constants;
    private ID3D11VertexShader* _vertexShader;
    private ID3D11PixelShader* _pixelShader;
    private ID3D11InputLayout* _layout;

    [StructLayout(LayoutKind.Sequential)]
    private struct Vertex(Vector3 position, Vector3 normal)
    {
        public Vector3 Position = position;
        public Vector3 Normal = normal;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Frame
    {
        public Matrix4x4 ViewProjection;
        public Vector3 LightDirection;
        public float Padding;
    }

    public CubeRenderer(GpuDevice gpu)
    {
        _gpu = gpu;
        try
        {
            CreateShaders();
            CreateBuffers();
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public void Draw(CompositionSwapChain swapChain, OrbitCamera camera)
    {
        ID3D11DeviceContext* context = _gpu.Context;
        ID3D11RenderTargetView* target = swapChain.Target;
        context->OMSetRenderTargets(1, &target, swapChain.Depth);
        float* background = stackalloc float[] { 0.12f, 0.12f, 0.13f, 1f };
        context->ClearRenderTargetView(target, background);
        context->ClearDepthStencilView(swapChain.Depth, (uint)D3D11_CLEAR_FLAG.D3D11_CLEAR_DEPTH, 1f, 0);
        var viewport = new D3D11_VIEWPORT { Width = swapChain.Width, Height = swapChain.Height, MaxDepth = 1f };
        context->RSSetViewports(1, &viewport);

        var frame = new Frame
        {
            ViewProjection = camera.View * camera.Projection((float)swapChain.Width / swapChain.Height),
            LightDirection = Vector3.Normalize(new Vector3(-0.5f, -1f, -0.7f)),
        };
        context->UpdateSubresource((ID3D11Resource*)_constants, 0, null, &frame, 0, 0);

        uint stride = (uint)sizeof(Vertex);
        uint offset = 0;
        ID3D11Buffer* vertices = _vertices;
        ID3D11Buffer* constants = _constants;
        context->IASetInputLayout(_layout);
        context->IASetVertexBuffers(0, 1, &vertices, &stride, &offset);
        context->IASetIndexBuffer(_indices, DXGI_FORMAT.DXGI_FORMAT_R16_UINT, 0);
        context->IASetPrimitiveTopology(D3D_PRIMITIVE_TOPOLOGY.D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
        context->VSSetShader(_vertexShader, null, 0);
        context->VSSetConstantBuffers(0, 1, &constants);
        context->PSSetShader(_pixelShader, null, 0);
        context->PSSetConstantBuffers(0, 1, &constants);
        context->DrawIndexed(IndexCount, 0, 0);
        context->OMSetRenderTargets(0, null, null);
    }

    public void Dispose()
    {
        GpuDevice.Release(ref _layout);
        GpuDevice.Release(ref _pixelShader);
        GpuDevice.Release(ref _vertexShader);
        GpuDevice.Release(ref _constants);
        GpuDevice.Release(ref _indices);
        GpuDevice.Release(ref _vertices);
    }

    private void CreateShaders()
    {
        string source = ShaderCompiler.Load("Cube.hlsl");
        byte[] vs = ShaderCompiler.Compile(source, "VsMain", "vs_5_0", "Cube.hlsl");
        byte[] ps = ShaderCompiler.Compile(source, "PsMain", "ps_5_0", "Cube.hlsl");
        fixed (byte* v = vs, p = ps)
        {
            ID3D11VertexShader* vertexShader;
            GpuDevice.Check(_gpu.Device->CreateVertexShader(v, (nuint)vs.Length, null, &vertexShader), "CreateVertexShader");
            _vertexShader = vertexShader;
            ID3D11PixelShader* pixelShader;
            GpuDevice.Check(_gpu.Device->CreatePixelShader(p, (nuint)ps.Length, null, &pixelShader), "CreatePixelShader");
            _pixelShader = pixelShader;

            fixed (byte* position = "POSITION\0"u8, normal = "NORMAL\0"u8)
            {
                D3D11_INPUT_ELEMENT_DESC* elements = stackalloc D3D11_INPUT_ELEMENT_DESC[]
                {
                    new() { SemanticName = (sbyte*)position, Format = DXGI_FORMAT.DXGI_FORMAT_R32G32B32_FLOAT, AlignedByteOffset = 0, InputSlotClass = D3D11_INPUT_CLASSIFICATION.D3D11_INPUT_PER_VERTEX_DATA },
                    new() { SemanticName = (sbyte*)normal, Format = DXGI_FORMAT.DXGI_FORMAT_R32G32B32_FLOAT, AlignedByteOffset = 12, InputSlotClass = D3D11_INPUT_CLASSIFICATION.D3D11_INPUT_PER_VERTEX_DATA },
                };
                ID3D11InputLayout* layout;
                GpuDevice.Check(_gpu.Device->CreateInputLayout(elements, 2, v, (nuint)vs.Length, &layout), "CreateInputLayout");
                _layout = layout;
            }
        }
    }

    private void CreateBuffers()
    {
        // Cada cara: normal, eje derecha y eje arriba vistos desde fuera (derecha × arriba = normal), en sentido horario.
        (Vector3 Normal, Vector3 Right, Vector3 Up)[] faces =
        [
            (Vector3.UnitZ, Vector3.UnitX, Vector3.UnitY),
            (-Vector3.UnitZ, -Vector3.UnitX, Vector3.UnitY),
            (Vector3.UnitX, -Vector3.UnitZ, Vector3.UnitY),
            (-Vector3.UnitX, Vector3.UnitZ, Vector3.UnitY),
            (Vector3.UnitY, Vector3.UnitX, -Vector3.UnitZ),
            (-Vector3.UnitY, Vector3.UnitX, Vector3.UnitZ),
        ];
        var vertices = new Vertex[faces.Length * 4];
        var indices = new ushort[IndexCount];
        for (int f = 0; f < faces.Length; f++)
        {
            (Vector3 n, Vector3 r, Vector3 u) = faces[f];
            Vector3 center = n * 0.5f;
            vertices[f * 4] = new Vertex(center - r * 0.5f - u * 0.5f, n);
            vertices[f * 4 + 1] = new Vertex(center - r * 0.5f + u * 0.5f, n);
            vertices[f * 4 + 2] = new Vertex(center + r * 0.5f + u * 0.5f, n);
            vertices[f * 4 + 3] = new Vertex(center + r * 0.5f - u * 0.5f, n);
            ushort b = (ushort)(f * 4);
            indices[f * 6] = b;
            indices[f * 6 + 1] = (ushort)(b + 1);
            indices[f * 6 + 2] = (ushort)(b + 2);
            indices[f * 6 + 3] = b;
            indices[f * 6 + 4] = (ushort)(b + 2);
            indices[f * 6 + 5] = (ushort)(b + 3);
        }

        fixed (Vertex* v = vertices)
        fixed (ushort* i = indices)
        {
            _vertices = CreateBuffer(D3D11_BIND_FLAG.D3D11_BIND_VERTEX_BUFFER, (uint)(vertices.Length * sizeof(Vertex)), v);
            _indices = CreateBuffer(D3D11_BIND_FLAG.D3D11_BIND_INDEX_BUFFER, (uint)(indices.Length * sizeof(ushort)), i);
        }

        _constants = CreateBuffer(D3D11_BIND_FLAG.D3D11_BIND_CONSTANT_BUFFER, (uint)sizeof(Frame), null);
    }

    private ID3D11Buffer* CreateBuffer(D3D11_BIND_FLAG bind, uint size, void* data)
    {
        var desc = new D3D11_BUFFER_DESC { ByteWidth = size, Usage = D3D11_USAGE.D3D11_USAGE_DEFAULT, BindFlags = (uint)bind };
        var initial = new D3D11_SUBRESOURCE_DATA { pSysMem = data };
        ID3D11Buffer* buffer;
        GpuDevice.Check(_gpu.Device->CreateBuffer(&desc, data == null ? null : &initial, &buffer), "CreateBuffer");
        return buffer;
    }
}
