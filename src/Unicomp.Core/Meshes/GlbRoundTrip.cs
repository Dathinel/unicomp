// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Buffers.Binary;
using System.Text;
using System.Text.Json.Nodes;
using Unicomp.Core.Geometry;

namespace Unicomp.Core.Meshes;

public static class GlbRoundTrip
{
    public static byte[] WithNodeExtras(byte[] glb, JsonObject extras)
    {
        ArgumentNullException.ThrowIfNull(extras);
        return Rewrite(glb, root => root["nodes"]![0]!["extras"] = extras.DeepClone());
    }

    public static byte[] RestoreExtras(byte[] original, byte[] edited)
    {
        var source = ReadJson(original);
        return Rewrite(edited, target =>
        {
            if (source["extras"] is { } rootExtras) target["extras"] = rootExtras.DeepClone();
            if (source["nodes"] is not JsonArray nodes || target["nodes"] is not JsonArray destinations) return;
            foreach (var node in nodes)
            {
                if (node?["extras"] is not { } extras) continue;
                string? name = node["name"]?.GetValue<string>();
                var match = destinations.FirstOrDefault(n => n?["name"]?.GetValue<string>() == name);
                if (match is not null) match["extras"] = extras.DeepClone();
            }
        });
    }

    private static JsonObject ReadJson(byte[] glb)
    {
        _ = GlbReader.Read(glb);
        int length = BinaryPrimitives.ReadInt32LittleEndian(glb.AsSpan(12));
        if (BinaryPrimitives.ReadUInt32LittleEndian(glb.AsSpan(16)) != 0x4e4f534a) throw new InvalidDataException("El primer chunk debe ser JSON.");
        return JsonNode.Parse(glb.AsSpan(20, length))!.AsObject();
    }

    private static byte[] Rewrite(byte[] glb, Action<JsonObject> edit)
    {
        var json = ReadJson(glb); edit(json);
        byte[] header = Encoding.UTF8.GetBytes(json.ToJsonString()); int padded = (header.Length + 3) & ~3;
        int previous = BinaryPrimitives.ReadInt32LittleEndian(glb.AsSpan(12));
        byte[] result = new byte[checked(glb.Length - previous + padded)];
        glb.AsSpan(0, 20).CopyTo(result); BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(8), result.Length);
        BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(12), padded);
        result.AsSpan(20, padded).Fill(32); header.CopyTo(result, 20);
        glb.AsSpan(20 + previous).CopyTo(result.AsSpan(20 + padded));
        return result;
    }
}
