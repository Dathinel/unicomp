// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text.Json.Nodes;
using Unicomp.Core.Cad.Kernel;

namespace Unicomp.Core.Geometry;

/// <summary>GLB de una pieza CAD: mm/z arriba del kernel a metros/y arriba.</summary>
public static class GlbWriter
{
    public static byte[] Write(SolidMesh mesh, Meshes.PbrSurface? surface = null)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        surface?.Validate();
        if (mesh.Positions.Length == 0 || mesh.Positions.Length % 3 != 0 || mesh.Normals.Length != mesh.Positions.Length
            || mesh.Indices.Length % 3 != 0 || mesh.Indices.Any(i => i < 0 || i >= mesh.VertexCount)
            || mesh.Positions.Any(v => !float.IsFinite(v)) || mesh.Normals.Any(v => !float.IsFinite(v)))
            throw new InvalidDataException("Malla de pieza no válida.");
        using var buffer = new MemoryStream();
        using var writer = new BinaryWriter(buffer);
        var min = new[] { float.MaxValue, float.MaxValue, float.MaxValue };
        var max = new[] { float.MinValue, float.MinValue, float.MinValue };
        for (int i = 0; i < mesh.Positions.Length; i += 3)
        {
            float[] p = [mesh.Positions[i] * .001f, mesh.Positions[i + 2] * .001f, -mesh.Positions[i + 1] * .001f];
            for (int j = 0; j < 3; j++) { writer.Write(p[j]); min[j] = Math.Min(min[j], p[j]); max[j] = Math.Max(max[j], p[j]); }
        }
        int normalOffset = (int)buffer.Length;
        for (int i = 0; i < mesh.Normals.Length; i += 3)
        {
            writer.Write(mesh.Normals[i]); writer.Write(mesh.Normals[i + 2]); writer.Write(-mesh.Normals[i + 1]);
        }
        int indexOffset = (int)buffer.Length;
        foreach (int index in mesh.Indices) writer.Write(index);
        int length = (int)buffer.Length;
        JsonArray Vec(float[] v) => new(v.Select(f => (JsonNode?)JsonValue.Create(f)).ToArray());
        var json = new JsonObject
        {
            ["asset"] = new JsonObject { ["version"] = "2.0", ["generator"] = "Unicomp" }, ["scene"] = 0,
            ["scenes"] = new JsonArray(new JsonObject { ["nodes"] = new JsonArray(0) }),
            ["nodes"] = new JsonArray(new JsonObject { ["mesh"] = 0, ["name"] = "Pieza" }),
            ["meshes"] = new JsonArray(new JsonObject { ["primitives"] = new JsonArray(new JsonObject
                { ["attributes"] = new JsonObject { ["POSITION"] = 0, ["NORMAL"] = 1 }, ["indices"] = 2 }) }),
            ["buffers"] = new JsonArray(new JsonObject { ["byteLength"] = length }),
            ["bufferViews"] = new JsonArray(
                new JsonObject { ["buffer"] = 0, ["byteOffset"] = 0, ["byteLength"] = normalOffset },
                new JsonObject { ["buffer"] = 0, ["byteOffset"] = normalOffset, ["byteLength"] = indexOffset - normalOffset },
                new JsonObject { ["buffer"] = 0, ["byteOffset"] = indexOffset, ["byteLength"] = length - indexOffset }),
            ["accessors"] = new JsonArray(
                new JsonObject { ["bufferView"] = 0, ["componentType"] = 5126, ["count"] = mesh.VertexCount, ["type"] = "VEC3", ["min"] = Vec(min), ["max"] = Vec(max) },
                new JsonObject { ["bufferView"] = 1, ["componentType"] = 5126, ["count"] = mesh.VertexCount, ["type"] = "VEC3" },
                new JsonObject { ["bufferView"] = 2, ["componentType"] = 5125, ["count"] = mesh.Indices.Length, ["type"] = "SCALAR" }),
        };
        if (surface is not null)
        {
            var views = (JsonArray)json["bufferViews"]!;
            var accessors = (JsonArray)json["accessors"]!;
            var primitive = json["meshes"]![0]!["primitives"]![0]!;
            int uvOffset = (int)buffer.Length;
            for (int i = 0; i < mesh.VertexCount; i++)
            {
                writer.Write(mesh.Positions[i * 3] / 10); writer.Write(mesh.Positions[i * 3 + 1] / 10);
            }
            views.Add((JsonNode)new JsonObject { ["buffer"] = 0, ["byteOffset"] = uvOffset, ["byteLength"] = (int)buffer.Length - uvOffset });
            accessors.Add((JsonNode)new JsonObject { ["bufferView"] = 3, ["componentType"] = 5126, ["count"] = mesh.VertexCount, ["type"] = "VEC2" });
            primitive["attributes"]!["TEXCOORD_0"] = 3; primitive["material"] = 0;
            var pbr = new JsonObject { ["baseColorFactor"] = Vec(surface.BaseColor), ["metallicFactor"] = surface.Metallic, ["roughnessFactor"] = surface.Roughness };
            var material = new JsonObject { ["name"] = surface.Name, ["pbrMetallicRoughness"] = pbr, ["emissiveFactor"] = Vec(surface.Emission),
                ["alphaMode"] = surface.BaseColor[3] < 1 ? "BLEND" : "OPAQUE", ["doubleSided"] = true };
            var images = new JsonArray(); var textures = new JsonArray();
            JsonObject? Texture(byte[]? bytes)
            {
                if (bytes is null) return null;
                int start = (int)buffer.Length, view = views.Count, texture = textures.Count;
                writer.Write(bytes);
                while ((buffer.Length & 3) != 0) writer.Write((byte)0);
                views.Add((JsonNode)new JsonObject { ["buffer"] = 0, ["byteOffset"] = start, ["byteLength"] = bytes.Length });
                images.Add((JsonNode)new JsonObject { ["bufferView"] = view, ["mimeType"] = "image/png" });
                textures.Add((JsonNode)new JsonObject { ["source"] = texture }); return new() { ["index"] = texture };
            }
            if (Texture(surface.ColorTexture) is { } color) pbr["baseColorTexture"] = color;
            if (Texture(surface.MetallicRoughnessTexture) is { } mr) pbr["metallicRoughnessTexture"] = mr;
            if (Texture(surface.NormalTexture) is { } normal) material["normalTexture"] = normal;
            if (Texture(surface.EmissionTexture) is { } emission) material["emissiveTexture"] = emission;
            json["materials"] = new JsonArray(material);
            if (images.Count > 0) { json["images"] = images; json["textures"] = textures; }
            length = (int)buffer.Length; json["buffers"]![0]!["byteLength"] = length;
        }
        byte[] header = System.Text.Encoding.UTF8.GetBytes(json.ToJsonString());
        int padded = (header.Length + 3) & ~3;
        using var output = new MemoryStream();
        using var glb = new BinaryWriter(output);
        glb.Write(0x46546c67); glb.Write(2); glb.Write(12 + 8 + padded + 8 + length);
        glb.Write(padded); glb.Write(0x4e4f534a); glb.Write(header);
        for (int i = header.Length; i < padded; i++) glb.Write((byte)32);
        glb.Write(length); glb.Write(0x004e4942); glb.Write(buffer.ToArray());
        return output.ToArray();
    }
}
