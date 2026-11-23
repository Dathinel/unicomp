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
        foreach (var definition in assembly.Definitions)
        {
            var current = installed.Find(definition.Source?.Component ?? definition.Id);
            bool same = current is not null && current.Pins.Select(p => (p.Name, p.Kind, p.Position, p.Direction))
                .SequenceEqual(definition.Pins.Select(p => (p.Name, p.Kind, p.Position, p.Direction)));
            parts[definition.Id] = definition with { File = same ? current!.File : null };
        }
        return installed with { Components = [.. parts.Values] };
    }

    public static IReadOnlyList<PackageRequirement> Missing(Assembly assembly, ComponentCatalog installed)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        ArgumentNullException.ThrowIfNull(installed);
        return [.. assembly.Requires.Where(r => !installed.Components.Any(d => d.Source is { } s && s.Package == r.Package
            && PackageVersion.Parse(s.Version) >= PackageVersion.Parse(r.Min)))];
    }
}
