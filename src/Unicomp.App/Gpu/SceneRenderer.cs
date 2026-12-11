// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Numerics;
using Vector3 = System.Numerics.Vector3;
using System.Runtime.InteropServices;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;
using Unicomp.Core.Geometry;
using Unicomp.Core.Animation;
using Unicomp.App.Views.Canvas.Logic;

namespace Unicomp.App.Gpu;

/// <summary>Malla subida a la GPU: se pinta tantas veces como instancias haya.</summary>
internal sealed unsafe partial class GpuMesh : IDisposable
{
    public ID3D11Buffer* Vertices;
    public ID3D11Buffer* Indices;
    public uint IndexCount;
    public Unicomp.Core.Meshes.PbrSurface? Surface;
    public ID3D11ShaderResourceView* ColorTexture;
    public ID3D11ShaderResourceView* NormalTexture;
    public ID3D11ShaderResourceView* MetallicRoughnessTexture;
    public ID3D11ShaderResourceView* EmissionTexture;
    public List<string> TextureWarnings { get; } = [];

    public void Dispose()
    {
        GpuDevice.Release(ref ColorTexture);
        GpuDevice.Release(ref NormalTexture);
        GpuDevice.Release(ref MetallicRoughnessTexture);
        GpuDevice.Release(ref EmissionTexture);
        GpuDevice.Release(ref Indices);
        GpuDevice.Release(ref Vertices);
    }
}

/// <summary>Pinta la escena en metros con la cámara orbital: mallas con su matriz de mundo y tinte, y rótulos como billboards con la textura del atlas.</summary>
internal sealed unsafe partial class SceneRenderer : IDisposable
{
    private readonly GpuDevice _gpu;
    private ID3D11Buffer* _constants;
    private ID3D11VertexShader* _vertexShader;
    private ID3D11PixelShader* _pixelShader;
    private ID3D11PixelShader* _idPixelShader;
    private ID3D11DepthStencilState* _depthLessEqual;
    private ID3D11InputLayout* _layout;
    private ID3D11VertexShader* _labelVertexShader;
    private ID3D11PixelShader* _labelPixelShader;
    private ID3D11InputLayout* _labelLayout;
    private ID3D11Buffer* _labelVertices;
    private uint _labelCapacity;
    private ID3D11SamplerState* _sampler;
    private ID3D11SamplerState* _materialSampler;
    private ID3D11BlendState* _blend;
    private ID3D11DepthStencilState* _noDepth;
    private ID3D11DepthStencilState* _depthReadOnly;
    private ID3D11RasterizerState* _rasterizer;
    private LabelAtlas? _atlas;
    private Matrix4x4 _viewProjection;
    private Matrix4x4 _view;
    private Vector2 _viewport;
    private Vector3 _eye;
    private bool _drawingIds;

    [StructLayout(LayoutKind.Sequential)]
    private struct Vertex(Vector3 position, Vector3 normal, Vector4 color, Vector2 uv)
    {
        public Vector3 Position = position;
        public Vector3 Normal = normal;
        public Vector4 Color = color;
        public Vector2 Uv = uv;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LabelVertex(Vector3 position, Vector2 uv)
    {
        public Vector3 Position = position;
        public Vector2 Uv = uv;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Frame
    {
        public Matrix4x4 World;
        public Matrix4x4 ViewProjection;
        public Vector3 LightDirection;
        /// <summary>Alfa del fondo oscuro bajo un rótulo (solo Label.hlsl).</summary>
        public float Backdrop;
        public Vector4 Tint;
        public Vector4 BaseColor;
        public Vector4 Material;
        public Vector4 Emission;
        public Vector4 Eye;
        public Vector4 TextureFlags;
        public Matrix4x4 ShadowMatrix;
        public Vector4 Environment;
        public LightVectors LightPositions;
        public LightVectors LightDirections;
        public LightVectors LightColors;
        public IrradianceVectors Sh;
        public Vector4 Ibl;
    }

    // Una vez por proceso: el bytecode no depende del dispositivo.
    private static readonly Lazy<(byte[] Vs, byte[] Ps, byte[] LabelVs, byte[] LabelPs, byte[] IdPs)> Bytecode = new(() =>
    {
        string source = Agx.Shader + "\n" + ShaderCompiler.Load("Lighting.hlsli") + "\n" + ShaderCompiler.Load("Model.hlsl");
        string labelSource = ShaderCompiler.Load("Label.hlsl");
        return (ShaderCompiler.Compile(source, "VsMain", "vs_5_0", "Model.hlsl"), ShaderCompiler.Compile(source, "PsMain", "ps_5_0", "Model.hlsl"),
            ShaderCompiler.Compile(labelSource, "VsMain", "vs_5_0", "Label.hlsl"), ShaderCompiler.Compile(labelSource, "PsMain", "ps_5_0", "Label.hlsl"),
            ShaderCompiler.Compile(source, "PsId", "ps_5_0", "Model.hlsl"));
    });

    /// <summary>Color con el que <see cref="Begin"/> limpia el destino: el lienzo de la paleta.</summary>
    public Vector4 Background { get; set; } = new(0.12f, 0.12f, 0.13f, 1f);

    // Captura de la pasada para contrastar el mismo montaje con un renderizador externo, sin leer búferes GPU.
    internal Action<GpuMesh, Matrix4x4, Vector4>? ObserveDraw { get; set; }

    public event Action<string>? TextureWarning;

    public SceneRenderer(GpuDevice gpu)
    {
        _gpu = gpu;
        try
        {
            CreateShaders();
            CreateStates();
            _constants = CreateBuffer(D3D11_BIND_FLAG.D3D11_BIND_CONSTANT_BUFFER, (uint)sizeof(Frame), null, dynamic: false);
            _atlas = new LabelAtlas(gpu);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public GpuMesh Upload(TriangleMesh mesh)
    {
        var vertices = new Vertex[mesh.Positions.Count];
        for (int i = 0; i < vertices.Length; i++)
        {
            vertices[i] = new Vertex(mesh.Positions[i], mesh.Normals[i], mesh.Colors[i], mesh.TextureCoordinates is { } uv ? uv[i] : new(mesh.Positions[i].X * 100, -mesh.Positions[i].Z * 100));
        }

        var indices = mesh.Indices.ToArray();
        var result = new GpuMesh { Surface = mesh.Surface };
        if (vertices.Length == 0 || indices.Length == 0)
        {
            return result;
        }

        try
        {
            if (mesh.Surface is { } surface)
            {
                (surface with { ColorTexture = null, NormalTexture = null, MetallicRoughnessTexture = null, EmissionTexture = null }).Validate();
                result.ColorTexture = UploadTexture(surface.ColorTexture, result);
                result.NormalTexture = UploadTexture(surface.NormalTexture, result);
                result.MetallicRoughnessTexture = UploadTexture(surface.MetallicRoughnessTexture, result);
                result.EmissionTexture = UploadTexture(surface.EmissionTexture, result);
            }
            fixed (Vertex* v = vertices)
            fixed (uint* i = indices)
            {
                result.Vertices = CreateBuffer(D3D11_BIND_FLAG.D3D11_BIND_VERTEX_BUFFER, (uint)(vertices.Length * sizeof(Vertex)), v, dynamic: false);
                result.Indices = CreateBuffer(D3D11_BIND_FLAG.D3D11_BIND_INDEX_BUFFER, (uint)(indices.Length * sizeof(uint)), i, dynamic: false);
            }

            result.IndexCount = (uint)indices.Length;
            return result;
        }
        catch { result.Dispose(); throw; }
    }

    /// <summary>Limpia el destino y fija cámara y pipeline de mallas; después van los <see cref="Draw"/> y al final <see cref="End"/>.</summary>
    public void Begin(CompositionSwapChain swapChain, OrbitCamera camera) =>
        Begin(swapChain.Target, swapChain.Depth, swapChain.Width, swapChain.Height, camera, Background);

    /// <summary>
    /// Pinta la escena (lo que <paramref name="drawScene"/> dibuje entre <see cref="Begin"/> y <see cref="End"/>) en una textura propia
    /// con fondo transparente y la devuelve como BGRA de 8 bits con alfa premultiplicada (las mallas son opacas; los rótulos se funden).
    /// </summary>
    public byte[] RenderToTexture(int width, int height, OrbitCamera camera, Action drawScene) => Render(width, height, camera, drawScene);

    /// <summary>
    /// El búfer de identificadores (diseno-cad.md §8.5): lo que pinte <paramref name="drawIds"/> con <see cref="DrawIds"/>, sin luz y con
    /// fondo 0, como BGRA de 8 bits: en cada píxel la pieza va en B (bajo) y A (alto) y la cara en R (bajo) y G (alto), las dos desde 1.
    /// </summary>
    /// <remarks>
    /// Se pinta en una textura propia que se reutiliza (con su profundidad y su copia de lectura) mientras no cambie el tamaño, y no se
    /// lee entera: <see cref="ReadIds"/> copia solo el rectángulo que se pide (un píxel al pasar el ratón, la caja al elegir).
    /// </remarks>
    public void RenderIds(int width, int height, OrbitCamera camera, Action drawIds)
    {
        if (_idTexture is null || _idWidth != width || _idHeight != height)
        {
            ReleaseIds();
            var desc = new D3D11_TEXTURE2D_DESC
            {
                Width = (uint)width,
                Height = (uint)height,
                MipLevels = 1,
                ArraySize = 1,
                Format = DXGI_FORMAT.DXGI_FORMAT_B8G8R8A8_UNORM,
                SampleDesc = new DXGI_SAMPLE_DESC(1, 0),
                Usage = D3D11_USAGE.D3D11_USAGE_DEFAULT,
                BindFlags = (uint)D3D11_BIND_FLAG.D3D11_BIND_RENDER_TARGET,
            };
            ID3D11Texture2D* texture;
            GpuDevice.Check(_gpu.Device->CreateTexture2D(&desc, null, &texture), "CreateTexture2D(ids)");
            _idTexture = texture;
            ID3D11RenderTargetView* target;
            GpuDevice.Check(_gpu.Device->CreateRenderTargetView((ID3D11Resource*)texture, null, &target), "CreateRenderTargetView(ids)");
            _idTarget = target;
            _idDepth = _gpu.CreateDepthStencil(width, height);
            desc.Usage = D3D11_USAGE.D3D11_USAGE_STAGING;
            desc.BindFlags = 0;
            desc.CPUAccessFlags = (uint)D3D11_CPU_ACCESS_FLAG.D3D11_CPU_ACCESS_READ;
            ID3D11Texture2D* staging;
            GpuDevice.Check(_gpu.Device->CreateTexture2D(&desc, null, &staging), "CreateTexture2D(ids staging)");
            _idStaging = staging;
            (_idWidth, _idHeight) = (width, height);
        }
        try
        {
            Begin(_idTarget, _idDepth, width, height, camera, Vector4.Zero);
            _drawingIds = true;
            _gpu.Context->PSSetShader(_idPixelShader, null, 0);
            drawIds();
        }
        finally
        {
            _drawingIds = false;
            End();
        }
    }

    /// <summary>El rectángulo [x0, x1) × [y0, y1) del último <see cref="RenderIds"/> (recortado al tamaño), como BGRA fila a fila; vacío si no queda nada.</summary>
    public (byte[] Pixels, int X, int Y, int Width, int Height) ReadIds(int x0, int y0, int x1, int y1)
    {
        if (_idTexture is null) return ([], 0, 0, 0, 0);
        x0 = Math.Clamp(x0, 0, _idWidth);
        x1 = Math.Clamp(x1, 0, _idWidth);
        y0 = Math.Clamp(y0, 0, _idHeight);
        y1 = Math.Clamp(y1, 0, _idHeight);
        int w = x1 - x0, h = y1 - y0;
        if (w <= 0 || h <= 0) return ([], x0, y0, 0, 0);
        var box = new D3D11_BOX { left = (uint)x0, top = (uint)y0, front = 0, right = (uint)x1, bottom = (uint)y1, back = 1 };
        ID3D11DeviceContext* context = _gpu.Context;
        context->CopySubresourceRegion((ID3D11Resource*)_idStaging, 0, 0, 0, 0, (ID3D11Resource*)_idTexture, 0, &box);
        D3D11_MAPPED_SUBRESOURCE mapped;
        GpuDevice.Check(context->Map((ID3D11Resource*)_idStaging, 0, D3D11_MAP.D3D11_MAP_READ, 0, &mapped), "Map(ids)");
        try
        {
            var pixels = new byte[w * h * 4];
            for (int y = 0; y < h; y++) new ReadOnlySpan<byte>((byte*)mapped.pData + y * mapped.RowPitch, w * 4).CopyTo(pixels.AsSpan(y * w * 4));
            return (pixels, x0, y0, w, h);
        }
        finally
        {
            context->Unmap((ID3D11Resource*)_idStaging, 0);
        }
    }

    private ID3D11Texture2D* _idTexture;
    private ID3D11Texture2D* _idStaging;
    private ID3D11RenderTargetView* _idTarget;
    private ID3D11DepthStencilView* _idDepth;
    private int _idWidth, _idHeight;

    private void ReleaseIds()
    {
        GpuDevice.Release(ref _idDepth);
        GpuDevice.Release(ref _idTarget);
        GpuDevice.Release(ref _idStaging);
        GpuDevice.Release(ref _idTexture);
    }

    private byte[] Render(int width, int height, OrbitCamera camera, Action drawScene)
    {
        ID3D11Texture2D* texture = null;
        ID3D11RenderTargetView* target = null;
        ID3D11DepthStencilView* depth = null;
        try
        {
            var desc = new D3D11_TEXTURE2D_DESC
            {
                Width = (uint)width,
                Height = (uint)height,
                MipLevels = 1,
                ArraySize = 1,
                Format = DXGI_FORMAT.DXGI_FORMAT_B8G8R8A8_UNORM,
                SampleDesc = new DXGI_SAMPLE_DESC(1, 0),
                Usage = D3D11_USAGE.D3D11_USAGE_DEFAULT,
                BindFlags = (uint)D3D11_BIND_FLAG.D3D11_BIND_RENDER_TARGET,
            };
            GpuDevice.Check(_gpu.Device->CreateTexture2D(&desc, null, &texture), "CreateTexture2D(render)");
            GpuDevice.Check(_gpu.Device->CreateRenderTargetView((ID3D11Resource*)texture, null, &target), "CreateRenderTargetView(render)");
            depth = _gpu.CreateDepthStencil(width, height);
            Begin(target, depth, width, height, camera, Vector4.Zero);
            drawScene();
            End();
            return _gpu.ReadPixels(texture, width, height);
        }
        finally
        {
            End();
            GpuDevice.Release(ref depth);
            GpuDevice.Release(ref target);
            GpuDevice.Release(ref texture);
        }
    }

    private void Begin(ID3D11RenderTargetView* target, ID3D11DepthStencilView* depth, int width, int height, OrbitCamera camera, Vector4 background)
    {
        ID3D11DeviceContext* context = _gpu.Context;
        context->OMSetRenderTargets(1, &target, depth);
        if (target != null) context->ClearRenderTargetView(target, (float*)&background);
        context->ClearDepthStencilView(depth, (uint)D3D11_CLEAR_FLAG.D3D11_CLEAR_DEPTH, 1f, 0);
        var viewport = new D3D11_VIEWPORT { Width = width, Height = height, MaxDepth = 1f };
        context->RSSetViewports(1, &viewport);
        context->RSSetState(_rasterizer);
        context->OMSetDepthStencilState(null, 0);
        context->OMSetBlendState(null, null, 0xFFFFFFFF);
        _view = camera.View;
        _eye = camera.Position;
        _viewport = new Vector2(width, height);
        _viewProjection = _view * camera.Projection((float)width / height);
        _atlas?.BeginFrame();

        ID3D11Buffer* constants = _constants;
        context->IASetInputLayout(_layout);
        context->IASetPrimitiveTopology(D3D_PRIMITIVE_TOPOLOGY.D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
        context->VSSetShader(_vertexShader, null, 0);
        context->VSSetConstantBuffers(0, 1, &constants);
        context->PSSetShader(_pixelShader, null, 0);
        context->PSSetConstantBuffers(0, 1, &constants);
    }

    public void Draw(GpuMesh mesh, Matrix4x4 world, Vector4 tint)
    {
        if (mesh.IndexCount == 0)
        {
            return;
        }

        ID3D11DeviceContext* context = _gpu.Context;
        if (_final is not null && !_shadowPass) ObserveDraw?.Invoke(mesh, world, tint);
        var frame = new Frame
        {
            World = world,
            ViewProjection = _viewProjection,
            LightDirection = Vector3.Normalize(new Vector3(-0.5f, -1f, -0.7f)),
            Tint = tint,
            BaseColor = mesh.Surface is { } surface ? new(surface.BaseColor[0], surface.BaseColor[1], surface.BaseColor[2], surface.BaseColor[3]) : Vector4.One,
            Material = mesh.Surface is { } material ? new(material.Metallic, material.Roughness, 0, 1) : Vector4.Zero,
            Emission = mesh.Surface is { } emissive ? new(emissive.Emission[0], emissive.Emission[1], emissive.Emission[2], 0) : Vector4.Zero,
            Eye = new(_eye, 0),
            TextureFlags = new(mesh.ColorTexture != null ? 1 : 0, mesh.NormalTexture != null ? 1 : 0, mesh.MetallicRoughnessTexture != null ? 1 : 0, mesh.EmissionTexture != null ? 1 : 0),
        };
        if (!_shadowPass && !_drawingIds)
        {
            context->OMSetBlendState(_final is null && mesh.Surface is not null ? _blend : null, null, 0xFFFFFFFF);
            ID3D11ShaderResourceView** textures = stackalloc ID3D11ShaderResourceView*[4] { mesh.ColorTexture, mesh.NormalTexture, mesh.MetallicRoughnessTexture, mesh.EmissionTexture };
            context->PSSetShaderResources(0, 4, textures);
            ID3D11SamplerState* sampler = _materialSampler; context->PSSetSamplers(3, 1, &sampler);
        }
        BindLighting();
        FillLighting(ref frame);
        if (_final is not null) BindFinalMesh();
        context->UpdateSubresource((ID3D11Resource*)_constants, 0, null, &frame, 0, 0);
        uint stride = (uint)sizeof(Vertex);
        uint offset = 0;
        ID3D11Buffer* vertices = mesh.Vertices;
        context->IASetVertexBuffers(0, 1, &vertices, &stride, &offset);
        context->IASetIndexBuffer(mesh.Indices, DXGI_FORMAT.DXGI_FORMAT_R32_UINT, 0);
        context->DrawIndexed(mesh.IndexCount, 0, 0);
    }

    private ID3D11ShaderResourceView* UploadTexture(byte[]? png, GpuMesh mesh)
    {
        if (png is null) return null;
        (byte[] pixels, int width, int height) decoded;
        try { decoded = Services.Thumbnails.MaterialTexture.DecodeAsync(png).GetAwaiter().GetResult(); }
        catch (Exception ex) when (ex is InvalidDataException or IOException or COMException or ArgumentException)
        {
            string warning = "No se pudo cargar una textura de «" + mesh.Surface!.Name + "»; se dibuja sin ella: " + ex.Message;
            mesh.TextureWarnings.Add(warning);
            System.Diagnostics.Trace.TraceWarning(warning);
            TextureWarning?.Invoke(warning);
            return null;
        }
        var (pixels, width, height) = decoded;
        ID3D11Texture2D* texture = null;
        try
        {
            var desc = new D3D11_TEXTURE2D_DESC { Width = (uint)width, Height = (uint)height, MipLevels = 1, ArraySize = 1,
                Format = DXGI_FORMAT.DXGI_FORMAT_B8G8R8A8_UNORM, SampleDesc = new DXGI_SAMPLE_DESC(1, 0), Usage = D3D11_USAGE.D3D11_USAGE_IMMUTABLE,
                BindFlags = (uint)D3D11_BIND_FLAG.D3D11_BIND_SHADER_RESOURCE };
            fixed (byte* data = pixels)
            {
                var initial = new D3D11_SUBRESOURCE_DATA { pSysMem = data, SysMemPitch = (uint)width * 4 };
                GpuDevice.Check(_gpu.Device->CreateTexture2D(&desc, &initial, &texture), "Textura PBR");
            }
            ID3D11ShaderResourceView* view;
            GpuDevice.Check(_gpu.Device->CreateShaderResourceView((ID3D11Resource*)texture, null, &view), "Vista de textura PBR");
            return view;
        }
        finally { GpuDevice.Release(ref texture); }
    }

    /// <summary>La malla de identificadores de una pieza (el color de sus vértices lleva la cara) con <paramref name="item"/> (desde 1) en el tinte.</summary>
    public void DrawIds(GpuMesh mesh, Matrix4x4 world, int item) =>
        Draw(mesh, world, new Vector4(0, 0, (item & 0xFF) / 255f, ((item >> 8) & 0xFF) / 255f));

    /// <summary>Encima de lo ya pintado a la misma profundidad: el resaltado de la cara bajo el ratón.</summary>
    public void DrawOver(GpuMesh mesh, Matrix4x4 world, Vector4 tint)
    {
        _gpu.Context->OMSetDepthStencilState(_depthLessEqual, 0);
        Draw(mesh, world, tint);
        _gpu.Context->OMSetDepthStencilState(null, 0);
    }

    /// <summary>Rótulos planos sobre la superficie de la protoboard (x a la derecha y −z arriba, como la vista cenital), sin fondo y tapados por lo que haya encima.</summary>
    public void DrawBoardLabels(IReadOnlyList<(string Text, Vector3 Position)> labels, float width, Vector4 color) =>
        DrawLabels(labels, width, LabelStyle.Board, Vector3.UnitX, -Vector3.UnitZ, color, backdrop: 0, occluded: true, lift: 0);

    // Ejes de la pantalla en el mundo: columnas de la parte 3x3 de la matriz de vista.
    private Vector3 ScreenRight => new(_view.M11, _view.M21, _view.M31);

    private Vector3 ScreenUp => new(_view.M12, _view.M22, _view.M32);

    /// <summary>Cuántos rótulos de referencia llegaron, se proyectaron y se colocaron en el último <see cref="DrawOverlays"/> (para la autoprueba).</summary>
    public string OverlayStats => _overlay is not ({ } labels, { } candidates, { } laid) ? "" :
        $"{labels.Count(l => l.Reference)} rótulos de referencia, {candidates.Count(c => labels[c.Id].Reference)} en pantalla, {laid.Count(p => labels[p.Id].Reference)} colocados de {candidates.Count} candidatos en {_viewport.X:0}x{_viewport.Y:0}; "
        + string.Join(", ", candidates.Where(c => labels[c.Id].Reference).Select(c => $"{labels[c.Id].Text} en ({c.Center.X:0},{c.Center.Y:0}) de {c.Size.X:0}x{c.Size.Y:0}"))
        + "; colocados: " + string.Join(", ", laid.Select(p => $"{labels[p.Id].Text}/{labels[p.Id].Priority} ({p.Bounds.Left:0},{p.Bounds.Top:0} {p.Bounds.Width:0}x{p.Bounds.Height:0})"));

    private (IReadOnlyList<OverlayLabel>? Labels, List<LabelCandidate>? Candidates, IReadOnlyList<PlacedLabel>? Laid) _overlay;

    /// <summary>Rótulos visibles por prioridad, sin rectángulos superpuestos en pantalla; intenta niveles hacia fuera del cuerpo antes de ocultarlos.</summary>
    public int DrawOverlays(IReadOnlyList<OverlayLabel> labels)
    {
        if (_shadowPass) return 0;
        if (_atlas is null) return 0;
        var candidates = new List<LabelCandidate>();
        var centers = new Dictionary<int, (Vector3 World, Vector2 Screen, float Scale)>();
        for (int i = 0; i < labels.Count; i++)
        {
            var label = labels[i];
            float height = label.Width * LabelAtlas.CellHeight / LabelAtlas.CellWidth;
            var center = label.Position + ScreenUp * (label.Icon ? 0 : height * 0.8f);
            var clip = Vector4.Transform(new Vector4(center, 1), _viewProjection);
            if (clip.W <= 0 || clip.Z < 0 || clip.Z > clip.W) continue;
            var screen = Project(center);
            float pixelHeight = Vector2.Distance(screen, Project(center + ScreenUp * height));
            if (pixelHeight < 1) continue;
            float scale = pixelHeight / height;
            float width = label.Width * _atlas.Measure(label.Text, label.Icon ? LabelStyle.Icon : LabelStyle.Text) / LabelAtlas.CellWidth;
            var outward = label.Outward == Vector3.Zero ? Vector2.Zero : Project(center + label.Outward * 0.003f) - screen;
            if (label.Outward != Vector3.Zero && outward.LengthSquared() < 1e-6f) outward = -Vector2.UnitY;
            candidates.Add(new(i, screen, new Vector2(width * scale, pixelHeight), (int)label.Priority, outward, label.Spacing * scale));
            centers[i] = (center, screen, scale);
        }

        var laid = LabelLayout.Place(candidates, _viewport);
        var placed = laid.Where(p => _atlas.Cell(labels[p.Id].Text, labels[p.Id].Icon ? LabelStyle.Icon : LabelStyle.Text) is not null).ToList();
        _overlay = (labels, candidates, laid);
        int references = 0;
        foreach (var group in placed.GroupBy(p => (labels[p.Id].Width, labels[p.Id].Icon, labels[p.Id].Color, labels[p.Id].Reference)))
        {
            var positions = group.Select(p =>
            {
                var (world, screen, scale) = centers[p.Id];
                var delta = (p.Bounds.Center - screen) / scale;
                return (labels[p.Id].Text, world + ScreenRight * delta.X - ScreenUp * delta.Y);
            }).ToList();
            var (width, icon, color, reference) = group.Key;
            int painted = DrawLabels(positions, width, icon ? LabelStyle.Icon : LabelStyle.Text, ScreenRight, ScreenUp, color ?? Vector4.One, icon ? 0 : 0.55f, occluded: false, lift: 0);
            if (reference) references += painted;
        }
        return references;
    }

    private Vector2 Project(Vector3 position)
    {
        var clip = Vector4.Transform(new Vector4(position, 1), _viewProjection);
        return new Vector2((clip.X / clip.W + 1) * _viewport.X / 2, (1 - clip.Y / clip.W) * _viewport.Y / 2);
    }

    private int DrawLabels(IReadOnlyList<(string Text, Vector3 Position)> labels, float width, LabelStyle style, Vector3 right, Vector3 up, Vector4 tint, float backdrop, bool occluded, float lift)
    {
        if (_shadowPass) return 0;
        if (labels.Count == 0 || _atlas is null)
        {
            return 0;
        }

        float height = width * LabelAtlas.CellHeight / LabelAtlas.CellWidth;
        var vertices = new LabelVertex[labels.Count * 6];
        int count = 0;
        for (int i = 0; i < labels.Count; i++)
        {
            (string text, Vector3 p) = labels[i];
            if (_atlas.Cell(text, style) is not { } cell) continue;
            (float u0, float v0, float u1, float v1, float pixels) = cell;
            float textWidth = width * pixels / LabelAtlas.CellWidth;
            Vector3 center = p + up * (height * lift);
            Vector3 a = center - right * (textWidth / 2) - up * (height / 2);
            Vector3 b = center + right * (textWidth / 2) - up * (height / 2);
            Vector3 c = center + right * (textWidth / 2) + up * (height / 2);
            Vector3 d = center - right * (textWidth / 2) + up * (height / 2);
            vertices[count++] = new LabelVertex(a, new Vector2(u0, v1));
            vertices[count++] = new LabelVertex(d, new Vector2(u0, v0));
            vertices[count++] = new LabelVertex(c, new Vector2(u1, v0));
            vertices[count++] = new LabelVertex(a, new Vector2(u0, v1));
            vertices[count++] = new LabelVertex(c, new Vector2(u1, v0));
            vertices[count++] = new LabelVertex(b, new Vector2(u1, v1));
        }
        if (count == 0) return 0;
        DrawQuads(vertices, count, _atlas.View, tint, backdrop, occluded ? _depthReadOnly : _noDepth);
        return count / 6;
    }

    private readonly Dictionary<string, (nint Texture, nint View, int Width, int Height)> _images = [];

    /// <summary>
    /// Una imagen RGBA opaca (la pantalla de un LCD o de un OLED) en el cuadrilátero que dan sus cuatro esquinas, de arriba a la
    /// izquierda en el sentido de las agujas; la tapa lo que tenga delante. La textura de cada <paramref name="key"/> se reutiliza.
    /// </summary>
    public void DrawImage(string key, int width, int height, byte[] rgba, Vector3 topLeft, Vector3 topRight, Vector3 bottomRight, Vector3 bottomLeft)
    {
        if (_shadowPass) return;
        ArgumentNullException.ThrowIfNull(rgba);
        if (rgba.Length < width * height * 4) return;
        if (!_images.TryGetValue(key, out var image) || image.Width != width || image.Height != height)
        {
            ReleaseImage(key);
            var desc = new D3D11_TEXTURE2D_DESC
            {
                Width = (uint)width,
                Height = (uint)height,
                MipLevels = 1,
                ArraySize = 1,
                Format = DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM,
                SampleDesc = new DXGI_SAMPLE_DESC(1, 0),
                Usage = D3D11_USAGE.D3D11_USAGE_DEFAULT,
                BindFlags = (uint)D3D11_BIND_FLAG.D3D11_BIND_SHADER_RESOURCE,
            };
            ID3D11Texture2D* texture;
            GpuDevice.Check(_gpu.Device->CreateTexture2D(&desc, null, &texture), "CreateTexture2D(pantalla)");
            ID3D11ShaderResourceView* view;
            GpuDevice.Check(_gpu.Device->CreateShaderResourceView((ID3D11Resource*)texture, null, &view), "CreateShaderResourceView(pantalla)");
            image = ((nint)texture, (nint)view, width, height);
            _images[key] = image;
        }

        fixed (byte* pixels = rgba)
        {
            _gpu.Context->UpdateSubresource((ID3D11Resource*)image.Texture, 0, null, pixels, (uint)(width * 4), 0);
        }

        LabelVertex[] quad =
        [
            new(topLeft, Vector2.Zero), new(topRight, Vector2.UnitX), new(bottomRight, Vector2.One),
            new(topLeft, Vector2.Zero), new(bottomRight, Vector2.One), new(bottomLeft, Vector2.UnitY),
        ];
        DrawQuads(quad, 6, (ID3D11ShaderResourceView*)image.View, Vector4.One, 0, _depthReadOnly);
    }

    private void ReleaseImage(string key)
    {
        if (!_images.Remove(key, out var image)) return;
        var view = (ID3D11ShaderResourceView*)image.View;
        var texture = (ID3D11Texture2D*)image.Texture;
        GpuDevice.Release(ref view);
        GpuDevice.Release(ref texture);
    }

    /// <summary>Cuadriláteros texturizados con el pipeline de los rótulos (alfa premultiplicada).</summary>
    private void DrawQuads(LabelVertex[] vertices, int count, ID3D11ShaderResourceView* view, Vector4 tint, float backdrop, ID3D11DepthStencilState* depth)
    {
        if (_shadowPass) return;
        ID3D11DeviceContext* context = _gpu.Context;
        uint bytes = (uint)(count * sizeof(LabelVertex));
        if (bytes > _labelCapacity)
        {
            GpuDevice.Release(ref _labelVertices);
            _labelVertices = CreateBuffer(D3D11_BIND_FLAG.D3D11_BIND_VERTEX_BUFFER, bytes, null, dynamic: true);
            _labelCapacity = bytes;
        }

        D3D11_MAPPED_SUBRESOURCE mapped;
        GpuDevice.Check(context->Map((ID3D11Resource*)_labelVertices, 0, D3D11_MAP.D3D11_MAP_WRITE_DISCARD, 0, &mapped), "Map(labels)");
        fixed (LabelVertex* v = vertices)
        {
            Buffer.MemoryCopy(v, mapped.pData, _labelCapacity, bytes);
        }

        context->Unmap((ID3D11Resource*)_labelVertices, 0);

        var frame = new Frame { World = Matrix4x4.Identity, ViewProjection = _viewProjection, Tint = tint, Backdrop = backdrop };
        context->UpdateSubresource((ID3D11Resource*)_constants, 0, null, &frame, 0, 0);
        uint stride = (uint)sizeof(LabelVertex);
        uint offset = 0;
        ID3D11Buffer* buffer = _labelVertices;
        ID3D11SamplerState* sampler = _sampler;
        context->IASetInputLayout(_labelLayout);
        context->IASetVertexBuffers(0, 1, &buffer, &stride, &offset);
        context->VSSetShader(_labelVertexShader, null, 0);
        context->PSSetShader(_labelPixelShader, null, 0);
        context->PSSetShaderResources(0, 1, &view);
        context->PSSetSamplers(0, 1, &sampler);
        context->OMSetBlendState(_blend, null, 0xFFFFFFFF);
        context->OMSetDepthStencilState(depth, 0);
        context->Draw((uint)count, 0);
        ID3D11ShaderResourceView* none = null;
        context->PSSetShaderResources(0, 1, &none);
    }

    public void End() => _gpu.Context->OMSetRenderTargets(0, null, null);

    public void Dispose()
    {
        foreach (string key in _images.Keys.ToList()) ReleaseImage(key);
        ReleaseIds();
        GpuDevice.Release(ref _shadowMap);
        GpuDevice.Release(ref _shadowDepth);
        GpuDevice.Release(ref _shadowSampler);
        GpuDevice.Release(ref _environment);
        GpuDevice.Release(ref _brdf);
        GpuDevice.Release(ref _environmentSampler);
        GpuDevice.Release(ref _brdfSampler);
        GpuDevice.Release(ref _agxLut);
        _atlas?.Dispose();
        _atlas = null;
        GpuDevice.Release(ref _rasterizer);
        GpuDevice.Release(ref _depthReadOnly);
        GpuDevice.Release(ref _noDepth);
        GpuDevice.Release(ref _blend);
        GpuDevice.Release(ref _sampler);
        GpuDevice.Release(ref _materialSampler);
        GpuDevice.Release(ref _labelVertices);
        GpuDevice.Release(ref _labelLayout);
        GpuDevice.Release(ref _labelPixelShader);
        GpuDevice.Release(ref _labelVertexShader);
        GpuDevice.Release(ref _layout);
        GpuDevice.Release(ref _pixelShader);
        GpuDevice.Release(ref _idPixelShader);
        GpuDevice.Release(ref _depthLessEqual);
        GpuDevice.Release(ref _vertexShader);
        GpuDevice.Release(ref _constants);
    }

    private void CreateStates()
    {
        // glTF trae las caras en sentido antihorario y hay piezas de una sola cara: no se descarta ninguna.
        var rasterizer = new D3D11_RASTERIZER_DESC { FillMode = D3D11_FILL_MODE.D3D11_FILL_SOLID, CullMode = D3D11_CULL_MODE.D3D11_CULL_NONE, DepthClipEnable = true };
        ID3D11RasterizerState* rasterizerState;
        GpuDevice.Check(_gpu.Device->CreateRasterizerState(&rasterizer, &rasterizerState), "CreateRasterizerState");
        _rasterizer = rasterizerState;

        var sampler = new D3D11_SAMPLER_DESC
        {
            Filter = D3D11_FILTER.D3D11_FILTER_MIN_MAG_MIP_LINEAR,
            AddressU = D3D11_TEXTURE_ADDRESS_MODE.D3D11_TEXTURE_ADDRESS_CLAMP,
            AddressV = D3D11_TEXTURE_ADDRESS_MODE.D3D11_TEXTURE_ADDRESS_CLAMP,
            AddressW = D3D11_TEXTURE_ADDRESS_MODE.D3D11_TEXTURE_ADDRESS_CLAMP,
            MaxLOD = float.MaxValue,
        };
        ID3D11SamplerState* samplerState;
        GpuDevice.Check(_gpu.Device->CreateSamplerState(&sampler, &samplerState), "CreateSamplerState");
        _sampler = samplerState;
        sampler.AddressU = sampler.AddressV = D3D11_TEXTURE_ADDRESS_MODE.D3D11_TEXTURE_ADDRESS_WRAP;
        GpuDevice.Check(_gpu.Device->CreateSamplerState(&sampler, &samplerState), "Muestreo de materiales");
        _materialSampler = samplerState;

        // El atlas lleva alfa premultiplicada (Direct2D).
        var blend = new D3D11_BLEND_DESC();
        blend.RenderTarget[0] = new D3D11_RENDER_TARGET_BLEND_DESC
        {
            BlendEnable = true,
            SrcBlend = D3D11_BLEND.D3D11_BLEND_ONE,
            DestBlend = D3D11_BLEND.D3D11_BLEND_INV_SRC_ALPHA,
            BlendOp = D3D11_BLEND_OP.D3D11_BLEND_OP_ADD,
            SrcBlendAlpha = D3D11_BLEND.D3D11_BLEND_ONE,
            DestBlendAlpha = D3D11_BLEND.D3D11_BLEND_INV_SRC_ALPHA,
            BlendOpAlpha = D3D11_BLEND_OP.D3D11_BLEND_OP_ADD,
            RenderTargetWriteMask = (byte)D3D11_COLOR_WRITE_ENABLE.D3D11_COLOR_WRITE_ENABLE_ALL,
        };
        ID3D11BlendState* blendState;
        GpuDevice.Check(_gpu.Device->CreateBlendState(&blend, &blendState), "CreateBlendState");
        _blend = blendState;

        var depth = new D3D11_DEPTH_STENCIL_DESC { DepthEnable = false, DepthWriteMask = D3D11_DEPTH_WRITE_MASK.D3D11_DEPTH_WRITE_MASK_ZERO, DepthFunc = D3D11_COMPARISON_FUNC.D3D11_COMPARISON_ALWAYS };
        ID3D11DepthStencilState* depthState;
        GpuDevice.Check(_gpu.Device->CreateDepthStencilState(&depth, &depthState), "CreateDepthStencilState");
        _noDepth = depthState;

        // Rótulos planos: las piezas los tapan, pero ellos no escriben profundidad (los que se solapan no se recortan entre sí).
        var readOnly = new D3D11_DEPTH_STENCIL_DESC { DepthEnable = true, DepthWriteMask = D3D11_DEPTH_WRITE_MASK.D3D11_DEPTH_WRITE_MASK_ZERO, DepthFunc = D3D11_COMPARISON_FUNC.D3D11_COMPARISON_LESS };
        ID3D11DepthStencilState* readOnlyState;
        GpuDevice.Check(_gpu.Device->CreateDepthStencilState(&readOnly, &readOnlyState), "CreateDepthStencilState(readOnly)");
        _depthReadOnly = readOnlyState;

        var lessEqual = new D3D11_DEPTH_STENCIL_DESC { DepthEnable = true, DepthWriteMask = D3D11_DEPTH_WRITE_MASK.D3D11_DEPTH_WRITE_MASK_ZERO, DepthFunc = D3D11_COMPARISON_FUNC.D3D11_COMPARISON_LESS_EQUAL };
        ID3D11DepthStencilState* lessEqualState;
        GpuDevice.Check(_gpu.Device->CreateDepthStencilState(&lessEqual, &lessEqualState), "CreateDepthStencilState(lessEqual)");
        _depthLessEqual = lessEqualState;
    }

    /// <summary>Compila los shaders si aún no lo están; StartupWarmup lo adelanta en otro hilo mientras carga la ventana.</summary>
    public static void CompileShaders() => _ = Bytecode.Value;

    private void CreateShaders()
    {
        (byte[] vs, byte[] ps, byte[] lvs, byte[] lps, byte[] ids) = Bytecode.Value;
        fixed (byte* v = vs, p = ps, lv = lvs, lp = lps, id = ids)
        {
            ID3D11PixelShader* idPixelShader;
            GpuDevice.Check(_gpu.Device->CreatePixelShader(id, (nuint)ids.Length, null, &idPixelShader), "CreatePixelShader(Id)");
            _idPixelShader = idPixelShader;
            ID3D11VertexShader* vertexShader;
            GpuDevice.Check(_gpu.Device->CreateVertexShader(v, (nuint)vs.Length, null, &vertexShader), "CreateVertexShader");
            _vertexShader = vertexShader;
            ID3D11PixelShader* pixelShader;
            GpuDevice.Check(_gpu.Device->CreatePixelShader(p, (nuint)ps.Length, null, &pixelShader), "CreatePixelShader");
            _pixelShader = pixelShader;
            ID3D11VertexShader* labelVertexShader;
            GpuDevice.Check(_gpu.Device->CreateVertexShader(lv, (nuint)lvs.Length, null, &labelVertexShader), "CreateVertexShader(Label)");
            _labelVertexShader = labelVertexShader;
            ID3D11PixelShader* labelPixelShader;
            GpuDevice.Check(_gpu.Device->CreatePixelShader(lp, (nuint)lps.Length, null, &labelPixelShader), "CreatePixelShader(Label)");
            _labelPixelShader = labelPixelShader;

            fixed (byte* position = "POSITION\0"u8, normal = "NORMAL\0"u8, color = "COLOR\0"u8, texcoord = "TEXCOORD\0"u8)
            {
                D3D11_INPUT_ELEMENT_DESC* elements = stackalloc D3D11_INPUT_ELEMENT_DESC[]
                {
                    new() { SemanticName = (sbyte*)position, Format = DXGI_FORMAT.DXGI_FORMAT_R32G32B32_FLOAT, AlignedByteOffset = 0, InputSlotClass = D3D11_INPUT_CLASSIFICATION.D3D11_INPUT_PER_VERTEX_DATA },
                    new() { SemanticName = (sbyte*)normal, Format = DXGI_FORMAT.DXGI_FORMAT_R32G32B32_FLOAT, AlignedByteOffset = 12, InputSlotClass = D3D11_INPUT_CLASSIFICATION.D3D11_INPUT_PER_VERTEX_DATA },
                    new() { SemanticName = (sbyte*)color, Format = DXGI_FORMAT.DXGI_FORMAT_R32G32B32A32_FLOAT, AlignedByteOffset = 24, InputSlotClass = D3D11_INPUT_CLASSIFICATION.D3D11_INPUT_PER_VERTEX_DATA },
                    new() { SemanticName = (sbyte*)texcoord, Format = DXGI_FORMAT.DXGI_FORMAT_R32G32_FLOAT, AlignedByteOffset = 40, InputSlotClass = D3D11_INPUT_CLASSIFICATION.D3D11_INPUT_PER_VERTEX_DATA },
                };
                ID3D11InputLayout* layout;
                GpuDevice.Check(_gpu.Device->CreateInputLayout(elements, 4, v, (nuint)vs.Length, &layout), "CreateInputLayout");
                _layout = layout;

                D3D11_INPUT_ELEMENT_DESC* labelElements = stackalloc D3D11_INPUT_ELEMENT_DESC[]
                {
                    new() { SemanticName = (sbyte*)position, Format = DXGI_FORMAT.DXGI_FORMAT_R32G32B32_FLOAT, AlignedByteOffset = 0, InputSlotClass = D3D11_INPUT_CLASSIFICATION.D3D11_INPUT_PER_VERTEX_DATA },
                    new() { SemanticName = (sbyte*)texcoord, Format = DXGI_FORMAT.DXGI_FORMAT_R32G32_FLOAT, AlignedByteOffset = 12, InputSlotClass = D3D11_INPUT_CLASSIFICATION.D3D11_INPUT_PER_VERTEX_DATA },
                };
                ID3D11InputLayout* labelLayout;
                GpuDevice.Check(_gpu.Device->CreateInputLayout(labelElements, 2, lv, (nuint)lvs.Length, &labelLayout), "CreateInputLayout(Label)");
                _labelLayout = labelLayout;
            }
        }
    }

    private ID3D11Buffer* CreateBuffer(D3D11_BIND_FLAG bind, uint size, void* data, bool dynamic)
    {
        var desc = new D3D11_BUFFER_DESC
        {
            ByteWidth = size,
            Usage = dynamic ? D3D11_USAGE.D3D11_USAGE_DYNAMIC : D3D11_USAGE.D3D11_USAGE_DEFAULT,
            BindFlags = (uint)bind,
            CPUAccessFlags = dynamic ? (uint)D3D11_CPU_ACCESS_FLAG.D3D11_CPU_ACCESS_WRITE : 0,
        };
        var initial = new D3D11_SUBRESOURCE_DATA { pSysMem = data };
        ID3D11Buffer* buffer;
        GpuDevice.Check(_gpu.Device->CreateBuffer(&desc, data == null ? null : &initial, &buffer), "CreateBuffer");
        return buffer;
    }
}
