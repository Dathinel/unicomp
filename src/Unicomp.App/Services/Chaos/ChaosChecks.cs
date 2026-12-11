// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Unicomp.Core.Serialization;

namespace Unicomp.App.Services.Chaos;

/// <summary>Las comprobaciones del modo caos que no necesitan la ventana: huella del montaje, proyectos legibles y avisos en español.</summary>
public static class ChaosChecks
{
    /// <summary>La huella de un montaje.json (16 cifras hexadecimales de su SHA-256): lo que se compara al deshacerlo todo.</summary>
    public static string Fingerprint(string assemblyJson)
    {
        ArgumentNullException.ThrowIfNull(assemblyJson);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(assemblyJson)))[..16];
    }

    /// <summary>El montaje.json canónico de un .unicomp o de una carpeta .unicompdir; lanza si no se puede leer.</summary>
    public static string ReadProject(string path)
    {
        if (UnicompFolder.IsFolderPath(path) && Directory.Exists(UnicompFolder.FolderOf(path)))
        {
            return Canonical(UnicompFolder.Load(UnicompFolder.FolderOf(path)));
        }

        using var stream = File.OpenRead(path);
        return Canonical(UnicompFile.Load(stream));
    }

    /// <summary>Un montaje.json leído y vuelto a escribir: dos estados son el mismo proyecto si dan el mismo texto.</summary>
    public static string Canonical(string assemblyJson) => Canonical(AssemblyJson.Read(assemblyJson));

    private static string Canonical(Assembly assembly) => AssemblyJson.Write(assembly);

    /// <summary>
    /// El montaje.json sin lo que no es edición: la guía abierta y su paso (se escriben al guardar y avanzar, no se deshacen). Es lo
    /// que comparan «deshacerlo todo» y «guardar y abrir».
    /// </summary>
    public static string Edited(string assemblyJson)
    {
        var node = (JsonObject)JsonNode.Parse(assemblyJson)!;
        node.Remove("guidePath");
        node.Remove("guideStep");
        // Un esquema que nadie tocó a mano lo ordena la app sola al cambiar el circuito o lo que se enseña (D-012), sin paso de
        // deshacer: es derivado (semilla 103, paso 1325).
        if (node["schematic"] is JsonObject schematic && schematic["manual"]?.GetValue<bool>() == false)
        {
            schematic.Remove("symbols");
            schematic.Remove("wires");
        }

        return node.ToJsonString();
    }

    /// <summary>Dónde difieren dos JSON por primera vez («circuit.components[3].value: 220 ≠ 1000»), o <c>null</c> si son iguales.</summary>
    public static string? FirstDifference(string expected, string actual) => Difference(JsonNode.Parse(expected), JsonNode.Parse(actual), "$");

    private static string? Difference(JsonNode? a, JsonNode? b, string at)
    {
        switch (a, b)
        {
            case (JsonObject x, JsonObject y):
                foreach (string key in x.Select(p => p.Key).Union(y.Select(p => p.Key)))
                {
                    if (!x.ContainsKey(key) || !y.ContainsKey(key)) return $"{at}.{key}: {(x.ContainsKey(key) ? "sobra" : "falta")} en lo de ahora";
                    if (Difference(x[key], y[key], $"{at}.{key}") is { } d) return d;
                }

                return null;
            case (JsonArray x, JsonArray y):
                for (int i = 0; i < Math.Min(x.Count, y.Count); i++)
                {
                    if (Difference(x[i], y[i], $"{at}[{i}]") is { } d) return d;
                }

                return x.Count == y.Count ? null : $"{at}: {x.Count} elementos ≠ {y.Count}";
            default:
                string l = a?.ToJsonString() ?? "null", r = b?.ToJsonString() ?? "null";
                return l == r ? null : $"{at}: {Short(l)} ≠ {Short(r)}";
        }
    }

    private static string Short(string text) => text.Length > 80 ? text[..80] + "…" : text;

    /// <summary>
    /// El aviso parece en inglés (un <c>ex.Message</c> de .NET o de Windows que llegó tal cual), o es uno que
    /// <see cref="Notifications.ErrorText"/> no supo contar y citó tras «detalle técnico».
    /// </summary>
    public static bool LooksEnglish(string? text) =>
        Notifications.ErrorText.LooksEnglish(text) || text?.Contains(Notifications.ErrorText.Untranslated, StringComparison.Ordinal) == true;
}
