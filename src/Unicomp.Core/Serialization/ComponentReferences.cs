// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text.Json.Nodes;

namespace Unicomp.Core.Serialization;

/// <summary>El nombre se conserva para lectura humana; la identidad que viaja con cada enlace es su Uid.</summary>
internal static class ComponentReferences
{
    internal static IEnumerable<(JsonObject Owner, string Key)> Slots(JsonNode node, string path = "")
    {
        if (node is JsonArray array)
        {
            foreach (var item in array)
                if (item is not null)
                    foreach (var slot in Slots(item, path + "[]")) yield return slot;
        }
        else if (node is JsonObject obj)
            foreach (var (key, value) in obj.ToArray())
            {
                if ((key == "component" || key == "reference" && path != "/circuit/components[]"
                    || path.StartsWith("/mechanics/", StringComparison.Ordinal) && key is "device" or "sensor" or "bodyReference")
                    && value is JsonValue v && v.TryGetValue<string>(out _)) yield return (obj, key);
                else if (value is JsonObject or JsonArray)
                    foreach (var slot in Slots(value, path + "/" + key)) yield return slot;
            }
    }

    internal static void Capture(JsonObject root)
    {
        var names = ((JsonArray)root["circuit"]!["components"]!).GroupBy(c => c!["reference"]!.GetValue<string>(), StringComparer.Ordinal)
            .Where(g => g.Count() == 1).ToDictionary(g => g.Key, g => g.Single()!["uid"]!.GetValue<string>(), StringComparer.Ordinal);
        foreach (var (owner, key) in Slots(root).ToArray())
            if (names.TryGetValue(owner[key]!.GetValue<string>(), out string? uid)) owner[key + "Uid"] = uid;
    }

    internal static void Restore(JsonObject root)
    {
        if (root["circuit"]?["components"] is not JsonArray components) return;
        var names = components.Where(c => c?["uid"] is JsonValue).GroupBy(c => c!["uid"]!.GetValue<string>(), StringComparer.Ordinal)
            .Where(g => g.Count() == 1).ToDictionary(g => g.Key, g => g.Single()!["reference"]!.GetValue<string>(), StringComparer.Ordinal);
        foreach (var (owner, key) in Slots(root).ToArray())
            if (owner[key + "Uid"] is JsonValue id)
            {
                string uid = id.GetValue<string>();
                // Un destino borrado nunca se sustituye por quien haya heredado su nombre.
                owner[key] = names.GetValueOrDefault(uid) ?? "Uid inexistente: " + uid;
            }
    }
}
