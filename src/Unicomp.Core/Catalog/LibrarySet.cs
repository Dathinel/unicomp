// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text.Json;
using System.Security.Cryptography;
using Rodaje.Packages;

namespace Unicomp.Core.Catalog;

public sealed record ComponentSource(string Package, string Version, string License, PackageOrigin Origin, string? Component = null);

/// <summary>Catálogo combinado de paquetes incluidos, instalados y propios.</summary>
public sealed record LibrarySet(ComponentCatalog Catalog, PackageScan Scan, IReadOnlyList<string> Errors)
{
    public static ReadOptions ReadOptions { get; } = new()
    {
        ExtraKinds = new HashSet<string>(StringComparer.Ordinal) { "component", "material", "commercial-table", "part", "guide" },
        AllowEmptyAuthor = true,
    };

    public static LibrarySet Load(PackageLocations locations, ComponentCatalog? legacy = null)
    {
        ArgumentNullException.ThrowIfNull(locations);
        var errors = new List<string>();
        try { new LibraryPackages(locations).Installer.CleanUpLeftovers(errors.Add); }
        catch (Exception ex) when (ex is PackageInstallException or IOException or UnauthorizedAccessException)
        { errors.Add("No se pudo recuperar la instalación interrumpida: " + ex.Message); }
        var scan = PackageLibrary.Scan(locations, "unicomp", ReadOptions);
        var own = PackageLibrary.Scan(locations with { Packages = locations.Own, Modules = locations.Own + ".unused", Own = locations.Own + ".unused", Bundled = [] }, "unicomp", ReadOptions);
        var candidates = scan.Packages.Concat(own.Packages.Select(p => p with { Origin = PackageOrigin.Own }));
        scan = new PackageScan([.. candidates.GroupBy(p => p.Id, StringComparer.Ordinal)
            .Select(g => g.OrderByDescending(p => p.Manifest.Version).ThenByDescending(p => p.Origin == PackageOrigin.Own).First())],
            [.. scan.Problems, .. own.Problems]);
        errors.AddRange(scan.Problems.Select(p => p.Message));
        var parts = (legacy?.Components ?? []).ToDictionary(c => c.Id, StringComparer.Ordinal);
        var owners = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var package in scan.Packages)
        {
            try
            {
                var fragment = ReadComponents(package, errors);
                foreach (var part in fragment)
                {
                    if (owners.TryGetValue(part.Id, out var owner))
                        throw new InvalidDataException($"La pieza {part.Id} está repetida en {owner} y {package.Id}.");
                }
                foreach (var part in fragment)
                {
                    owners.Add(part.Id, package.Id);
                    parts[part.Id] = part;
                }
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or JsonException or UnauthorizedAccessException or ArgumentException)
            {
                errors.Add($"No se pudo cargar el paquete {package.Id}: {ex.Message}");
            }
        }
        return new LibrarySet(new ComponentCatalog(3, [.. parts.Values.OrderBy(p => p.Id, StringComparer.Ordinal)]), scan, errors);
    }

    public static IReadOnlyList<ComponentDefinition> ReadComponents(InstalledPackage package, ICollection<string>? errors = null)
    {
        ArgumentNullException.ThrowIfNull(package);
        var parts = new List<ComponentDefinition>();
        foreach (var item in package.Manifest.Items.Where(i => i.OtherKind is "component" or "part"))
        {
            if (item.File is null) throw new InvalidDataException("Falta el fragmento de catálogo.");
            var path = Inside(package.Directory, item.File);
            if (new FileInfo(path).Length > 8 << 20) throw new InvalidDataException("Catálogo de más de 8 MB.");
            var catalog = CatalogJson.ReadFile(path);
            foreach (var part in catalog.Components)
            {
                if (!SafePaths.TryNormalizeRelative(part.Id, out var safeId) || safeId.Contains('/'))
                    throw new InvalidDataException("Identificador de componente inseguro.");
                if (!package.Id.StartsWith("unicomp-", StringComparison.Ordinal) && package.Origin != PackageOrigin.Own
                    && !part.Id.StartsWith(package.Id + ".", StringComparison.Ordinal))
                    throw new InvalidDataException($"La pieza {part.Id} necesita el prefijo {package.Id}.");
                string? file = null;
                string? modelHash = null;
                if (part.File is not null)
                {
                    try
                    {
                        file = Inside(package.Directory, part.File);
                        if (!file.EndsWith(".glb", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("El modelo debe ser GLB.");
                        var bytes = Geometry.GlbReader.ReadBytes(file);
                        _ = Geometry.GlbReader.Read(bytes);
                        modelHash = Convert.ToHexString(SHA256.HashData(bytes));
                    }
                    catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
                    {
                        if (errors is null) throw new InvalidDataException($"El modelo de {part.Id} no es válido: {ex.Message}", ex);
                        errors.Add($"La pieza {part.Id} se muestra como caja porque su GLB no es válido: {ex.Message}");
                        file = null;
                    }
                }
                parts.Add(part with
                {
                    File = file,
                    ModelSha256 = modelHash,
                    Source = new ComponentSource(package.Id, package.Manifest.Version.ToString(), item.License ?? package.Manifest.License, package.Origin, part.Id),
                });
            }
        }
        if (parts.Select(p => p.Id).Distinct(StringComparer.Ordinal).Count() != parts.Count)
            throw new InvalidDataException("Ids de componente repetidos.");
        return parts;
    }

    public static string Inside(string root, string relative)
    {
        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        if (!SafePaths.TryNormalizeRelative(relative, out var normalized)) throw new InvalidDataException("Ruta de biblioteca insegura.");
        var path = Path.GetFullPath(Path.Combine(root, normalized));
        if (!SafePaths.IsInside(path, root)) throw new InvalidDataException("Ruta fuera de la biblioteca.");
        for (var current = new FileInfo(path) as FileSystemInfo; current is not null; current = new DirectoryInfo(Path.GetDirectoryName(current.FullName)!))
        {
            if (current.Exists && (current.Attributes & FileAttributes.ReparsePoint) != 0) throw new InvalidDataException("La biblioteca contiene un enlace.");
            if (string.Equals(current.FullName, Path.GetFullPath(root), StringComparison.OrdinalIgnoreCase)) break;
        }
        return path;
    }
}
