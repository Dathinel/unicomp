// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text.Json;
using Unicomp.Core.Guides;

namespace Unicomp.App.Views.Catalog.Logic;

/// <summary>Una guía de la carpeta de guías, tal como la lista la página Inicio.</summary>
public sealed record InstalledGuide(string Title, string Path);

/// <summary>Las guías de la carpeta de guías: cuáles hay (página Inicio) y cuáles colocan un componente (la Ficha); una que no se puede leer se salta.</summary>
public static class GuideIndex
{
    public static IReadOnlyList<string> TitlesUsing(string directory, string definitionId) =>
        [.. Read(directory).Where(g => g.Guide.Steps.Any(s => s.DefinitionId == definitionId)).Select(g => g.Guide.Title)];

    public static IReadOnlyList<InstalledGuide> Installed(string directory) =>
        [.. Read(directory).Select(g => new InstalledGuide(g.Guide.Title, g.Path))];

    private static IEnumerable<(Core.Guides.Guide Guide, string Path)> Read(string directory)
    {
        if (!Directory.Exists(directory)) yield break;
        foreach (string path in Directory.EnumerateFiles(directory, "*.json").Order(StringComparer.OrdinalIgnoreCase))
        {
            Core.Guides.Guide guide;
            try
            {
                guide = GuideJson.ReadFile(path);
            }
            catch (Exception ex) when (ex is IOException or JsonException or FormatException)
            {
                continue;
            }

            yield return (guide, path);
        }
    }
}
