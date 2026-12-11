// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Buffers.Binary;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Unicomp.Core.Geometry;

/// <summary>Lector GLB mínimo: nodos, mallas (POSITION/NORMAL/TEXCOORD_0/índices), materiales PBR y <c>extras</c>.</summary>
public static class GlbReader
{
    private const uint MagicGltf = 0x46546C67;
    private const uint ChunkJson = 0x4E4F534A;
    private const uint ChunkBin = 0x004E4942;

    public static GlbModel Read(string path) => Read(ReadBytes(path));

    internal static byte[] ReadBytes(string path)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length > Array.MaxLength) throw new InvalidDataException("El GLB es demasiado grande para leerlo en memoria.");
        var bytes = new byte[(int)stream.Length];
        stream.ReadExactly(bytes);
        return bytes;
    }

    /// <summary>Lee un GLB; cualquier archivo mal formado sale como <see cref="InvalidDataException"/>, nunca un fallo de puntero o de rango.</summary>
    public static GlbModel Read(ReadOnlyMemory<byte> glb)
    {
        try { return Parse(glb); }
        catch (Exception ex) when (ex is not InvalidDataException)
        {
            throw new InvalidDataException("El GLB está mal formado: " + ex.Message, ex);
        }
    }

    private static GlbModel Parse(ReadOnlyMemory<byte> glb)
    {
        var data = glb.Span;
        if (data.Length < 20 || BinaryPrimitives.ReadUInt32LittleEndian(data) != MagicGltf)
            throw new InvalidDataException("No es un archivo GLB.");
        if (BinaryPrimitives.ReadUInt32LittleEndian(data[4..]) != 2)
            throw new InvalidDataException("Solo se admite GLB versión 2.");
        if (BinaryPrimitives.ReadUInt32LittleEndian(data[8..]) != data.Length)
            throw new InvalidDataException("La longitud del GLB no coincide con el archivo.");

        int offset = 12;
        GltfJson? json = null;
        ReadOnlyMemory<byte> bin = default;
        while (offset + 8 <= data.Length)
        {
            int length = (int)BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]);
            uint type = BinaryPrimitives.ReadUInt32LittleEndian(data[(offset + 4)..]);
            if (length < 0 || length > data.Length - offset - 8)
                throw new InvalidDataException("Un chunk del GLB se sale del archivo.");
            var chunk = glb.Slice(offset + 8, length);
            if (type == ChunkJson) json = JsonSerializer.Deserialize(chunk.Span, GltfJsonContext.Default.GltfJson);
            else if (type == ChunkBin) bin = chunk;
            offset += 8 + length;
        }
        if (json is null || offset != data.Length) throw new InvalidDataException("El GLB no trae un chunk JSON completo.");

        long elements = 0;
        foreach (var mesh in json.Meshes ?? [])
            foreach (var primitive in mesh.Primitives)
            {
                if (primitive.Mode != 4) throw new InvalidDataException("Solo se admiten triángulos en el GLB.");
                foreach (int index in primitive.Attributes.Values.Concat(primitive.Indices is { } i ? [i] : []))
                {
                    int count = AccessorAt(json, index).Count;
                    elements += (long)count * 4;
                    if (count < 0 || elements > 24_000_000) throw new InvalidDataException("Las mallas del GLB son demasiado grandes.");
                }
            }

        int materialCount = json.Materials?.Count ?? 0;
        var meshes = (json.Meshes ?? []).Select(m => new GlbMesh(m.Name ?? "",
            m.Primitives.Select(p => new GlbPrimitive(
                Vector3s(json, bin, p.Attributes.GetValueOrDefault("POSITION", -1)),
                Vector3s(json, bin, p.Attributes.GetValueOrDefault("NORMAL", -1)),
                Floats(json, bin, p.Attributes.GetValueOrDefault("TEXCOORD_0", -1), 2),
                Indices(json, bin, p.Indices ?? -1),
                p.Material is { } mi && (mi < 0 || mi >= materialCount)
                    ? throw new InvalidDataException($"Una primitiva apunta al material {mi} de {materialCount}.")
                    : p.Material ?? -1)).ToArray())).ToArray();

        var usedMaterials = meshes.SelectMany(m => m.Primitives).Select(p => p.Material).ToHashSet();
        var materials = (json.Materials ?? []).Select((m, materialIndex) => new GlbMaterial(m.Name ?? "",
            m.PbrMetallicRoughness?.BaseColorFactor ?? [1f, 1f, 1f, 1f],
            m.PbrMetallicRoughness?.MetallicFactor ?? 1f,
            m.PbrMetallicRoughness?.RoughnessFactor ?? 1f,
            m.PbrMetallicRoughness?.BaseColorTexture?.Index ?? -1,
            m.Extras)
        {
            Surface = new Meshes.PbrSurface
            {
                Name = m.Name ?? "Material", BaseColor = m.PbrMetallicRoughness?.BaseColorFactor ?? [1, 1, 1, 1],
                Metallic = m.PbrMetallicRoughness?.MetallicFactor ?? 1, Roughness = m.PbrMetallicRoughness?.RoughnessFactor ?? 1,
                Emission = m.EmissiveFactor ?? [0, 0, 0], ColorTexture = Image(m.PbrMetallicRoughness?.BaseColorTexture, materialIndex),
                NormalTexture = Image(m.NormalTexture, materialIndex), MetallicRoughnessTexture = Image(m.PbrMetallicRoughness?.MetallicRoughnessTexture, materialIndex), EmissionTexture = Image(m.EmissiveTexture, materialIndex),
            },
        }).ToArray();

        byte[]? Image(GltfTextureInfo? info, int materialIndex)
        {
            if (info is null || !usedMaterials.Contains(materialIndex)) return null;
            if (json.Textures is null || json.Images is null) throw new InvalidDataException("Textura fuera del GLB.");
            if (info.Index < 0 || info.Index >= json.Textures.Count) throw new InvalidDataException("Textura fuera del GLB.");
            int image = json.Textures[info.Index].Source;
            if (image < 0 || image >= json.Images.Count) throw new InvalidDataException("Imagen fuera del GLB.");
            var source = json.Images[image];
            if (source.MimeType != "image/png" || source.BufferView is not { } index) return null;
            if (json.BufferViews is null || index < 0 || index >= json.BufferViews.Count) throw new InvalidDataException("Vista de imagen inválida.");
            var view = json.BufferViews[index];
            if (view.Buffer != 0 || view.ByteLength > 8 << 20) return null;
            if (view.ByteOffset < 0 || view.ByteLength < 0 || view.ByteOffset > bin.Length - view.ByteLength)
                throw new InvalidDataException("Imagen fuera del buffer GLB.");
            var png = bin.Span.Slice(view.ByteOffset, view.ByteLength);
            if (png.Length < 24 || !png[..8].SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })
                || !png.Slice(12, 4).SequenceEqual("IHDR"u8)
                || BinaryPrimitives.ReadUInt32BigEndian(png[16..]) is 0 or > 4096
                || BinaryPrimitives.ReadUInt32BigEndian(png[20..]) is 0 or > 4096) return null;
            return png.ToArray();
        }

        var nodes = (json.Nodes ?? []).Select(n =>
        {
            CheckVector(n.Translation, 3); CheckVector(n.Scale, 3); CheckVector(n.Rotation, 4); CheckVector(n.Matrix, 16);
            if (n.Extras is { ValueKind: not (JsonValueKind.Object or JsonValueKind.Null) })
                throw new InvalidDataException("Los datos adicionales del nodo GLB deben ser un objeto.");
            // shortcut: de `matrix` solo se toma la traslación; Blender exporta TRS, no matrices.
            var t = n.Matrix is { Length: 16 } m ? new Vector3(m[12], m[13], m[14])
                : n.Translation is { Length: 3 } tr ? new Vector3(tr[0], tr[1], tr[2]) : default;
            var s = n.Scale is { Length: 3 } sc ? new Vector3(sc[0], sc[1], sc[2]) : new Vector3(1f, 1f, 1f);
            if (n.Mesh is { } mi && (mi < 0 || mi >= meshes.Length))
                throw new InvalidDataException($"El nodo «{n.Name}» apunta a la malla {mi} de {meshes.Length}.");
            return new GlbNode(n.Name ?? "", n.Mesh ?? -1, n.Children ?? [], t, n.Rotation ?? [0f, 0f, 0f, 1f], s, n.Extras);
        }).ToArray();

        int sceneIndex = json.Scene ?? 0;
        var roots = json.Scenes is { Count: > 0 } scenes
            ? sceneIndex >= 0 && sceneIndex < scenes.Count ? scenes[sceneIndex].Nodes ?? []
                : throw new InvalidDataException($"El GLB apunta a la escena {sceneIndex} de {scenes.Count}.")
            : [];
        foreach (var n in roots.Concat(nodes.SelectMany(x => x.Children)))
            if (n < 0 || n >= nodes.Length) throw new InvalidDataException($"El GLB apunta al nodo {n} de {nodes.Length}.");
        ValidateTree(nodes, roots);
        foreach (var material in materials)
        {
            CheckVector(material.BaseColor, 4);
            if (!float.IsFinite(material.Metallic) || !float.IsFinite(material.Roughness))
                throw new InvalidDataException("El material GLB contiene valores no finitos.");
        }
        long vertices = 0, indices = 0;
        foreach (var mesh in meshes)
            foreach (var p in mesh.Primitives)
            {
                if (p.Positions.IsEmpty || !p.Normals.IsEmpty && p.Normals.Length != p.Positions.Length
                    || !p.TexCoords.IsEmpty && p.TexCoords.Length != p.Positions.Length * 2
                    || (p.Indices.IsEmpty ? p.Positions.Length : p.Indices.Length) % 3 != 0)
                    throw new InvalidDataException("La malla GLB no contiene triángulos completos.");
                foreach (uint i in p.Indices.Span)
                    if (i >= p.Positions.Length) throw new InvalidDataException("Un índice del GLB queda fuera de la malla.");
            }
        foreach (var node in nodes.Where(n => n.Mesh >= 0))
            foreach (var p in meshes[node.Mesh].Primitives)
            {
                vertices += p.Positions.Length;
                indices += p.Indices.IsEmpty ? p.Positions.Length : p.Indices.Length;
                if (vertices > 2_000_000 || indices > 6_000_000)
                    throw new InvalidDataException("La geometría expandida del GLB es demasiado grande.");
            }
        return new GlbModel(nodes, meshes, materials, roots);
    }

    private static void CheckVector(IReadOnlyList<float>? values, int count)
    {
        if (values is not null && (values.Count != count || values.Any(v => !float.IsFinite(v))))
            throw new InvalidDataException("Un vector del GLB tiene dimensiones o valores no válidos.");
    }

    private static void ValidateTree(GlbNode[] nodes, List<int> roots)
    {
        if (nodes.Length > 100_000) throw new InvalidDataException("El GLB contiene demasiados nodos.");
        var parents = new int[nodes.Length];
        foreach (var node in nodes)
            foreach (int child in node.Children)
                if (++parents[child] > 1) throw new InvalidDataException("Un nodo GLB tiene varios padres o está repetido.");
        if (roots.Distinct().Count() != roots.Count || roots.Any(r => parents[r] != 0))
            throw new InvalidDataException("Las raíces de la escena GLB están repetidas o tienen padre.");
        var queue = new Queue<(int Node, int Depth)>();
        for (int i = 0; i < nodes.Length; i++) if (parents[i] == 0) queue.Enqueue((i, 1));
        int visited = 0;
        while (queue.TryDequeue(out var next))
        {
            if (next.Depth > 128) throw new InvalidDataException("La jerarquía GLB supera 128 niveles.");
            visited++;
            foreach (int child in nodes[next.Node].Children) queue.Enqueue((child, next.Depth + 1));
        }
        if (visited != nodes.Length) throw new InvalidDataException("La jerarquía GLB contiene un ciclo.");
    }

    private static GltfAccessor AccessorAt(GltfJson json, int index)
    {
        if (json.Accessors is not { } accessors || index < 0 || index >= accessors.Count)
            throw new InvalidDataException($"El GLB no trae el accessor {index}.");
        return accessors[index];
    }

    private static ReadOnlyMemory<byte> AccessorBytes(GltfJson json, ReadOnlyMemory<byte> bin, int index, out GltfAccessor accessor, out int stride, int elementSize)
    {
        accessor = AccessorAt(json, index);
        if (json.BufferViews is not { } views || accessor.BufferView < 0 || accessor.BufferView >= views.Count)
            throw new InvalidDataException($"El accessor {index} apunta a un bufferView que no existe.");
        var view = views[accessor.BufferView];
        if (view.Buffer != 0) throw new InvalidDataException("Solo se admite un único buffer BIN.");
        stride = view.ByteStride ?? elementSize;
        long start = (long)view.ByteOffset + accessor.ByteOffset;
        long length = accessor.Count == 0 ? 0 : (long)stride * (accessor.Count - 1) + elementSize;
        if (accessor.Count is < 0 or > 6_000_000 || stride < elementSize || view.ByteOffset < 0 || accessor.ByteOffset < 0
            || view.ByteLength < 0 || (long)view.ByteOffset + view.ByteLength > bin.Length
            || (long)accessor.ByteOffset + length > view.ByteLength || start < 0 || length < 0 || start + length > bin.Length)
            throw new InvalidDataException($"El accessor {index} se sale del buffer BIN.");
        return bin.Slice((int)start, (int)length);
    }

    private static ReadOnlyMemory<float> Floats(GltfJson json, ReadOnlyMemory<byte> bin, int index, int components)
    {
        if (index < 0) return default;
        var bytes = AccessorBytes(json, bin, index, out var acc, out int stride, components * 4).Span;
        if (acc.ComponentType != 5126) throw new InvalidDataException("Solo se admiten atributos float.");
        if (acc.Type != (components == 3 ? "VEC3" : "VEC2") || acc.Count > 2_000_000)
            throw new InvalidDataException("Tipo o tamaño de atributo GLB no admitido.");
        var result = new float[acc.Count * components];
        for (int i = 0; i < acc.Count; i++)
            for (int c = 0; c < components; c++)
            {
                float value = BinaryPrimitives.ReadSingleLittleEndian(bytes[(i * stride + c * 4)..]);
                if (!float.IsFinite(value)) throw new InvalidDataException("El GLB contiene coordenadas no finitas.");
                result[i * components + c] = value;
            }
        return result;
    }

    private static ReadOnlyMemory<Vector3> Vector3s(GltfJson json, ReadOnlyMemory<byte> bin, int index)
    {
        var f = Floats(json, bin, index, 3).Span;
        var result = new Vector3[f.Length / 3];
        for (int i = 0; i < result.Length; i++) result[i] = new Vector3(f[i * 3], f[i * 3 + 1], f[i * 3 + 2]);
        return result;
    }

    private static ReadOnlyMemory<uint> Indices(GltfJson json, ReadOnlyMemory<byte> bin, int index)
    {
        if (index < 0) return default;
        int size = AccessorAt(json, index).ComponentType switch { 5121 => 1, 5123 => 2, 5125 => 4, _ => throw new InvalidDataException("Tipo de índice no admitido.") };
        var bytes = AccessorBytes(json, bin, index, out var acc, out int stride, size).Span;
        if (acc.Type != "SCALAR") throw new InvalidDataException("Los índices GLB deben ser escalares.");
        var result = new uint[acc.Count];
        for (int i = 0; i < acc.Count; i++)
        {
            var at = bytes[(i * stride)..];
            result[i] = size switch { 1 => at[0], 2 => BinaryPrimitives.ReadUInt16LittleEndian(at), _ => BinaryPrimitives.ReadUInt32LittleEndian(at) };
        }
        return result;
    }
}

public sealed record GlbModel(IReadOnlyList<GlbNode> Nodes, IReadOnlyList<GlbMesh> Meshes, IReadOnlyList<GlbMaterial> Materials, IReadOnlyList<int> RootNodes);

/// <summary>Índice de malla −1 = sin malla. <see cref="Rotation"/> es el cuaternión (x, y, z, w).</summary>
public sealed record GlbNode(string Name, int Mesh, IReadOnlyList<int> Children, Vector3 Translation, IReadOnlyList<float> Rotation, Vector3 Scale, JsonElement? Extras);

public sealed record GlbMesh(string Name, IReadOnlyList<GlbPrimitive> Primitives);

/// <summary>Material −1 = sin material. Normales, UV e índices pueden venir vacíos.</summary>
public sealed record GlbPrimitive(ReadOnlyMemory<Vector3> Positions, ReadOnlyMemory<Vector3> Normals, ReadOnlyMemory<float> TexCoords, ReadOnlyMemory<uint> Indices, int Material);

/// <summary>Textura −1 = color plano.</summary>
public sealed record GlbMaterial(string Name, IReadOnlyList<float> BaseColor, float Metallic, float Roughness, int BaseColorTexture, JsonElement? Extras)
{
    public Meshes.PbrSurface? Surface { get; init; }
}

internal sealed class GltfJson
{
    [JsonPropertyName("scene")] public int? Scene { get; set; }
    [JsonPropertyName("scenes")] public List<GltfScene>? Scenes { get; set; }
    [JsonPropertyName("nodes")] public List<GltfNode>? Nodes { get; set; }
    [JsonPropertyName("meshes")] public List<GltfMesh>? Meshes { get; set; }
    [JsonPropertyName("materials")] public List<GltfMaterial>? Materials { get; set; }
    [JsonPropertyName("accessors")] public List<GltfAccessor>? Accessors { get; set; }
    [JsonPropertyName("bufferViews")] public List<GltfBufferView>? BufferViews { get; set; }
    [JsonPropertyName("textures")] public List<GltfTexture>? Textures { get; set; }
    [JsonPropertyName("images")] public List<GltfImage>? Images { get; set; }
}

internal sealed class GltfScene
{
    [JsonPropertyName("nodes")] public List<int>? Nodes { get; set; }
}

internal sealed class GltfNode
{
    [JsonPropertyName("name")] public string? Name { get; set; }
    [JsonPropertyName("mesh")] public int? Mesh { get; set; }
    [JsonPropertyName("children")] public List<int>? Children { get; set; }
    [JsonPropertyName("translation")] public float[]? Translation { get; set; }
    [JsonPropertyName("rotation")] public float[]? Rotation { get; set; }
    [JsonPropertyName("scale")] public float[]? Scale { get; set; }
    [JsonPropertyName("matrix")] public float[]? Matrix { get; set; }
    [JsonPropertyName("extras")] public JsonElement? Extras { get; set; }
}

internal sealed class GltfMesh
{
    [JsonPropertyName("name")] public string? Name { get; set; }
    [JsonPropertyName("primitives")] public List<GltfPrimitive> Primitives { get; set; } = [];
}

internal sealed class GltfPrimitive
{
    [JsonPropertyName("mode")] public int Mode { get; set; } = 4;
    [JsonPropertyName("attributes")] public Dictionary<string, int> Attributes { get; set; } = [];
    [JsonPropertyName("indices")] public int? Indices { get; set; }
    [JsonPropertyName("material")] public int? Material { get; set; }
}

internal sealed class GltfMaterial
{
    [JsonPropertyName("name")] public string? Name { get; set; }
    [JsonPropertyName("pbrMetallicRoughness")] public GltfPbr? PbrMetallicRoughness { get; set; }
    [JsonPropertyName("extras")] public JsonElement? Extras { get; set; }
    [JsonPropertyName("emissiveFactor")] public float[]? EmissiveFactor { get; set; }
    [JsonPropertyName("normalTexture")] public GltfTextureInfo? NormalTexture { get; set; }
    [JsonPropertyName("emissiveTexture")] public GltfTextureInfo? EmissiveTexture { get; set; }
}

internal sealed class GltfPbr
{
    [JsonPropertyName("baseColorFactor")] public float[]? BaseColorFactor { get; set; }
    [JsonPropertyName("metallicFactor")] public float? MetallicFactor { get; set; }
    [JsonPropertyName("roughnessFactor")] public float? RoughnessFactor { get; set; }
    [JsonPropertyName("baseColorTexture")] public GltfTextureInfo? BaseColorTexture { get; set; }
    [JsonPropertyName("metallicRoughnessTexture")] public GltfTextureInfo? MetallicRoughnessTexture { get; set; }
}

internal sealed class GltfTexture
{
    [JsonPropertyName("source")] public int Source { get; set; }
}

internal sealed class GltfImage
{
    [JsonPropertyName("bufferView")] public int? BufferView { get; set; }
    [JsonPropertyName("mimeType")] public string? MimeType { get; set; }
}

internal sealed class GltfTextureInfo
{
    [JsonPropertyName("index")] public int Index { get; set; }
}

internal sealed class GltfAccessor
{
    [JsonPropertyName("bufferView")] public int BufferView { get; set; }
    [JsonPropertyName("byteOffset")] public int ByteOffset { get; set; }
    [JsonPropertyName("componentType")] public int ComponentType { get; set; }
    [JsonPropertyName("count")] public int Count { get; set; }
    [JsonPropertyName("type")] public string? Type { get; set; }
}

internal sealed class GltfBufferView
{
    [JsonPropertyName("buffer")] public int Buffer { get; set; }
    [JsonPropertyName("byteOffset")] public int ByteOffset { get; set; }
    [JsonPropertyName("byteLength")] public int ByteLength { get; set; }
    [JsonPropertyName("byteStride")] public int? ByteStride { get; set; }
}

[JsonSerializable(typeof(GltfJson))]
internal sealed partial class GltfJsonContext : JsonSerializerContext;
