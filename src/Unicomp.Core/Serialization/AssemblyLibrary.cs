// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Rodaje.Packages;
using Unicomp.Core.Catalog;

namespace Unicomp.Core.Serialization;

public sealed record PackageRequirement(string Package, string Min);

public static class AssemblyLibrary
{
    public static void Capture(Assembly assembly, ComponentCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        ArgumentNullException.ThrowIfNull(catalog);
        var used = assembly.Circuit.Components.Select(c => c.DefinitionId).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
        assembly.Definitions = [.. used.Select(catalog.Find).OfType<ComponentDefinition>().Select(d => d with { File = null })];
        assembly.Requires = [.. assembly.Definitions.Where(d => d.Source is not null)
            .GroupBy(d => d.Source!.Package).OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => new PackageRequirement(g.Key, g.Select(d => d.Source!.Version).MaxBy(PackageVersion.Parse)!))];
    }

    public static ComponentCatalog Restore(Assembly assembly, ComponentCatalog installed)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        ArgumentNullException.ThrowIfNull(installed);
        var parts = installed.Components.ToDictionary(d => d.Id, StringComparer.Ordinal);
        bool changed = false;
        foreach (var definition in assembly.Definitions)
        {
            var current = installed.Find(definition.Id) ?? installed.Find(definition.Source?.Component ?? definition.Id);
            bool same = current is not null && definition.ModelSha256 is not null
                && current.ModelSha256 == definition.ModelSha256 && Identity(current) == Identity(definition);
            var restored = definition with { File = same ? current!.File : null };
            if (parts.TryGetValue(definition.Id, out var previous)
                && CatalogJson.Write(new(3, [previous])) == CatalogJson.Write(new(3, [restored]))) continue;
            parts[definition.Id] = restored;
            changed = true;
        }
        return changed ? installed with { Components = [.. parts.Values] } : installed;
    }

    private static string Identity(ComponentDefinition part) => CatalogJson.Write(new(3,
        [part with { Id = part.Source?.Component ?? part.Id, File = null,
            Source = part.Source is { } source ? source with { Origin = PackageOrigin.Bundled } : null }]));

    public static IReadOnlyList<PackageRequirement> Missing(Assembly assembly, ComponentCatalog installed)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        ArgumentNullException.ThrowIfNull(installed);
        return [.. assembly.Requires.Where(r => !installed.Components.Any(d => d.Source is { } s && s.Package == r.Package
            && PackageVersion.Parse(s.Version) >= PackageVersion.Parse(r.Min)))];
    }
}
