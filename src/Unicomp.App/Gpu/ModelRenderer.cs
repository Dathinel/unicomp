using System.Numerics;
using Vector3 = System.Numerics.Vector3;
using System.Runtime.InteropServices;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;
using Unicomp.Core.Geometry;

namespace Unicomp.App.Gpu;

/// <summary>Pinta una <see cref="TriangleMesh"/> encajada en un cubo de arista 2 centrado en el origen, con la cámara orbital.</summary>
internal sealed unsafe partial class ModelRenderer : IDisposable
{
    private readonly GpuDevice _gpu;
    private ID3D11Buffer* _vertices;
    private ID3D11Buffer* _indices;
    private ID3D11Buffer* _constants;
    private ID3D11VertexShader* _vertexShader;
    private ID3D11PixelShader* _pixelShader;
    private ID3D11InputLayout* _layout;
    private ID3D11RasterizerState* _rasterizer;
    private uint _indexCount;
    private Matrix4x4 _world = Matrix4x4.Identity;

    [StructLayout(LayoutKind.Sequential)]
    private struct Vertex(Vector3 position, Vector3 normal, Vector4 color)
    {
        public Vector3 Position = position;
        public Vector3 Normal = normal;
        public Vector4 Color = color;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Frame
    {
        public Matrix4x4 World;
        public Matrix4x4 ViewProjection;
        public Vector3 LightDirection;
        public float Padding;
    }

    public ModelRenderer(GpuDevice gpu)
    {
        _gpu = gpu;
        try
        {
            CreateShaders();
            _constants = CreateBuffer(D3D11_BIND_FLAG.D3D11_BIND_CONSTANT_BUFFER, (uint)sizeof(Frame), null);
            // glTF trae las caras en sentido antihorario y hay piezas de una sola cara: no se descarta ninguna.
            var desc = new D3D11_RASTERIZER_DESC { FillMode = D3D11_FILL_MODE.D3D11_FILL_SOLID, CullMode = D3D11_CULL_MODE.D3D11_CULL_NONE, DepthClipEnable = true };
            ID3D11RasterizerState* rasterizer;
            GpuDevice.Check(_gpu.Device->CreateRasterizerState(&desc, &rasterizer), "CreateRasterizerState");
            _rasterizer = rasterizer;
            SetMesh(Cube());
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <summary>Sube la malla a la GPU y la encaja en el cubo de arista 2.</summary>
    public void SetMesh(TriangleMesh mesh)
    {
        var vertices = new Vertex[mesh.Positions.Count];
        for (int i = 0; i < vertices.Length; i++)
        {
            vertices[i] = new Vertex(mesh.Positions[i], mesh.Normals[i], mesh.Colors[i]);
        }

        var indices = mesh.Indices.ToArray();
        GpuDevice.Release(ref _vertices);
        GpuDevice.Release(ref _indices);
        _indexCount = 0;
        if (vertices.Length == 0 || indices.Length == 0)
        {
            return;
        }

        fixed (Vertex* v = vertices)
        fixed (uint* i = indices)
        {
            _vertices = CreateBuffer(D3D11_BIND_FLAG.D3D11_BIND_VERTEX_BUFFER, (uint)(vertices.Length * sizeof(Vertex)), v);
            _indices = CreateBuffer(D3D11_BIND_FLAG.D3D11_BIND_INDEX_BUFFER, (uint)(indices.Length * sizeof(uint)), i);
        }

        _indexCount = (uint)indices.Length;
        Vector3 size = mesh.Max - mesh.Min;
        float extent = MathF.Max(MathF.Max(size.X, size.Y), MathF.Max(size.Z, 1e-6f));
        _world = Matrix4x4.CreateTranslation(-(mesh.Min + mesh.Max) * 0.5f) * Matrix4x4.CreateScale(2f / extent);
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
        context->RSSetState(_rasterizer);
        if (_indexCount == 0)
        {
            context->OMSetRenderTargets(0, null, null);
            return;
        }

        var frame = new Frame
        {
            World = _world,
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
        context->IASetIndexBuffer(_indices, DXGI_FORMAT.DXGI_FORMAT_R32_UINT, 0);
        context->IASetPrimitiveTopology(D3D_PRIMITIVE_TOPOLOGY.D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
        context->VSSetShader(_vertexShader, null, 0);
        context->VSSetConstantBuffers(0, 1, &constants);
        context->PSSetShader(_pixelShader, null, 0);
        context->PSSetConstantBuffers(0, 1, &constants);
        context->DrawIndexed(_indexCount, 0, 0);
        context->OMSetRenderTargets(0, null, null);
    }

    public void Dispose()
    {
        GpuDevice.Release(ref _rasterizer);
        GpuDevice.Release(ref _layout);
        GpuDevice.Release(ref _pixelShader);
        GpuDevice.Release(ref _vertexShader);
        GpuDevice.Release(ref _constants);
        GpuDevice.Release(ref _indices);
        GpuDevice.Release(ref _vertices);
    }

    private void CreateShaders()
    {
        string source = ShaderCompiler.Load("Model.hlsl");
        byte[] vs = ShaderCompiler.Compile(source, "VsMain", "vs_5_0", "Model.hlsl");
        byte[] ps = ShaderCompiler.Compile(source, "PsMain", "ps_5_0", "Model.hlsl");
        fixed (byte* v = vs, p = ps)
        {
            ID3D11VertexShader* vertexShader;
            GpuDevice.Check(_gpu.Device->CreateVertexShader(v, (nuint)vs.Length, null, &vertexShader), "CreateVertexShader");
            _vertexShader = vertexShader;
            ID3D11PixelShader* pixelShader;
            GpuDevice.Check(_gpu.Device->CreatePixelShader(p, (nuint)ps.Length, null, &pixelShader), "CreatePixelShader");
            _pixelShader = pixelShader;

            fixed (byte* position = "POSITION\0"u8, normal = "NORMAL\0"u8, color = "COLOR\0"u8)
            {
                D3D11_INPUT_ELEMENT_DESC* elements = stackalloc D3D11_INPUT_ELEMENT_DESC[]
                {
                    new() { SemanticName = (sbyte*)position, Format = DXGI_FORMAT.DXGI_FORMAT_R32G32B32_FLOAT, AlignedByteOffset = 0, InputSlotClass = D3D11_INPUT_CLASSIFICATION.D3D11_INPUT_PER_VERTEX_DATA },
                    new() { SemanticName = (sbyte*)normal, Format = DXGI_FORMAT.DXGI_FORMAT_R32G32B32_FLOAT, AlignedByteOffset = 12, InputSlotClass = D3D11_INPUT_CLASSIFICATION.D3D11_INPUT_PER_VERTEX_DATA },
                    new() { SemanticName = (sbyte*)color, Format = DXGI_FORMAT.DXGI_FORMAT_R32G32B32A32_FLOAT, AlignedByteOffset = 24, InputSlotClass = D3D11_INPUT_CLASSIFICATION.D3D11_INPUT_PER_VERTEX_DATA },
                };
                ID3D11InputLayout* layout;
                GpuDevice.Check(_gpu.Device->CreateInputLayout(elements, 3, v, (nuint)vs.Length, &layout), "CreateInputLayout");
                _layout = layout;
            }
        }
    }

    /// <summary>Cubo de arista 1 que se ve al abrir, antes de elegir un componente.</summary>
    private static TriangleMesh Cube()
    {
        (Vector3 Normal, Vector3 Right, Vector3 Up)[] faces =
        [
            (Vector3.UnitZ, Vector3.UnitX, Vector3.UnitY),
            (-Vector3.UnitZ, -Vector3.UnitX, Vector3.UnitY),
            (Vector3.UnitX, -Vector3.UnitZ, Vector3.UnitY),
            (-Vector3.UnitX, Vector3.UnitZ, Vector3.UnitY),
            (Vector3.UnitY, Vector3.UnitX, -Vector3.UnitZ),
            (-Vector3.UnitY, Vector3.UnitX, Vector3.UnitZ),
        ];
        var positions = new Vector3[faces.Length * 4];
        var normals = new Vector3[positions.Length];
        var colors = new Vector4[positions.Length];
        var indices = new uint[faces.Length * 6];
        for (int f = 0; f < faces.Length; f++)
        {
            (Vector3 n, Vector3 r, Vector3 u) = faces[f];
            Vector3 center = n * 0.5f;
            positions[f * 4] = center - r * 0.5f - u * 0.5f;
            positions[f * 4 + 1] = center - r * 0.5f + u * 0.5f;
            positions[f * 4 + 2] = center + r * 0.5f + u * 0.5f;
            positions[f * 4 + 3] = center + r * 0.5f - u * 0.5f;
            for (int k = 0; k < 4; k++)
            {
                normals[f * 4 + k] = n;
                colors[f * 4 + k] = new Vector4(0.86f, 0.47f, 0.2f, 1f);
            }

            uint b = (uint)(f * 4);
            indices[f * 6] = b;
            indices[f * 6 + 1] = b + 1;
            indices[f * 6 + 2] = b + 2;
            indices[f * 6 + 3] = b;
            indices[f * 6 + 4] = b + 2;
            indices[f * 6 + 5] = b + 3;
        }

        return new TriangleMesh(positions, normals, colors, indices);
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
